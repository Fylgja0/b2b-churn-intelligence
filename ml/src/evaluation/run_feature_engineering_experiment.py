"""
Controlled Point-in-Time Feature Engineering Experiment Runner (Training-Only CV).

Evaluates 5 candidate feature sets on the T0 = 2023-12-31 account-disjoint
training cohort (660 rows, 128 positives, 532 negatives, target_churn_365d)
using shared StratifiedKFold(n_splits=5, shuffle=True, random_state=42) splits:
  1. `baseline`
  2. `activation_lag_added`
  3. `cyclical_month_replacement`
  4. `log1p_tenure_replacement`
  5. `combined_all`

Evaluates `logistic_regression`, `random_forest`, and `gradient_boosting`
across `region_included` and `region_excluded` scenarios alongside the
`DummyClassifier(strategy="prior")` reference.

The 2024 cohort is NOT loaded or used in this experiment. No production
manifests, artifacts, metadata, or backtest outputs are modified.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import logging
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
from sklearn.metrics import log_loss

from ml.src.evaluation.build_temporal_validation import (
    DEFAULT_CUTOFF_DATE,
    DEFAULT_HORIZON_DAYS,
    DEFAULT_TEMPORAL_OUTPUT_DIR,
    DEFAULT_TEMPORAL_REPORTS_DIR,
    DEFAULT_TRAIN_OBSERVATION_DATE,
)
from ml.src.evaluation.metrics import compute_class_distribution, validate_binary_target
from ml.src.features.build_features import (
    DEFAULT_PROCESSED_TABLES_DIR,
    FeaturePipeline,
    to_relative_path,
)
from ml.src.features.experimental_features import (
    CANDIDATE_BASELINE,
    CANDIDATE_VARIANTS,
    FORBIDDEN_FEATURE_COLUMNS,
    build_experimental_candidate_dataset,
)
from ml.src.models.cross_validation import (
    generate_cv_splits,
    run_cross_validation,
    summarize_fold_class_distributions,
)
from ml.src.models.experiment_config import (
    DECISION_THRESHOLD,
    DEFAULT_CV_SPLITS,
    PRIMARY_TARGET,
    RANDOM_STATE,
    VALID_SCENARIOS,
)
from ml.src.models.model_registry import ModelRegistry, get_default_registry
from ml.src.models.preprocessing import prepare_feature_matrix

logger = logging.getLogger(__name__)

DEFAULT_FE_DATA_DIR = DEFAULT_TEMPORAL_OUTPUT_DIR / "feature_engineering"
DEFAULT_FE_REPORTS_DIR = DEFAULT_TEMPORAL_REPORTS_DIR / "feature_engineering"

EXPERIMENT_MODELS: tuple[str, ...] = (
    "logistic_regression",
    "random_forest",
    "gradient_boosting",
)

EXPECTED_TRAIN_ROWS = 660
EXPECTED_TRAIN_POSITIVES = 128
EXPECTED_TRAIN_NEGATIVES = 532

PROBABILITY_WORSENING_BRIER_THRESHOLD = 0.005
PROBABILITY_WORSENING_LOG_LOSS_THRESHOLD = 0.01


def _compute_log_loss_from_arrays(y_true: np.ndarray, y_prob: np.ndarray) -> float:
    clipped = np.clip(y_prob.astype(float), 1e-15, 1.0 - 1e-15)
    return float(log_loss(y_true, clipped, labels=[0, 1]))


def _compute_fold_log_losses(oof_df: pd.DataFrame, n_splits: int) -> list[float]:
    losses: list[float] = []
    for fold_id in range(n_splits):
        fold_df = oof_df[oof_df["fold"] == fold_id]
        losses.append(
            _compute_log_loss_from_arrays(
                fold_df["y_true"].to_numpy(),
                fold_df["y_probability"].to_numpy(),
            )
        )
    return losses


@dataclass(frozen=True)
class FeatureEngineeringExperimentConfig:
    tables_dir: Path = DEFAULT_PROCESSED_TABLES_DIR
    data_output_dir: Path = DEFAULT_FE_DATA_DIR
    reports_output_dir: Path = DEFAULT_FE_REPORTS_DIR
    observation_date: str = DEFAULT_TRAIN_OBSERVATION_DATE
    cutoff_date: str = DEFAULT_CUTOFF_DATE
    horizon_days: int = DEFAULT_HORIZON_DAYS
    target: str = PRIMARY_TARGET
    n_splits: int = DEFAULT_CV_SPLITS
    random_state: int = RANDOM_STATE
    enforce_expected_cohort: bool = True

    def __post_init__(self) -> None:
        if self.observation_date != DEFAULT_TRAIN_OBSERVATION_DATE:
            raise ValueError(
                "This experiment is strictly restricted to training observation_date="
                f"'{DEFAULT_TRAIN_OBSERVATION_DATE}' (got '{self.observation_date}'). "
                "The 2024 cohort must not be used in this experiment."
            )


def _compute_splits_fingerprint(splits: list[tuple[np.ndarray, np.ndarray]]) -> str:
    payload = [
        {"train": train_idx.tolist(), "val": val_idx.tolist()}
        for train_idx, val_idx in splits
    ]
    raw = json.dumps(payload, separators=(",", ":"), sort_keys=True).encode("utf-8")
    return hashlib.sha256(raw).hexdigest()


def _verify_training_cohort(
    cohort_df: pd.DataFrame,
    target: str,
    enforce_expected_cohort: bool,
) -> dict[str, Any]:
    if target not in cohort_df.columns:
        raise ValueError(f"Training cohort is missing target column '{target}'.")
    y_arr = validate_binary_target(cohort_df[target], name=target)
    dist = compute_class_distribution(y_arr)

    if enforce_expected_cohort:
        if (
            dist["n_samples"] != EXPECTED_TRAIN_ROWS
            or dist["n_positive"] != EXPECTED_TRAIN_POSITIVES
            or dist["n_negative"] != EXPECTED_TRAIN_NEGATIVES
        ):
            raise ValueError(
                "Training cohort does not match expected T0=2023-12-31 distribution: "
                f"expected ({EXPECTED_TRAIN_ROWS} rows, {EXPECTED_TRAIN_POSITIVES} pos, "
                f"{EXPECTED_TRAIN_NEGATIVES} neg), got ({dist['n_samples']}, "
                f"{dist['n_positive']}, {dist['n_negative']})."
            )
    return dist


def run_feature_engineering_experiment(
    config: FeatureEngineeringExperimentConfig = FeatureEngineeringExperimentConfig(),
    registry: ModelRegistry | None = None,
) -> dict[str, Any]:
    """Execute the isolated training-only CV feature engineering experiment."""
    if config.observation_date != DEFAULT_TRAIN_OBSERVATION_DATE:
        raise ValueError(
            "This experiment is strictly restricted to training observation_date="
            f"'{DEFAULT_TRAIN_OBSERVATION_DATE}' (got '{config.observation_date}'). "
            "The 2024 cohort must not be used in this experiment."
        )

    model_registry = registry or get_default_registry()

    tables_dir = Path(config.tables_dir)
    accounts_df = pd.read_csv(tables_dir / "accounts.csv")
    subscriptions_df = pd.read_csv(tables_dir / "subscriptions.csv")

    # Build ONLY the T0 = 2023-12-31 training cohort in memory (never load 2024 cohort).
    pipeline = FeaturePipeline(
        tables_dir=tables_dir,
        observation_date=config.observation_date,
        cutoff_date=config.cutoff_date,
        horizons_days=[config.horizon_days],
    )
    build_result = pipeline.build_dataset()
    base_df = build_result.modeling_dataset.copy()

    cohort_dist = _verify_training_cohort(
        base_df,
        target=config.target,
        enforce_expected_cohort=config.enforce_expected_cohort,
    )

    y = validate_binary_target(base_df[config.target], name=config.target)
    metadata_df = base_df[["subscription_id", "account_id"]].copy()

    splits = generate_cv_splits(
        y=y,
        n_splits=config.n_splits,
        shuffle=True,
        random_state=config.random_state,
    )
    splits_fingerprint = _compute_splits_fingerprint(splits)
    fold_distributions = summarize_fold_class_distributions(y, splits)

    candidate_rows: list[dict[str, Any]] = []
    fold_rows: list[dict[str, Any]] = []
    oof_frames: list[pd.DataFrame] = []
    dummy_rows: list[dict[str, Any]] = []

    # Track baseline per-fold metrics for paired comparisons:
    # key = (scenario, model_name, fold) -> fold_metric_dict
    baseline_fold_lookup: dict[tuple[str, str, int], dict[str, Any]] = {}
    all_fold_lookup: dict[tuple[str, str, str, int], dict[str, Any]] = {}
    candidate_schemas: dict[str, dict[str, Any]] = {}

    for scenario in VALID_SCENARIOS:
        # Run Dummy prior reference once per scenario on the exact same splits/target
        _, baseline_cfg = build_experimental_candidate_dataset(
            base_df=base_df,
            accounts_df=accounts_df,
            subscriptions_df=subscriptions_df,
            observation_date=config.observation_date,
            candidate_name=CANDIDATE_BASELINE,
            scenario=scenario,
        )
        baseline_df_for_dummy, _ = build_experimental_candidate_dataset(
            base_df=base_df,
            accounts_df=accounts_df,
            subscriptions_df=subscriptions_df,
            observation_date=config.observation_date,
            candidate_name=CANDIDATE_BASELINE,
            scenario=scenario,
        )
        X_dummy = prepare_feature_matrix(
            df=baseline_df_for_dummy,
            feature_columns=baseline_cfg.all_features,
            categorical_columns=baseline_cfg.categorical_features,
            metadata_columns=("subscription_id", "account_id"),
            target_columns=(config.target,),
            excluded_columns=tuple(sorted(FORBIDDEN_FEATURE_COLUMNS)),
        )
        dummy_pipeline = model_registry.create_pipeline(
            name="dummy",
            categorical_features=baseline_cfg.categorical_features,
            numeric_features=baseline_cfg.numeric_features,
            random_state=config.random_state,
        )
        dummy_cv = run_cross_validation(
            pipeline=dummy_pipeline,
            X=X_dummy,
            y=y,
            metadata_df=metadata_df,
            scenario=scenario,
            target=config.target,
            model_name="dummy",
            splits=splits,
            decision_threshold=DECISION_THRESHOLD,
        )
        dummy_summary = dummy_cv.summary_metrics
        dummy_fold_ll = _compute_fold_log_losses(dummy_cv.oof_predictions, len(splits))
        dummy_rows.append(
            {
                "scenario": scenario,
                "model": "dummy",
                "average_precision_mean": dummy_summary["average_precision"]["mean"],
                "average_precision_std": dummy_summary["average_precision"]["std"],
                "roc_auc_mean": dummy_summary["roc_auc"]["mean"],
                "roc_auc_std": dummy_summary["roc_auc"]["std"],
                "brier_score_mean": dummy_summary["brier_score"]["mean"],
                "brier_score_std": dummy_summary["brier_score"]["std"],
                "log_loss_mean": float(np.mean(dummy_fold_ll)),
                "log_loss_std": float(np.std(dummy_fold_ll, ddof=0)),
            }
        )

        for candidate_name in CANDIDATE_VARIANTS:
            cand_df, cand_cfg = build_experimental_candidate_dataset(
                base_df=base_df,
                accounts_df=accounts_df,
                subscriptions_df=subscriptions_df,
                observation_date=config.observation_date,
                candidate_name=candidate_name,
                scenario=scenario,
            )

            # Enforce identical row count and identical target ordering across all variants
            if len(cand_df) != len(base_df) or not np.array_equal(
                cand_df[config.target].to_numpy(), y
            ):
                raise ValueError(
                    f"Variant ({candidate_name}, {scenario}) failed row/target alignment check."
                )

            candidate_schemas[f"{candidate_name}__{scenario}"] = cand_cfg.to_dict()

            X = prepare_feature_matrix(
                df=cand_df,
                feature_columns=cand_cfg.all_features,
                categorical_columns=cand_cfg.categorical_features,
                metadata_columns=("subscription_id", "account_id"),
                target_columns=(config.target,),
                excluded_columns=tuple(sorted(FORBIDDEN_FEATURE_COLUMNS)),
            )

            for model_name in EXPERIMENT_MODELS:
                sklearn_pipe = model_registry.create_pipeline(
                    name=model_name,
                    categorical_features=cand_cfg.categorical_features,
                    numeric_features=cand_cfg.numeric_features,
                    random_state=config.random_state,
                )
                cv_res = run_cross_validation(
                    pipeline=sklearn_pipe,
                    X=X,
                    y=y,
                    metadata_df=metadata_df,
                    scenario=scenario,
                    target=config.target,
                    model_name=model_name,
                    splits=splits,
                    decision_threshold=DECISION_THRESHOLD,
                )

                sm = cv_res.summary_metrics
                fold_ll = _compute_fold_log_losses(cv_res.oof_predictions, len(splits))
                oof_ll = _compute_log_loss_from_arrays(
                    cv_res.oof_predictions["y_true"].to_numpy(),
                    cv_res.oof_predictions["y_probability"].to_numpy(),
                )
                candidate_rows.append(
                    {
                        "candidate": candidate_name,
                        "scenario": scenario,
                        "model": model_name,
                        "n_features": len(cand_cfg.all_features),
                        "average_precision_mean": sm["average_precision"]["mean"],
                        "average_precision_std": sm["average_precision"]["std"],
                        "roc_auc_mean": sm["roc_auc"]["mean"],
                        "roc_auc_std": sm["roc_auc"]["std"],
                        "brier_score_mean": sm["brier_score"]["mean"],
                        "brier_score_std": sm["brier_score"]["std"],
                        "log_loss_mean": float(np.mean(fold_ll)),
                        "log_loss_std": float(np.std(fold_ll, ddof=0)),
                        "average_precision_oof": cv_res.oof_metrics["average_precision"],
                        "roc_auc_oof": cv_res.oof_metrics["roc_auc"],
                        "brier_score_oof": cv_res.oof_metrics["brier_score"],
                        "log_loss_oof": oof_ll,
                    }
                )

                for fm in cv_res.fold_metrics:
                    fold_id = int(fm["fold"])
                    row = {
                        "candidate": candidate_name,
                        "scenario": scenario,
                        "model": model_name,
                        "fold": fold_id,
                        "average_precision": float(fm["average_precision"]),
                        "roc_auc": float(fm["roc_auc"]),
                        "brier_score": float(fm["brier_score"]),
                        "log_loss": fold_ll[fold_id],
                    }
                    fold_rows.append(row)
                    all_fold_lookup[(candidate_name, scenario, model_name, fold_id)] = row
                    if candidate_name == CANDIDATE_BASELINE:
                        baseline_fold_lookup[(scenario, model_name, fold_id)] = row

                oof_df = cv_res.oof_predictions.copy()
                oof_df.insert(0, "candidate", candidate_name)
                oof_df.insert(1, "scenario", scenario)
                oof_frames.append(oof_df)

    # Compute paired fold comparisons against matching (scenario, model, fold) baseline
    paired_rows: list[dict[str, Any]] = []
    paired_summary_rows: list[dict[str, Any]] = []

    for scenario in VALID_SCENARIOS:
        for model_name in EXPERIMENT_MODELS:
            for candidate_name in CANDIDATE_VARIANTS:
                if candidate_name == CANDIDATE_BASELINE:
                    continue

                ap_deltas: list[float] = []
                auc_deltas: list[float] = []
                brier_deltas: list[float] = []
                ll_deltas: list[float] = []

                for fold_id in range(len(splits)):
                    cand_fm = all_fold_lookup[(candidate_name, scenario, model_name, fold_id)]
                    base_fm = baseline_fold_lookup[(scenario, model_name, fold_id)]

                    d_ap = cand_fm["average_precision"] - base_fm["average_precision"]
                    d_auc = cand_fm["roc_auc"] - base_fm["roc_auc"]
                    d_brier = cand_fm["brier_score"] - base_fm["brier_score"]
                    d_ll = cand_fm["log_loss"] - base_fm["log_loss"]

                    ap_deltas.append(d_ap)
                    auc_deltas.append(d_auc)
                    brier_deltas.append(d_brier)
                    ll_deltas.append(d_ll)

                    paired_rows.append(
                        {
                            "candidate": candidate_name,
                            "scenario": scenario,
                            "model": model_name,
                            "fold": fold_id,
                            "baseline_ap": base_fm["average_precision"],
                            "candidate_ap": cand_fm["average_precision"],
                            "delta_ap": d_ap,
                            "baseline_roc_auc": base_fm["roc_auc"],
                            "candidate_roc_auc": cand_fm["roc_auc"],
                            "delta_roc_auc": d_auc,
                            "baseline_brier": base_fm["brier_score"],
                            "candidate_brier": cand_fm["brier_score"],
                            "delta_brier": d_brier,
                            "baseline_log_loss": base_fm["log_loss"],
                            "candidate_log_loss": cand_fm["log_loss"],
                            "delta_log_loss": d_ll,
                        }
                    )

                delta_ap_mean = float(np.mean(ap_deltas))
                delta_brier_mean = float(np.mean(brier_deltas))
                delta_ll_mean = float(np.mean(ll_deltas))
                prob_worsened_flag = bool(
                    delta_ap_mean > 0.0
                    and (
                        delta_brier_mean > PROBABILITY_WORSENING_BRIER_THRESHOLD
                        or delta_ll_mean > PROBABILITY_WORSENING_LOG_LOSS_THRESHOLD
                    )
                )

                paired_summary_rows.append(
                    {
                        "candidate": candidate_name,
                        "scenario": scenario,
                        "model": model_name,
                        "delta_ap_mean": delta_ap_mean,
                        "delta_ap_std": float(np.std(ap_deltas, ddof=0)),
                        "ap_improved_folds": int(sum(1 for d in ap_deltas if d > 0)),
                        "ap_worsened_folds": int(sum(1 for d in ap_deltas if d < 0)),
                        "delta_roc_auc_mean": float(np.mean(auc_deltas)),
                        "roc_auc_improved_folds": int(sum(1 for d in auc_deltas if d > 0)),
                        "roc_auc_worsened_folds": int(sum(1 for d in auc_deltas if d < 0)),
                        "delta_brier_mean": delta_brier_mean,
                        "brier_improved_folds": int(sum(1 for d in brier_deltas if d < 0)),
                        "brier_worsened_folds": int(sum(1 for d in brier_deltas if d > 0)),
                        "delta_log_loss_mean": delta_ll_mean,
                        "log_loss_improved_folds": int(sum(1 for d in ll_deltas if d < 0)),
                        "log_loss_worsened_folds": int(sum(1 for d in ll_deltas if d > 0)),
                        "probability_quality_warning": prob_worsened_flag,
                    }
                )

    candidate_comparison_df = pd.DataFrame(candidate_rows)
    fold_metrics_df = pd.DataFrame(fold_rows)
    paired_fold_df = pd.DataFrame(paired_rows)
    oof_all_df = pd.concat(oof_frames, ignore_index=True)

    data_dir = Path(config.data_output_dir)
    reports_dir = Path(config.reports_output_dir)
    data_dir.mkdir(parents=True, exist_ok=True)
    reports_dir.mkdir(parents=True, exist_ok=True)

    candidate_comparison_path = data_dir / "candidate_comparison.csv"
    fold_metrics_path = data_dir / "fold_metrics.csv"
    paired_fold_path = data_dir / "paired_fold_comparisons.csv"
    oof_path = data_dir / "oof_predictions.csv"

    candidate_comparison_df.to_csv(candidate_comparison_path, index=False)
    fold_metrics_df.to_csv(fold_metrics_path, index=False)
    paired_fold_df.to_csv(paired_fold_path, index=False)
    oof_all_df.to_csv(oof_path, index=False)

    summary_payload: dict[str, Any] = {
        "experiment_name": "controlled_point_in_time_feature_engineering",
        "observation_date": config.observation_date,
        "dataset_cutoff_date": config.cutoff_date,
        "target": config.target,
        "uses_2024_test_cohort": False,
        "establishes_production_readiness": False,
        "cohort_distribution": cohort_dist,
        "cv_configuration": {
            "strategy": "StratifiedKFold",
            "n_splits": config.n_splits,
            "shuffle": True,
            "random_state": config.random_state,
            "splits_fingerprint": splits_fingerprint,
            "fold_std_note": (
                "Fold standard deviation describes empirical dispersion across CV folds; "
                "it is not a confidence interval or statistical significance test."
            ),
        },
        "fold_distributions": fold_distributions,
        "dummy_prior_reference": dummy_rows,
        "candidate_schemas": candidate_schemas,
        "candidate_comparison": candidate_rows,
        "paired_summary": paired_summary_rows,
        "output_paths": {
            "candidate_comparison_csv": to_relative_path(candidate_comparison_path),
            "fold_metrics_csv": to_relative_path(fold_metrics_path),
            "paired_fold_comparisons_csv": to_relative_path(paired_fold_path),
            "oof_predictions_csv": to_relative_path(oof_path),
            "summary_json": to_relative_path(reports_dir / "feature_engineering_summary.json"),
            "report_md": to_relative_path(reports_dir / "feature_engineering_report.md"),
        },
    }

    summary_json_path = reports_dir / "feature_engineering_summary.json"
    with open(summary_json_path, "w", encoding="utf-8") as f:
        json.dump(summary_payload, f, indent=2)

    report_md = _render_markdown_report(summary_payload)
    report_md_path = reports_dir / "feature_engineering_report.md"
    with open(report_md_path, "w", encoding="utf-8") as f:
        f.write(report_md)

    return summary_payload


def _render_markdown_report(summary: dict[str, Any]) -> str:
    dist = summary["cohort_distribution"]
    cv = summary["cv_configuration"]
    lines: list[str] = [
        "# Kontrollü Zaman-Noktası Özellik Mühendisliği Deney Raporu",
        "",
        "## 1. Deney Amacı ve Kapsamı",
        "",
        "Bu deney, yalnızca **`T0 = 2023-12-31`** eğitim kohortu üzerinde nokta-zaman güvenli (point-in-time-safe) "
        "aday öznitelik dönüşümlerini **5-katlı katmanlı çapraz doğrulama (StratifiedKFold)** ile karşılaştırır.",
        "",
        "> [!IMPORTANT]",
        "> - **2024 kohortu bu deneyde KESİNLİKLE kullanılmamıştır.**",
        "> - **Bu sonuçlar bağımsız dış doğrulama veya üretim hazırlığı kanıtı değildir.**",
        "> - Fold standart sapmaları (`mean ± std`) güven aralığı veya istatistiksel anlamlılık testi değildir.",
        "",
        "## 2. Eğitim Kohortu ve Hedef Dağılımı",
        "",
        f"- **Gözlem Tarihi ($T_0$):** `{summary['observation_date']}` | **Kesim Tarihi:** `{summary['dataset_cutoff_date']}`",
        f"- **Hedef Değişken:** `{summary['target']}`",
        f"- **Gözlem Sayısı:** **{dist['n_samples']}** (Pozitif: **{dist['n_positive']}** [%{dist['positive_rate_pct']:.2f}], Negatif: **{dist['n_negative']}**)",
        "",
        "## 3. Aday Özellik Tanımları",
        "",
        "1. **`baseline`**: Mevcut 1.1.0 özellik seti (`region_included` / `region_excluded`).",
        "2. **`activation_lag_added`**: `account_subscription_activation_lag_days = (started_at - created_at).days` eklenir.",
        "3. **`cyclical_month_replacement`**: `subscription_start_month` yerine `sin`/`cos` (`angle = 2π * (month - 1) / 12`) konur.",
        "4. **`log1p_tenure_replacement`**: `subscription_tenure_days_at_t0` yerine `log1p(subscription_tenure_days_at_t0)` konur (`account_age_days_at_t0` korunur).",
        "5. **`combined_all`**: Üç dönüşümün tamamı uygulanır.",
        "",
        "## 4. Çapraz Doğrulama Metodolojisi",
        "",
        f"- **Strateji:** `{cv['strategy']}(n_splits={cv['n_splits']}, shuffle={cv['shuffle']}, random_state={cv['random_state']})`",
        f"- **Ortak Bölünme Parmak İzi:** `{cv['splits_fingerprint']}`",
        "- Tüm ölçekleme, eksik değer doldurma ve one-hot kodlama adımları yalnızca her eğitim fold'u içinde fit edilmiştir.",
        "",
        "## 5. Dummy Prior Referansı",
        "",
        "| Senaryo | AP (mean ± std) | ROC-AUC (mean ± std) | Brier Score (mean ± std) | Log Loss (mean ± std) |",
        "|---|---:|---:|---:|---:|",
    ]
    for d in summary["dummy_prior_reference"]:
        lines.append(
            f"| `{d['scenario']}` | {d['average_precision_mean']:.4f} ± {d['average_precision_std']:.4f} | "
            f"{d['roc_auc_mean']:.4f} ± {d['roc_auc_std']:.4f} | "
            f"{d['brier_score_mean']:.4f} ± {d['brier_score_std']:.4f} | "
            f"{d['log_loss_mean']:.4f} ± {d['log_loss_std']:.4f} |"
        )

    lines.extend(
        [
            "",
            "## 6. Aday Karşılaştırma Tablosu",
            "",
            "| Senaryo | Model | Aday | Özellik | AP (mean ± std) | ROC-AUC (mean ± std) | Brier (mean ± std) | Log Loss (mean ± std) |",
            "|---|---|---|---:|---:|---:|---:|---:|",
        ]
    )
    for row in summary["candidate_comparison"]:
        lines.append(
            f"| `{row['scenario']}` | `{row['model']}` | `{row['candidate']}` | {row['n_features']} | "
            f"{row['average_precision_mean']:.4f} ± {row['average_precision_std']:.4f} | "
            f"{row['roc_auc_mean']:.4f} ± {row['roc_auc_std']:.4f} | "
            f"{row['brier_score_mean']:.4f} ± {row['brier_score_std']:.4f} | "
            f"{row['log_loss_mean']:.4f} ± {row['log_loss_std']:.4f} |"
        )

    lines.extend(
        [
            "",
            "## 7. Eşleştirilmiş Fold Farkları (Aday − Baseline)",
            "",
            "| Senaryo | Model | Aday | ΔAP (mean) | AP (+/−) | ΔROC-AUC | ΔBrier | ΔLogLoss | Olasılık Kalitesi Uyarısı |",
            "|---|---|---|---:|:---:|---:|---:|---:|:---:|",
        ]
    )
    for p in summary["paired_summary"]:
        warn = "EVET" if p["probability_quality_warning"] else "Hayır"
        lines.append(
            f"| `{p['scenario']}` | `{p['model']}` | `{p['candidate']}` | "
            f"{p['delta_ap_mean']:+.4f} | {p['ap_improved_folds']}/{p['ap_worsened_folds']} | "
            f"{p['delta_roc_auc_mean']:+.4f} | {p['delta_brier_mean']:+.4f} | {p['delta_log_loss_mean']:+.4f} | {warn} |"
        )

    lines.extend(
        [
            "",
            "## 8. Metodolojik Sınırlamalar",
            "",
            "- Eğitim kohortu küçüktür (`n=660`, `128` pozitif); küçük AP değişimleri gürültüden ayırt edilemeyebilir.",
            "- Yalnızca 6 (`region_excluded`) / 7 (`region_included`) temel statik/takvim özelliği ve bunların türevleri kullanılmıştır; ürün kullanım veya destek sinyalleri kaynak veride yoktur.",
            "- Olasılık kalibrasyonu ve eşik optimizasyonu bu deneyde uygulanmamıştır.",
            "",
        ]
    )
    return "\n".join(lines)


def main() -> None:
    parser = argparse.ArgumentParser(
        description="Run isolated training-only CV feature engineering experiment."
    )
    parser.add_argument("--tables-dir", type=Path, default=DEFAULT_PROCESSED_TABLES_DIR)
    parser.add_argument("--data-output-dir", type=Path, default=DEFAULT_FE_DATA_DIR)
    parser.add_argument("--reports-output-dir", type=Path, default=DEFAULT_FE_REPORTS_DIR)
    args = parser.parse_args()

    cfg = FeatureEngineeringExperimentConfig(
        tables_dir=args.tables_dir,
        data_output_dir=args.data_output_dir,
        reports_output_dir=args.reports_output_dir,
    )
    run_feature_engineering_experiment(cfg)


if __name__ == "__main__":
    main()
