"""
Class Imbalance Experiment Runner (`target_churn_365d`).

Compares class imbalance handling strategies in a controlled, leakage-safe,
reproducible 5-fold StratifiedKFold setup using the v1.1.0 Slim-No-Lag feature set:
  - `baseline`: no intervention (4 models: dummy, logistic_regression, random_forest, gradient_boosting)
  - `balanced_sample_weight`: `compute_sample_weight("balanced", y_train)` passed via `classifier__sample_weight` (3 candidate models)
  - `smotenc_0_5`: SMOTENC (`sampling_strategy=0.5`, `k_neighbors=5`, `random_state=42`) applied strictly inside each training fold (3 candidate models)
  - `smotenc_1_0`: SMOTENC (`sampling_strategy=1.0`, `k_neighbors=5`, `random_state=42`) applied strictly inside each training fold (3 candidate models)

Across 2 scenarios (`region_included`, `region_excluded`):
  8 + 6 + 6 + 6 = 26 conditions x 5 folds = 130 fold evaluations.
No full-cohort model artifacts are serialized in this CV-only experiment.
"""

from __future__ import annotations

import argparse
import json
import logging
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Callable, Sequence

import numpy as np
import pandas as pd
from imblearn.over_sampling import SMOTENC
from imblearn.pipeline import Pipeline as ImbPipeline
from sklearn.compose import ColumnTransformer
from sklearn.impute import SimpleImputer
from sklearn.pipeline import Pipeline as SklearnPipeline
from sklearn.preprocessing import OneHotEncoder, StandardScaler
from sklearn.utils.class_weight import compute_sample_weight

from ml.src.evaluation.metrics import METRIC_PRIORITY, compute_class_distribution
from ml.src.models.cross_validation import generate_cv_splits, run_cross_validation
from ml.src.models.experiment_config import (
    DECISION_THRESHOLD,
    DEFAULT_BASELINE_MODELS,
    DEFAULT_CV_SPLITS,
    DEFAULT_DATASET_PATH,
    DEFAULT_EXPERIMENTS_REPORTS_DIR,
    DEFAULT_MANIFEST_PATH,
    PRIMARY_TARGET,
    RANDOM_STATE,
    VALID_SCENARIOS,
    load_feature_schema,
    resolve_scenario_features,
    to_relative_path,
)
from ml.src.models.model_registry import ModelRegistry, get_default_registry
from ml.src.models.preprocessing import UNKNOWN_CATEGORY_FILL_VALUE, prepare_feature_matrix
from ml.src.models.temporal_feature_ablation import compute_splits_fingerprint
from ml.src.models.train import compute_dataset_fingerprint

logger = logging.getLogger(__name__)

CANDIDATE_MODELS: tuple[str, ...] = (
    "logistic_regression",
    "random_forest",
    "gradient_boosting",
)

DEFAULT_CLASS_IMBALANCE_DIR = DEFAULT_EXPERIMENTS_REPORTS_DIR / "class_imbalance"
SMOTENC_K_NEIGHBORS = 5


@dataclass(frozen=True)
class ImbalanceMethodSpec:
    """Configuration for a class imbalance handling strategy."""

    key: str
    label: str
    models: tuple[str, ...]
    sampling_strategy: float | None = None
    k_neighbors: int | None = None
    uses_sample_weight: bool = False
    description: str = ""


IMBALANCE_METHODS: tuple[ImbalanceMethodSpec, ...] = (
    ImbalanceMethodSpec(
        key="baseline",
        label="Baseline (Müdahale Yok)",
        models=DEFAULT_BASELINE_MODELS,
        description="Doğal sınıf dağılımı üzerinde müdahalesiz baseline modeller (Dummy dahil).",
    ),
    ImbalanceMethodSpec(
        key="balanced_sample_weight",
        label="Balanced Sample Weighting",
        models=CANDIDATE_MODELS,
        uses_sample_weight=True,
        description=(
            "Her eğitim fold'unda `compute_sample_weight(class_weight='balanced', y=y_train)` "
            "hesaplanarak `classifier__sample_weight` ile modele iletilir."
        ),
    ),
    ImbalanceMethodSpec(
        key="smotenc_0_5",
        label="SMOTENC (sampling_strategy=0.5)",
        models=CANDIDATE_MODELS,
        sampling_strategy=0.5,
        k_neighbors=SMOTENC_K_NEIGHBORS,
        description=(
            "Yalnızca eğitim fold'unda imputer + StandardScaler sonrası "
            "`SMOTENC(sampling_strategy=0.5, k_neighbors=5, random_state=42)` ve ardından OneHotEncoder."
        ),
    ),
    ImbalanceMethodSpec(
        key="smotenc_1_0",
        label="SMOTENC (sampling_strategy=1.0)",
        models=CANDIDATE_MODELS,
        sampling_strategy=1.0,
        k_neighbors=SMOTENC_K_NEIGHBORS,
        description=(
            "Yalnızca eğitim fold'unda imputer + StandardScaler sonrası "
            "`SMOTENC(sampling_strategy=1.0, k_neighbors=5, random_state=42)` ve ardından OneHotEncoder."
        ),
    ),
)


def balanced_sample_weight_fit_params(
    _X_train: pd.DataFrame, y_train: np.ndarray
) -> dict[str, np.ndarray]:
    """Compute balanced sample weights strictly from training-fold labels."""
    weights = compute_sample_weight(class_weight="balanced", y=y_train)
    return {"classifier__sample_weight": weights}


def build_smotenc_pipeline(
    model_name: str,
    categorical_features: Sequence[str],
    numeric_features: Sequence[str],
    sampling_strategy: float,
    k_neighbors: int = SMOTENC_K_NEIGHBORS,
    random_state: int = RANDOM_STATE,
    registry: ModelRegistry | None = None,
) -> ImbPipeline:
    """
    Build a leakage-safe `imblearn.pipeline.Pipeline` for SMOTENC:
      1. Impute categorical nulls with `"Unknown"` and numeric nulls with training median.
      2. Scale numeric features with `StandardScaler` on the training fold for SMOTENC distance.
      3. Resample ONLY the training fold with `SMOTENC` using categorical indices.
      4. Apply `OneHotEncoder(handle_unknown="ignore")` to categorical columns after SMOTENC.
      5. Fit the baseline classifier with unchanged hyperparameters.
    """
    cat_cols = list(categorical_features)
    num_cols = list(numeric_features)
    if not cat_cols or not num_cols:
        raise ValueError("SMOTENC requires both categorical and numeric features.")

    cat_indices = list(range(len(cat_cols)))
    num_indices = list(range(len(cat_cols), len(cat_cols) + len(num_cols)))

    pre_smote = ColumnTransformer(
        transformers=[
            (
                "categorical",
                SimpleImputer(strategy="constant", fill_value=UNKNOWN_CATEGORY_FILL_VALUE),
                cat_cols,
            ),
            (
                "numeric",
                SklearnPipeline(
                    steps=[
                        ("imputer", SimpleImputer(strategy="median")),
                        ("scaler", StandardScaler()),
                    ]
                ),
                num_cols,
            ),
        ],
        remainder="drop",
        sparse_threshold=0.0,
    )

    smotenc = SMOTENC(
        categorical_features=cat_indices,
        sampling_strategy=sampling_strategy,
        k_neighbors=k_neighbors,
        random_state=random_state,
    )

    post_smote = ColumnTransformer(
        transformers=[
            (
                "categorical",
                OneHotEncoder(handle_unknown="ignore", sparse_output=False),
                cat_indices,
            ),
            ("numeric", "passthrough", num_indices),
        ],
        remainder="drop",
        sparse_threshold=0.0,
    )

    active_registry = registry or get_default_registry()
    classifier = active_registry.create_estimator(model_name, random_state=random_state)

    return ImbPipeline(
        steps=[
            ("pre_smote", pre_smote),
            ("smotenc", smotenc),
            ("post_smote", post_smote),
            ("classifier", classifier),
        ]
    )


def build_paired_fold_comparisons(
    fold_df: pd.DataFrame,
    baseline_method_key: str = "baseline",
) -> tuple[pd.DataFrame, pd.DataFrame]:
    """
    Compute exact per-fold paired differences (`method - baseline`) for all
    non-baseline methods on matching `(scenario, model, fold)`.
    """
    base = fold_df[fold_df["method"] == baseline_method_key].set_index(
        ["scenario", "model", "fold"]
    )
    paired_rows: list[dict[str, Any]] = []

    for method in IMBALANCE_METHODS:
        if method.key == baseline_method_key:
            continue
        comp = fold_df[fold_df["method"] == method.key].set_index(
            ["scenario", "model", "fold"]
        )
        for idx, row in comp.iterrows():
            scenario, model, fold = idx
            base_row = base.loc[idx]
            paired_row: dict[str, Any] = {
                "scenario": scenario,
                "model": model,
                "method": method.key,
                "method_label": method.label,
                "baseline_method": baseline_method_key,
                "fold": int(fold),
            }
            for metric in METRIC_PRIORITY:
                val = float(row[metric])
                b_val = float(base_row[metric])
                paired_row[f"{metric}_method"] = val
                paired_row[f"{metric}_baseline"] = b_val
                paired_row[f"{metric}_diff"] = val - b_val
            paired_rows.append(paired_row)

    paired_df = pd.DataFrame(paired_rows)
    summary_rows: list[dict[str, Any]] = []

    if not paired_df.empty:
        grouped = paired_df.groupby(
            ["scenario", "model", "method", "method_label"], sort=False
        )
        for (scenario, model, method_key, method_label), grp in grouped:
            ap_diffs = grp["average_precision_diff"].to_numpy(dtype=float)
            brier_diffs = grp["brier_score_diff"].to_numpy(dtype=float)
            row_summary: dict[str, Any] = {
                "scenario": scenario,
                "model": model,
                "method": method_key,
                "method_label": method_label,
                "n_folds": int(len(grp)),
                "ap_diff_mean": float(np.mean(ap_diffs)),
                "ap_diff_std": float(np.std(ap_diffs, ddof=1)) if len(ap_diffs) > 1 else 0.0,
                "ap_diff_min": float(np.min(ap_diffs)),
                "ap_diff_max": float(np.max(ap_diffs)),
                "ap_positive_folds": int(np.sum(ap_diffs > 0.0)),
                "ap_negative_folds": int(np.sum(ap_diffs < 0.0)),
                "ap_zero_folds": int(np.sum(ap_diffs == 0.0)),
                "brier_score_diff_mean": float(np.mean(brier_diffs)),
                "brier_score_diff_std": (
                    float(np.std(brier_diffs, ddof=1)) if len(brier_diffs) > 1 else 0.0
                ),
                # Lower Brier Score is better
                "brier_improved_folds": int(np.sum(brier_diffs < 0.0)),
                "brier_worsened_folds": int(np.sum(brier_diffs > 0.0)),
                "roc_auc_diff_mean": float(np.mean(grp["roc_auc_diff"].to_numpy(dtype=float))),
                "recall_diff_mean": float(np.mean(grp["recall_diff"].to_numpy(dtype=float))),
                "precision_diff_mean": float(np.mean(grp["precision_diff"].to_numpy(dtype=float))),
                "f1_diff_mean": float(np.mean(grp["f1_diff"].to_numpy(dtype=float))),
            }
            summary_rows.append(row_summary)

    paired_summary_df = pd.DataFrame(summary_rows)
    return paired_df, paired_summary_df


def _render_experiment_markdown(
    payload: dict[str, Any],
    summary_df: pd.DataFrame,
    paired_summary_df: pd.DataFrame,
) -> str:
    """Render the Turkish Markdown report for the class imbalance experiment."""
    dist = payload["class_distribution"]
    cv_cfg = payload["cv_config"]
    lines: list[str] = [
        "# Sınıf Dengesizliği (Class Imbalance) Deney Raporu",
        "",
        "## 1. Deneyin Amacı ve Veri Dağılımı",
        "",
        f"- **Hedef Değişken**: `{payload['target']}`",
        f"- **Veri Seti**: `{payload['dataset_path']}` (Manifest Sürümü: `{payload['manifest_version']}`)",
        f"- **Veri Seti Parmak İzi (SHA-256)**: `{payload['dataset_fingerprint']}`",
        f"- **Toplam Gözlem**: **{dist['n_samples']:,}** | **Pozitif (Churn = 1)**: **{dist['n_positive']:,}** (%{dist['positive_rate_pct']:.2f}) | **Negatif**: **{dist['n_negative']:,}** | **Dengesizlik Oranı**: ~{dist['imbalance_ratio']:.2f}:1",
        f"- **Çapraz Doğrulama**: `StratifiedKFold(n_splits={cv_cfg['n_splits']}, shuffle={cv_cfg['shuffle']}, random_state={cv_cfg['random_state']})`",
        f"- **Paylaşılan Fold Parmak İzi**: `{cv_cfg['splits_fingerprint']}`",
        f"- **Karar Eşiği**: `{cv_cfg['decision_threshold']}` (optimize edilmemiştir; Recall, Precision ve F1 için sabit eşik)",
        "",
        "> [!NOTE]",
        "> **Metodolojik Not (`Mean ± Std`)**: Tablolardaki `Mean ± Std` ifadeleri 5 fold üzerindeki ortalama ve standart sapmayı göstermektedir. Bu değerler güven aralığı veya istatistiksel anlamlılık testi sonucu değildir. Tüm 26 koşul aynı fold bölünmeleri üzerinde çalıştırılmış ve doğrulama verisinin doğal sınıf dağılımı korunmuştur.",
        "",
        "---",
        "",
        "## 2. Karşılaştırılan Yöntemler ve Sızıntı Koruması",
        "",
        "- **Baseline (Müdahale Yok)**: `dummy` (referans), `logistic_regression`, `random_forest`, `gradient_boosting` — doğal sınıf dağılımı üzerinde.",
        "- **Balanced Sample Weighting**: Her CV fold'unda yalnızca `y_train` üzerinden `compute_sample_weight('balanced', y=y_train)` hesaplanıp `classifier__sample_weight` parametresiyle modele iletilir.",
        "- **SMOTENC (`0.5` ve `1.0`)**: Yalnızca ilgili eğitim fold'unda kategorik eksikler `'Unknown'` ile, sayısal eksikler eğitim medyanıyla doldurulur; sayısal alanlar eğitim `StandardScaler` ile ölçeklenir; `SMOTENC(k_neighbors=5, random_state=42)` uygulanır; ardından kategorik alanlar `OneHotEncoder` ile kodlanarak mevcut baseline sınıflandırıcıları eğitilir. Doğrulama verisi hiçbir zaman yeniden örneklenmez.",
        "",
        "---",
        "",
        "## 3. Yöntem ve Model Sonuçları (5-Fold Mean ± Std)",
        "",
    ]

    for scenario in payload["scenarios"]:
        lines.extend(
            [
                f"### Senaryo: `{scenario}`",
                "",
                "| Yöntem | Model | AP (Mean ± Std) | ROC-AUC (Mean ± Std) | Brier Score (Mean ± Std) | Recall (@0.5) | Precision (@0.5) | F1 (@0.5) |",
                "|---|---|---:|---:|---:|---:|---:|---:|",
            ]
        )
        sub = summary_df[summary_df["scenario"] == scenario]
        for _, r in sub.iterrows():
            lines.append(
                f"| `{r['method']}` | `{r['model']}` | "
                f"{r['average_precision_mean']:.4f} ± {r['average_precision_std']:.4f} | "
                f"{r['roc_auc_mean']:.4f} ± {r['roc_auc_std']:.4f} | "
                f"{r['brier_score_mean']:.4f} ± {r['brier_score_std']:.4f} | "
                f"{r['recall_mean']:.4f} | {r['precision_mean']:.4f} | {r['f1_mean']:.4f} |"
            )
        lines.append("")

    lines.extend(
        [
            "---",
            "",
            "## 4. Baseline'a Göre Paired Fold Karşılaştırmaları (`Yöntem - Baseline`)",
            "",
            "*(Not: Brier Score genel olasılık tahmin hatasını ölçer; negatif fark genel olasılık tahmin hatasının azalmasını [iyileşme], pozitif fark ise genel olasılık tahmin hatasının artmasını ifade eder.)*",
            "",
            "| Senaryo | Model | Yöntem | Ort. AP Farkı (Mean ± Std) | AP Kazanan Fold (+/- /=) | Ort. Brier Farkı (Mean ± Std) | Brier İyileşen Fold | Ort. ROC-AUC Farkı |",
            "|---|---|---|---:|:---:|---:|:---:|---:|",
        ]
    )
    for _, r in paired_summary_df.iterrows():
        ap_wlt = f"{int(r['ap_positive_folds'])}/{int(r['ap_negative_folds'])}/{int(r['ap_zero_folds'])}"
        br_imp = f"{int(r['brier_improved_folds'])}/{int(r['n_folds'])}"
        lines.append(
            f"| `{r['scenario']}` | `{r['model']}` | `{r['method']}` | "
            f"{r['ap_diff_mean']:+.4f} ± {r['ap_diff_std']:.4f} | {ap_wlt} | "
            f"{r['brier_score_diff_mean']:+.4f} ± {r['brier_score_diff_std']:.4f} | {br_imp} | "
            f"{r['roc_auc_diff_mean']:+.4f} |"
        )

    lines.extend(
        [
            "",
            "---",
            "",
            "## 5. Metodolojik Sınırlılıklar",
            "",
            "1. Bu aşamada hiperparametre optimizasyonu, karar eşiği (threshold) optimizasyonu ve olasılık kalibrasyonu yapılmamıştır.",
            "2. Balanced sample weighting ve SMOTENC yöntemleri tahmin edilen olasılıkları pozitif sınıf lehine kaydırabildiği için Brier Score ve sabit `0.5` eşiğindeki Precision/Recall metrikleri birlikte değerlendirilmelidir.",
            "3. Brier Score yalnızca bir kalibrasyon metriği değildir; kalibrasyon (calibration), ayrıştırma gücü (resolution) ve belirsizlik (uncertainty) bileşenleriyle ilişkilidir. Bu nedenle Brier Score değişimleri tek başına kalibrasyon değişimi yerine genel olasılık tahmin hatasındaki değişim olarak yorumlanmalıdır.",
            "4. Nihai model seçimi bu deney kapsamında yapılmamıştır.",
        ]
    )
    return "\n".join(lines)


def run_class_imbalance_experiment(
    dataset_path: Path = DEFAULT_DATASET_PATH,
    manifest_path: Path = DEFAULT_MANIFEST_PATH,
    output_dir: Path = DEFAULT_CLASS_IMBALANCE_DIR,
    target: str = PRIMARY_TARGET,
    scenarios: Sequence[str] = VALID_SCENARIOS,
    n_splits: int = DEFAULT_CV_SPLITS,
    shuffle: bool = True,
    random_state: int = RANDOM_STATE,
    decision_threshold: float = DECISION_THRESHOLD,
    registry: ModelRegistry | None = None,
) -> dict[str, Any]:
    """
    Execute the full 26-condition class imbalance CV experiment and write all
    CSV, JSON, and Markdown outputs to `output_dir` without saving full-cohort models.
    """
    dataset_file = Path(dataset_path)
    if not dataset_file.exists():
        raise FileNotFoundError(f"Modeling dataset not found at: {dataset_file}")

    schema = load_feature_schema(manifest_path)
    if target not in schema.target_columns:
        raise ValueError(f"Invalid target '{target}'. Valid targets: {schema.target_columns}")

    df = pd.read_csv(dataset_file)
    if df.empty:
        raise ValueError("Modeling dataset is empty.")

    required_cols = set(schema.metadata_columns) | set(schema.all_feature_columns) | {target}
    missing_cols = sorted(required_cols - set(df.columns))
    if missing_cols:
        raise ValueError(f"Modeling dataset is missing required columns: {missing_cols}")

    dataset_fingerprint = compute_dataset_fingerprint(dataset_file)
    y = df[target]
    class_dist = compute_class_distribution(y)

    shared_splits = generate_cv_splits(
        y=y,
        n_splits=n_splits,
        shuffle=shuffle,
        random_state=random_state,
    )
    splits_fingerprint = compute_splits_fingerprint(shared_splits)

    active_registry = registry or get_default_registry()
    metadata_df = df[list(schema.metadata_columns)].copy()

    summary_rows: list[dict[str, Any]] = []
    fold_rows: list[dict[str, Any]] = []
    oof_frames: list[pd.DataFrame] = []
    fold_distributions: list[dict[str, Any]] | None = None

    for method in IMBALANCE_METHODS:
        for scenario in scenarios:
            selected_features, categorical_features, numeric_features = resolve_scenario_features(
                scenario=scenario,
                schema=schema,
            )
            X = prepare_feature_matrix(
                df=df,
                feature_columns=selected_features,
                categorical_columns=categorical_features,
                metadata_columns=schema.metadata_columns,
                target_columns=schema.target_columns,
                excluded_columns=schema.excluded_columns,
            )

            for model_name in method.models:
                logger.info(
                    "Class imbalance CV | method=%s | scenario=%s | model=%s",
                    method.key,
                    scenario,
                    model_name,
                )

                fit_params_factory: Callable[[pd.DataFrame, np.ndarray], dict[str, Any]] | None = None
                if method.sampling_strategy is not None:
                    pipeline: Any = build_smotenc_pipeline(
                        model_name=model_name,
                        categorical_features=categorical_features,
                        numeric_features=numeric_features,
                        sampling_strategy=method.sampling_strategy,
                        k_neighbors=method.k_neighbors or SMOTENC_K_NEIGHBORS,
                        random_state=random_state,
                        registry=active_registry,
                    )
                else:
                    pipeline = active_registry.create_pipeline(
                        name=model_name,
                        categorical_features=categorical_features,
                        numeric_features=numeric_features,
                        random_state=random_state,
                    )
                    if method.uses_sample_weight:
                        fit_params_factory = balanced_sample_weight_fit_params

                cv_res = run_cross_validation(
                    pipeline=pipeline,
                    X=X,
                    y=y,
                    metadata_df=metadata_df,
                    scenario=scenario,
                    target=target,
                    model_name=model_name,
                    splits=shared_splits,
                    n_splits=n_splits,
                    shuffle=shuffle,
                    random_state=random_state,
                    decision_threshold=decision_threshold,
                    fit_params_factory=fit_params_factory,
                )

                if fold_distributions is None:
                    fold_distributions = cv_res.fold_distributions

                summary_row: dict[str, Any] = {
                    "method": method.key,
                    "method_label": method.label,
                    "scenario": scenario,
                    "target": target,
                    "model": model_name,
                    "n_samples": class_dist["n_samples"],
                    "n_positive": class_dist["n_positive"],
                    "positive_rate_pct": class_dist["positive_rate_pct"],
                    "decision_threshold": decision_threshold,
                    "threshold_optimized": False,
                }
                for metric in METRIC_PRIORITY:
                    summary_row[f"{metric}_mean"] = cv_res.summary_metrics[metric]["mean"]
                    summary_row[f"{metric}_std"] = cv_res.summary_metrics[metric]["std"]
                    summary_row[f"{metric}_oof"] = cv_res.oof_metrics[metric]
                summary_rows.append(summary_row)

                for fm in cv_res.fold_metrics:
                    fold_row: dict[str, Any] = {
                        "method": method.key,
                        "method_label": method.label,
                        "scenario": scenario,
                        "target": target,
                        "model": model_name,
                        "fold": int(fm["fold"]),
                    }
                    for metric in METRIC_PRIORITY:
                        fold_row[metric] = float(fm[metric])
                    fold_rows.append(fold_row)

                oof_df = cv_res.oof_predictions.copy()
                oof_df.insert(0, "scenario", scenario)
                oof_df.insert(0, "method", method.key)
                oof_frames.append(oof_df)

    summary_df = pd.DataFrame(summary_rows)
    fold_df = pd.DataFrame(fold_rows)
    oof_all_df = pd.concat(oof_frames, ignore_index=True)
    paired_df, paired_summary_df = build_paired_fold_comparisons(fold_df)

    out_dir = Path(output_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    summary_csv_path = out_dir / "summary_metrics.csv"
    fold_csv_path = out_dir / "fold_metrics.csv"
    oof_csv_path = out_dir / "oof_predictions.csv"
    paired_csv_path = out_dir / "paired_fold_comparisons.csv"
    paired_summary_csv_path = out_dir / "paired_summary.csv"
    report_md_path = out_dir / "experiment_report.md"
    summary_json_path = out_dir / "experiment_summary.json"

    summary_df.to_csv(summary_csv_path, index=False)
    fold_df.to_csv(fold_csv_path, index=False)
    oof_all_df.to_csv(oof_csv_path, index=False)
    paired_df.to_csv(paired_csv_path, index=False)
    paired_summary_df.to_csv(paired_summary_csv_path, index=False)

    model_params = {
        name: active_registry.create_estimator(name, random_state=random_state).get_params()
        for name in DEFAULT_BASELINE_MODELS
    }

    payload: dict[str, Any] = {
        "experiment_name": "class_imbalance",
        "manifest_version": schema.version,
        "observation_date": schema.observation_date,
        "dataset_cutoff_date": schema.dataset_cutoff_date,
        "dataset_path": to_relative_path(dataset_file),
        "manifest_path": to_relative_path(manifest_path),
        "dataset_row_count": int(len(df)),
        "dataset_fingerprint": dataset_fingerprint,
        "target": target,
        "class_distribution": class_dist,
        "scenarios": list(scenarios),
        "cv_config": {
            "strategy": "StratifiedKFold",
            "n_splits": n_splits,
            "shuffle": shuffle,
            "random_state": random_state,
            "decision_threshold": decision_threshold,
            "threshold_optimized": False,
            "splits_fingerprint": splits_fingerprint,
            "fold_distributions": fold_distributions or [],
        },
        "methods": [
            {
                "key": m.key,
                "label": m.label,
                "models": list(m.models),
                "uses_sample_weight": m.uses_sample_weight,
                "sampling_strategy": m.sampling_strategy,
                "k_neighbors": m.k_neighbors,
                "description": m.description,
            }
            for m in IMBALANCE_METHODS
        ],
        "model_parameters": model_params,
        "condition_count": len(summary_rows),
        "fold_evaluation_count": len(fold_rows),
        "summary_metrics": summary_rows,
        "paired_summary": paired_summary_df.to_dict(orient="records"),
        "output_files": {
            "summary_metrics_csv": to_relative_path(summary_csv_path),
            "fold_metrics_csv": to_relative_path(fold_csv_path),
            "oof_predictions_csv": to_relative_path(oof_csv_path),
            "paired_fold_comparisons_csv": to_relative_path(paired_csv_path),
            "paired_summary_csv": to_relative_path(paired_summary_csv_path),
            "experiment_report_md": to_relative_path(report_md_path),
        },
    }

    report_md = _render_experiment_markdown(payload, summary_df, paired_summary_df)
    report_md_path.write_text(report_md, encoding="utf-8")

    with open(summary_json_path, "w", encoding="utf-8") as f:
        json.dump(payload, f, indent=2, ensure_ascii=False, default=str)

    logger.info(
        "Class imbalance experiment complete (%d conditions, %d fold evaluations). Outputs in %s",
        len(summary_rows),
        len(fold_rows),
        to_relative_path(out_dir),
    )
    return payload


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Run class imbalance CV experiment on target_churn_365d."
    )
    parser.add_argument("--dataset-path", type=Path, default=DEFAULT_DATASET_PATH)
    parser.add_argument("--manifest-path", type=Path, default=DEFAULT_MANIFEST_PATH)
    parser.add_argument("--output-dir", type=Path, default=DEFAULT_CLASS_IMBALANCE_DIR)
    parser.add_argument("--target", type=str, default=PRIMARY_TARGET)
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> None:
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s [%(levelname)s] %(message)s",
        datefmt="%Y-%m-%d %H:%M:%S",
    )
    args = parse_args(argv)
    run_class_imbalance_experiment(
        dataset_path=args.dataset_path,
        manifest_path=args.manifest_path,
        output_dir=args.output_dir,
        target=args.target,
    )


if __name__ == "__main__":
    main()
