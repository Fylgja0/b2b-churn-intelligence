"""
Independent Temporal Feature Ablation Experiment:
`account_age_days_at_t0` vs `subscription_tenure_days_at_t0`.

Reuses the existing ML modeling infrastructure (`experiment_config`, `preprocessing`,
`model_registry`, `cross_validation`, `train`, `evaluation.metrics`) without modifying
`feature_manifest.json`, `churn_modeling_dataset.csv`, or `build_features.py`.

Evaluates three in-memory feature variants across both region scenarios
(`region_included`, `region_excluded`) and all four baseline models on `target_churn_365d`
using identical 5-fold `StratifiedKFold(random_state=42)` splits:
  - Variant A (`variant_a_both`): keeps both `account_age_days_at_t0` and `subscription_tenure_days_at_t0`
  - Variant B (`variant_b_account_age_only`): keeps `account_age_days_at_t0`, drops `subscription_tenure_days_at_t0`
  - Variant C (`variant_c_subscription_tenure_only`): keeps `subscription_tenure_days_at_t0`, drops `account_age_days_at_t0`
"""

from __future__ import annotations

import argparse
import hashlib
import json
import logging
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Sequence

import numpy as np
import pandas as pd
from scipy.stats import spearmanr

from ml.src.evaluation.metrics import compute_class_distribution
from ml.src.models.cross_validation import generate_cv_splits, run_cross_validation
from ml.src.models.experiment_config import (
    DECISION_THRESHOLD,
    DEFAULT_BASELINE_MODELS,
    DEFAULT_CV_SPLITS,
    DEFAULT_DATASET_PATH,
    DEFAULT_EXPERIMENTS_REPORTS_DIR,
    DEFAULT_MANIFEST_PATH,
    FeatureSchema,
    PRIMARY_TARGET,
    RANDOM_STATE,
    VALID_SCENARIOS,
    load_feature_schema,
    resolve_scenario_features,
    to_relative_path,
)
from ml.src.models.model_registry import ModelRegistry, get_default_registry
from ml.src.models.preprocessing import prepare_feature_matrix
from ml.src.models.train import compute_dataset_fingerprint

logger = logging.getLogger(__name__)

ACCOUNT_AGE_COL = "account_age_days_at_t0"
SUBSCRIPTION_TENURE_COL = "subscription_tenure_days_at_t0"

DEFAULT_TEMPORAL_ABLATION_DIR = DEFAULT_EXPERIMENTS_REPORTS_DIR / "temporal_feature_ablation"
DEFAULT_TEMPORAL_ABLATION_REPORT_PATH = (
    DEFAULT_EXPERIMENTS_REPORTS_DIR.parent / "temporal_feature_ablation_report.md"
)


@dataclass(frozen=True)
class FeatureVariant:
    """Definition of an in-memory temporal feature ablation variant."""

    key: str
    label: str
    dropped_temporal_features: tuple[str, ...]
    description: str


TEMPORAL_VARIANTS: tuple[FeatureVariant, ...] = (
    FeatureVariant(
        key="variant_a_both",
        label="Variant A – Both",
        dropped_temporal_features=(),
        description=(
            "Reference v1.1.0 Slim-No-Lag feature set keeping both "
            "`account_age_days_at_t0` and `subscription_tenure_days_at_t0`."
        ),
    ),
    FeatureVariant(
        key="variant_b_account_age_only",
        label="Variant B – Account Age Only",
        dropped_temporal_features=(SUBSCRIPTION_TENURE_COL,),
        description=(
            "Keeps `account_age_days_at_t0` and removes `subscription_tenure_days_at_t0`."
        ),
    ),
    FeatureVariant(
        key="variant_c_subscription_tenure_only",
        label="Variant C – Subscription Tenure Only",
        dropped_temporal_features=(ACCOUNT_AGE_COL,),
        description=(
            "Keeps `subscription_tenure_days_at_t0` and removes `account_age_days_at_t0`."
        ),
    ),
)


def resolve_variant_features(
    scenario: str,
    variant: FeatureVariant,
    schema: FeatureSchema,
) -> tuple[list[str], list[str], list[str]]:
    """
    Resolve `(selected_features, categorical_features, numeric_features)` for a
    `(scenario, variant)` pair without mutating the underlying manifest schema.
    """
    selected, categorical, numeric = resolve_scenario_features(scenario, schema)
    dropped = set(variant.dropped_temporal_features)

    var_selected = [c for c in selected if c not in dropped]
    var_categorical = [c for c in categorical if c not in dropped]
    var_numeric = [c for c in numeric if c not in dropped]
    return var_selected, var_categorical, var_numeric


def compute_splits_fingerprint(splits: Sequence[tuple[np.ndarray, np.ndarray]]) -> str:
    """Compute a deterministic SHA-256 fingerprint of exact CV fold assignments."""
    hasher = hashlib.sha256()
    for fold_idx, (train_idx, val_idx) in enumerate(splits):
        hasher.update(f"fold={fold_idx}:train=".encode("utf-8"))
        hasher.update(np.asarray(train_idx, dtype=np.int64).tobytes())
        hasher.update(b":val=")
        hasher.update(np.asarray(val_idx, dtype=np.int64).tobytes())
    return hasher.hexdigest()


def build_paired_fold_comparisons(
    fold_df: pd.DataFrame,
    baseline_variant_key: str = "variant_a_both",
) -> tuple[pd.DataFrame, pd.DataFrame]:
    """
    Compute exact per-fold paired differences (`variant - baseline_variant`) for
    Average Precision, ROC-AUC, and Brier Score across `(scenario, model, fold)`.
    """
    base = fold_df[fold_df["variant"] == baseline_variant_key].set_index(
        ["scenario", "model", "fold"]
    )
    paired_rows: list[dict[str, Any]] = []

    for variant in TEMPORAL_VARIANTS:
        if variant.key == baseline_variant_key:
            continue
        comp = fold_df[fold_df["variant"] == variant.key].set_index(
            ["scenario", "model", "fold"]
        )
        for idx, row in comp.iterrows():
            scenario, model, fold = idx
            base_row = base.loc[idx]
            paired_rows.append(
                {
                    "scenario": scenario,
                    "model": model,
                    "comparison": f"{variant.key}_vs_{baseline_variant_key}",
                    "variant": variant.key,
                    "variant_label": variant.label,
                    "baseline_variant": baseline_variant_key,
                    "fold": int(fold),
                    "ap_variant": float(row["average_precision"]),
                    "ap_baseline": float(base_row["average_precision"]),
                    "ap_diff": float(row["average_precision"] - base_row["average_precision"]),
                    "roc_auc_variant": float(row["roc_auc"]),
                    "roc_auc_baseline": float(base_row["roc_auc"]),
                    "roc_auc_diff": float(row["roc_auc"] - base_row["roc_auc"]),
                    "brier_score_variant": float(row["brier_score"]),
                    "brier_score_baseline": float(base_row["brier_score"]),
                    "brier_score_diff": float(row["brier_score"] - base_row["brier_score"]),
                }
            )

    paired_df = pd.DataFrame(paired_rows)
    summary_rows: list[dict[str, Any]] = []
    if not paired_df.empty:
        grouped = paired_df.groupby(
            ["scenario", "model", "comparison", "variant", "variant_label"], sort=False
        )
        for (scenario, model, comparison, variant_key, variant_label), grp in grouped:
            ap_diffs = grp["ap_diff"].to_numpy(dtype=float)
            roc_diffs = grp["roc_auc_diff"].to_numpy(dtype=float)
            brier_diffs = grp["brier_score_diff"].to_numpy(dtype=float)
            summary_rows.append(
                {
                    "scenario": scenario,
                    "model": model,
                    "comparison": comparison,
                    "variant": variant_key,
                    "variant_label": variant_label,
                    "n_folds": int(len(grp)),
                    "ap_diff_mean": float(np.mean(ap_diffs)),
                    "ap_diff_std": float(np.std(ap_diffs, ddof=1)) if len(ap_diffs) > 1 else 0.0,
                    "ap_diff_min": float(np.min(ap_diffs)),
                    "ap_diff_max": float(np.max(ap_diffs)),
                    "ap_positive_folds": int(np.sum(ap_diffs > 0.0)),
                    "ap_negative_folds": int(np.sum(ap_diffs < 0.0)),
                    "ap_zero_folds": int(np.sum(ap_diffs == 0.0)),
                    "roc_auc_diff_mean": float(np.mean(roc_diffs)),
                    "roc_auc_diff_std": float(np.std(roc_diffs, ddof=1)) if len(roc_diffs) > 1 else 0.0,
                    "brier_score_diff_mean": float(np.mean(brier_diffs)),
                    "brier_score_diff_std": (
                        float(np.std(brier_diffs, ddof=1)) if len(brier_diffs) > 1 else 0.0
                    ),
                }
            )

    paired_summary_df = pd.DataFrame(summary_rows)
    return paired_df, paired_summary_df


def run_temporal_feature_ablation(
    dataset_path: Path = DEFAULT_DATASET_PATH,
    manifest_path: Path = DEFAULT_MANIFEST_PATH,
    output_dir: Path = DEFAULT_TEMPORAL_ABLATION_DIR,
    target: str = PRIMARY_TARGET,
    scenarios: Sequence[str] = VALID_SCENARIOS,
    models: Sequence[str] = DEFAULT_BASELINE_MODELS,
    n_splits: int = DEFAULT_CV_SPLITS,
    shuffle: bool = True,
    random_state: int = RANDOM_STATE,
    decision_threshold: float = DECISION_THRESHOLD,
    registry: ModelRegistry | None = None,
) -> dict[str, Any]:
    """
    Execute the independent temporal feature ablation experiment across all
    `(variant, scenario, model)` combinations using identical CV fold splits.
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

    required_cols = (
        set(schema.metadata_columns) | set(schema.all_feature_columns) | {target}
    )
    missing_cols = sorted(required_cols - set(df.columns))
    if missing_cols:
        raise ValueError(f"Modeling dataset is missing required columns: {missing_cols}")

    dataset_fingerprint = compute_dataset_fingerprint(dataset_file)
    y = df[target]
    class_dist = compute_class_distribution(y)

    # Single shared StratifiedKFold split used identically across all variants, scenarios, and models
    shared_splits = generate_cv_splits(
        y=y,
        n_splits=n_splits,
        shuffle=shuffle,
        random_state=random_state,
    )
    splits_fingerprint = compute_splits_fingerprint(shared_splits)

    spearman_res = spearmanr(
        df[ACCOUNT_AGE_COL].to_numpy(dtype=float),
        df[SUBSCRIPTION_TENURE_COL].to_numpy(dtype=float),
    )
    spearman_rho = float(spearman_res.statistic)

    active_registry = registry or get_default_registry()
    metadata_df = df[list(schema.metadata_columns)].copy()

    summary_rows: list[dict[str, Any]] = []
    fold_rows: list[dict[str, Any]] = []
    fold_distributions: list[dict[str, Any]] | None = None
    variant_configs: list[dict[str, Any]] = []

    for variant in TEMPORAL_VARIANTS:
        for scenario in scenarios:
            selected_features, categorical_features, numeric_features = resolve_variant_features(
                scenario=scenario,
                variant=variant,
                schema=schema,
            )

            # Leakage & metadata guard via existing prepare_feature_matrix
            X = prepare_feature_matrix(
                df=df,
                feature_columns=selected_features,
                categorical_columns=categorical_features,
                metadata_columns=schema.metadata_columns,
                target_columns=schema.target_columns,
                excluded_columns=schema.excluded_columns,
            )

            variant_configs.append(
                {
                    "variant": variant.key,
                    "variant_label": variant.label,
                    "scenario": scenario,
                    "selected_features": selected_features,
                    "categorical_features": categorical_features,
                    "numeric_features": numeric_features,
                    "dropped_temporal_features": list(variant.dropped_temporal_features),
                }
            )

            for model_name in models:
                logger.info(
                    "Temporal ablation | variant=%s | scenario=%s | model=%s",
                    variant.key,
                    scenario,
                    model_name,
                )
                pipeline = active_registry.create_pipeline(
                    name=model_name,
                    categorical_features=categorical_features,
                    numeric_features=numeric_features,
                    random_state=random_state,
                )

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
                )

                if fold_distributions is None:
                    fold_distributions = cv_res.fold_distributions

                summary_rows.append(
                    {
                        "variant": variant.key,
                        "variant_label": variant.label,
                        "scenario": scenario,
                        "target": target,
                        "model": model_name,
                        "n_features": len(selected_features),
                        "n_categorical": len(categorical_features),
                        "n_numeric": len(numeric_features),
                        "average_precision_mean": cv_res.summary_metrics["average_precision"]["mean"],
                        "average_precision_std": cv_res.summary_metrics["average_precision"]["std"],
                        "average_precision_oof": cv_res.oof_metrics["average_precision"],
                        "roc_auc_mean": cv_res.summary_metrics["roc_auc"]["mean"],
                        "roc_auc_std": cv_res.summary_metrics["roc_auc"]["std"],
                        "roc_auc_oof": cv_res.oof_metrics["roc_auc"],
                        "brier_score_mean": cv_res.summary_metrics["brier_score"]["mean"],
                        "brier_score_std": cv_res.summary_metrics["brier_score"]["std"],
                        "brier_score_oof": cv_res.oof_metrics["brier_score"],
                        "recall_mean": cv_res.summary_metrics["recall"]["mean"],
                        "precision_mean": cv_res.summary_metrics["precision"]["mean"],
                        "f1_mean": cv_res.summary_metrics["f1"]["mean"],
                    }
                )

                for fm in cv_res.fold_metrics:
                    fold_rows.append(
                        {
                            "variant": variant.key,
                            "variant_label": variant.label,
                            "scenario": scenario,
                            "target": target,
                            "model": model_name,
                            "fold": int(fm["fold"]),
                            "average_precision": float(fm["average_precision"]),
                            "roc_auc": float(fm["roc_auc"]),
                            "brier_score": float(fm["brier_score"]),
                            "recall": float(fm["recall"]),
                            "precision": float(fm["precision"]),
                            "f1": float(fm["f1"]),
                        }
                    )

    summary_df = pd.DataFrame(summary_rows)
    fold_df = pd.DataFrame(fold_rows)
    paired_df, paired_summary_df = build_paired_fold_comparisons(fold_df)

    out_dir = Path(output_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    summary_csv_path = out_dir / "summary_metrics.csv"
    fold_csv_path = out_dir / "fold_metrics.csv"
    paired_csv_path = out_dir / "paired_fold_comparisons.csv"
    paired_summary_csv_path = out_dir / "paired_summary.csv"
    summary_json_path = out_dir / "ablation_summary.json"

    summary_df.to_csv(summary_csv_path, index=False)
    fold_df.to_csv(fold_csv_path, index=False)
    paired_df.to_csv(paired_csv_path, index=False)
    paired_summary_df.to_csv(paired_summary_csv_path, index=False)

    payload: dict[str, Any] = {
        "experiment_name": "temporal_feature_ablation",
        "manifest_version": schema.version,
        "observation_date": schema.observation_date,
        "dataset_cutoff_date": schema.dataset_cutoff_date,
        "dataset_path": to_relative_path(dataset_file),
        "manifest_path": to_relative_path(manifest_path),
        "dataset_row_count": int(len(df)),
        "dataset_fingerprint": dataset_fingerprint,
        "target": target,
        "class_distribution": class_dist,
        "spearman_age_vs_tenure": spearman_rho,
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
        "scenarios": list(scenarios),
        "models": list(models),
        "variant_configs": variant_configs,
        "summary_metrics": summary_rows,
        "paired_summary": paired_summary_df.to_dict(orient="records"),
        "output_files": {
            "summary_metrics_csv": to_relative_path(summary_csv_path),
            "fold_metrics_csv": to_relative_path(fold_csv_path),
            "paired_fold_comparisons_csv": to_relative_path(paired_csv_path),
            "paired_summary_csv": to_relative_path(paired_summary_csv_path),
        },
    }

    with open(summary_json_path, "w", encoding="utf-8") as f:
        json.dump(payload, f, indent=2)

    logger.info("Temporal feature ablation completed. Outputs written to %s", to_relative_path(out_dir))
    return payload


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Run independent temporal feature ablation (account_age_days_at_t0 vs subscription_tenure_days_at_t0)."
    )
    parser.add_argument("--dataset-path", type=Path, default=DEFAULT_DATASET_PATH)
    parser.add_argument("--manifest-path", type=Path, default=DEFAULT_MANIFEST_PATH)
    parser.add_argument("--output-dir", type=Path, default=DEFAULT_TEMPORAL_ABLATION_DIR)
    parser.add_argument("--target", type=str, default=PRIMARY_TARGET)
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> None:
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s [%(levelname)s] %(message)s",
        datefmt="%Y-%m-%d %H:%M:%S",
    )
    args = parse_args(argv)
    run_temporal_feature_ablation(
        dataset_path=args.dataset_path,
        manifest_path=args.manifest_path,
        output_dir=args.output_dir,
        target=args.target,
    )


if __name__ == "__main__":
    main()
