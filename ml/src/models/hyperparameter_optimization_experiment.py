"""
Nested Hyperparameter Optimization Experiment Runner (`target_churn_365d`).

Evaluates Gradient Boosting hyperparameter optimization in a strict nested
cross-validation setup without data leakage across four configurations:
  1. `baseline_gb_region_included`: Gradient Boosting (`region_included`, baseline)
  2. `baseline_gb_region_excluded`: Gradient Boosting (`region_excluded`, baseline)
  3. `balanced_gb_region_included`: Gradient Boosting (`region_included`, balanced_sample_weight)
  4. `balanced_gb_region_excluded`: Gradient Boosting (`region_excluded`, balanced_sample_weight)

Search space per configuration (17 candidates total):
  - Baseline reference (1 candidate):
      `n_estimators=100, learning_rate=0.1, max_depth=3, min_samples_leaf=1`
  - Alternative grid (16 candidates):
      `n_estimators=[100, 150]`, `learning_rate=[0.05, 0.1]`,
      `max_depth=[1, 2]`, `min_samples_leaf=[5, 10]`

Nested CV structure (default `n_splits=5`):
  - Outer CV: `StratifiedKFold(n_splits=n_splits, shuffle=True, random_state=42)` (default 5-fold)
    via `generate_cv_splits()`.
  - Inner CV: `StratifiedKFold(n_splits=n_splits, shuffle=True, random_state=42)` (default 5-fold)
    per outer training fold via `GridSearchCV(scoring="average_precision", refit=True,
    n_jobs=1, pre_dispatch=1, return_train_score=False, error_score="raise")`.

No probability calibration (Sigmoid or Isotonic) and no F1-optimal threshold
optimization are applied in this experiment. Brier Score and Log Loss are
reported strictly on uncalibrated probabilities.
No full-cohort `.joblib` model artifacts are saved.
"""

from __future__ import annotations

import argparse
import json
import logging
from pathlib import Path
from typing import Any, Sequence

import matplotlib

matplotlib.use("Agg")

import matplotlib.pyplot as plt
import numpy as np
import pandas as pd
from sklearn.base import clone
from sklearn.model_selection import GridSearchCV, ParameterGrid, StratifiedKFold

from ml.src.evaluation.metrics import compute_class_distribution, validate_binary_target
from ml.src.models.cross_validation import (
    generate_cv_splits,
    summarize_fold_class_distributions,
    validate_cv_splits,
)
from ml.src.models.experiment_config import (
    DEFAULT_CV_SPLITS,
    DEFAULT_DATASET_PATH,
    DEFAULT_EXPERIMENTS_REPORTS_DIR,
    DEFAULT_MANIFEST_PATH,
    PRIMARY_TARGET,
    RANDOM_STATE,
    SCENARIO_REGION_EXCLUDED,
    SCENARIO_REGION_INCLUDED,
    load_feature_schema,
    resolve_scenario_features,
    to_relative_path,
)
from ml.src.models.model_registry import ModelRegistry, get_default_registry
from ml.src.models.preprocessing import prepare_feature_matrix
from ml.src.models.probability_calibration_experiment import (
    EXPECTED_DATASET_FINGERPRINT,
    EXPECTED_N_POSITIVE,
    EXPECTED_N_SAMPLES,
    EXPECTED_SPLITS_FINGERPRINT,
    BalancedSampleWeightClassifier,
    CalibrationModelConfig,
)
from ml.src.models.temporal_feature_ablation import compute_splits_fingerprint
from ml.src.models.threshold_optimization_experiment import (
    _extract_positive_proba,
    _summarize_metric_values,
    compute_decision_metrics,
    compute_probability_metrics,
    select_top_k_predictions,
)
from ml.src.models.train import compute_dataset_fingerprint

logger = logging.getLogger(__name__)

DEFAULT_HYPERPARAMETER_OPTIMIZATION_DIR = (
    DEFAULT_EXPERIMENTS_REPORTS_DIR / "hyperparameter_optimization"
)

HYPERPARAM_MODEL_CONFIGS: tuple[CalibrationModelConfig, ...] = (
    CalibrationModelConfig(
        key="baseline_gb_region_included",
        label="Baseline GB (region_included)",
        model_name="gradient_boosting",
        scenario=SCENARIO_REGION_INCLUDED,
        imbalance_method="baseline",
    ),
    CalibrationModelConfig(
        key="baseline_gb_region_excluded",
        label="Baseline GB (region_excluded)",
        model_name="gradient_boosting",
        scenario=SCENARIO_REGION_EXCLUDED,
        imbalance_method="baseline",
    ),
    CalibrationModelConfig(
        key="balanced_gb_region_included",
        label="Balanced GB (region_included)",
        model_name="gradient_boosting",
        scenario=SCENARIO_REGION_INCLUDED,
        imbalance_method="balanced_sample_weight",
    ),
    CalibrationModelConfig(
        key="balanced_gb_region_excluded",
        label="Balanced GB (region_excluded)",
        model_name="gradient_boosting",
        scenario=SCENARIO_REGION_EXCLUDED,
        imbalance_method="balanced_sample_weight",
    ),
)

BASELINE_GB_PARAMS: dict[str, Any] = {
    "n_estimators": 100,
    "learning_rate": 0.1,
    "max_depth": 3,
    "min_samples_leaf": 1,
}

ALTERNATIVE_GB_PARAM_GRID: dict[str, list[Any]] = {
    "n_estimators": [100, 150],
    "learning_rate": [0.05, 0.1],
    "max_depth": [1, 2],
    "min_samples_leaf": [5, 10],
}

PROBABILITY_METRIC_KEYS: tuple[str, ...] = (
    "average_precision",
    "roc_auc",
    "brier_score",
    "log_loss",
)

# True = higher is better, False = lower is better
METRIC_HIGHER_IS_BETTER: dict[str, bool] = {
    "average_precision": True,
    "roc_auc": True,
    "brier_score": False,
    "log_loss": False,
}

TOP_K_CAPACITIES: tuple[tuple[str, float], ...] = (
    ("top_5", 0.05),
    ("top_10", 0.10),
    ("top_15", 0.15),
    ("top_20", 0.20),
)

REFERENCE_BENCHMARK: dict[str, Any] = {
    "config_key": "balanced_gb_region_excluded",
    "calibration": "sigmoid",
    "average_precision_mean": 0.1907,
    "roc_auc_mean": 0.5927,
}


def get_param_prefix(imbalance_method: str) -> str:
    """
    Return the scikit-learn parameter prefix for the classifier step based on
    `imbalance_method`:
      - `"baseline"` -> `"classifier__"`
      - `"balanced_sample_weight"` -> `"estimator__classifier__"`
    """
    if imbalance_method == "baseline":
        return "classifier__"
    if imbalance_method == "balanced_sample_weight":
        return "estimator__classifier__"
    raise ValueError(f"Unsupported imbalance_method: '{imbalance_method}'.")


def build_gb_param_grid(imbalance_method: str) -> list[dict[str, list[Any]]]:
    """
    Build the 17-candidate `GridSearchCV` parameter grid (1 baseline reference +
    16 alternative combinations) with parameter names resolved for `imbalance_method`.
    """
    prefix = get_param_prefix(imbalance_method)
    baseline_block = {
        f"{prefix}{param}": [value] for param, value in BASELINE_GB_PARAMS.items()
    }
    alternative_block = {
        f"{prefix}{param}": list(values)
        for param, values in ALTERNATIVE_GB_PARAM_GRID.items()
    }
    grid = [baseline_block, alternative_block]
    n_candidates = len(ParameterGrid(grid))
    if n_candidates != 17:
        raise RuntimeError(f"Expected 17 hyperparameter candidates, got {n_candidates}.")
    return grid


def build_gb_estimator(
    config: CalibrationModelConfig,
    categorical_features: Sequence[str],
    numeric_features: Sequence[str],
    random_state: int = RANDOM_STATE,
    registry: ModelRegistry | None = None,
) -> Any:
    """
    Construct the uncalibrated Gradient Boosting estimator for `config`,
    wrapping with `BalancedSampleWeightClassifier` when
    `config.imbalance_method == "balanced_sample_weight"`.
    """
    if config.model_name != "gradient_boosting":
        raise ValueError(
            f"Hyperparameter optimization supports only 'gradient_boosting', got '{config.model_name}'."
        )
    active_registry = registry or get_default_registry()
    base_pipeline = active_registry.create_pipeline(
        name=config.model_name,
        categorical_features=categorical_features,
        numeric_features=numeric_features,
        random_state=random_state,
    )
    if config.imbalance_method == "baseline":
        return base_pipeline
    if config.imbalance_method == "balanced_sample_weight":
        return BalancedSampleWeightClassifier(estimator=base_pipeline)
    raise ValueError(f"Unsupported imbalance_method: '{config.imbalance_method}'.")


def _compute_top_k_metrics(
    y_true: np.ndarray,
    y_prob: np.ndarray,
) -> dict[str, float]:
    """
    Compute Top-5/10/15/20% Precision, Recall, and Precision Lift on outer
    validation probabilities using label-independent stable ranking.
    """
    metrics: dict[str, float] = {}
    for prefix, fraction in TOP_K_CAPACITIES:
        y_pred, _, _ = select_top_k_predictions(y_prob=y_prob, capacity_fraction=fraction)
        dec = compute_decision_metrics(y_true=y_true, y_pred=y_pred)
        metrics[f"{prefix}_precision"] = float(dec["precision"])
        metrics[f"{prefix}_recall"] = float(dec["recall"])
        metrics[f"{prefix}_lift"] = float(dec["precision_lift"])
    return metrics


def _get_topk_metric_keys() -> list[str]:
    keys: list[str] = []
    for prefix, _ in TOP_K_CAPACITIES:
        keys.extend([f"{prefix}_precision", f"{prefix}_recall", f"{prefix}_lift"])
    return keys


def evaluate_config_nested_hyperparams(
    config: CalibrationModelConfig,
    estimator: Any,
    X: pd.DataFrame,
    y: np.ndarray,
    metadata_df: pd.DataFrame,
    outer_splits: Sequence[tuple[np.ndarray, np.ndarray]],
    target: str = PRIMARY_TARGET,
    n_splits: int = DEFAULT_CV_SPLITS,
    shuffle: bool = True,
    random_state: int = RANDOM_STATE,
) -> dict[str, Any]:
    """
    Execute nested hyperparameter optimization for a single Gradient Boosting
    configuration across all outer CV folds without validation leakage.

    For each outer fold:
      1. Fit fixed baseline Gradient Boosting on `(X_train, y_train)` and evaluate on `(X_val, y_val)`.
      2. Run `n_splits`-fold (default 5-fold) inner `GridSearchCV(scoring="average_precision",
         refit=True, n_jobs=1, pre_dispatch=1, return_train_score=False, error_score="raise")`
         on `(X_train, y_train)`.
      3. Evaluate `grid_search.best_estimator_` on `(X_val, y_val)`.
      4. Record inner CV search results, outer fold metrics, OOF predictions, and paired diffs.
    """
    n_samples = len(X)
    validated_splits = validate_cv_splits(outer_splits, n_samples=n_samples)
    prefix = get_param_prefix(config.imbalance_method)
    param_grid = build_gb_param_grid(config.imbalance_method)
    topk_keys = _get_topk_metric_keys()

    oof_prob_by_variant: dict[str, np.ndarray] = {
        "baseline": np.full(n_samples, np.nan, dtype=float),
        "tuned": np.full(n_samples, np.nan, dtype=float),
    }
    oof_fold = np.full(n_samples, -1, dtype=int)
    prediction_counts = np.zeros(n_samples, dtype=int)

    search_rows: list[dict[str, Any]] = []
    fold_rows: list[dict[str, Any]] = []
    paired_rows: list[dict[str, Any]] = []

    for fold_idx, (train_idx, val_idx) in enumerate(validated_splits):
        X_train = X.iloc[train_idx]
        y_train = y[train_idx]
        X_val = X.iloc[val_idx]
        y_val = y[val_idx]

        # 1. Baseline model with fixed baseline hyperparameters
        baseline_est = clone(estimator)
        baseline_est.set_params(
            **{f"{prefix}{k}": v for k, v in BASELINE_GB_PARAMS.items()}
        )
        baseline_est.fit(X_train, y_train)
        base_val_prob = _extract_positive_proba(
            baseline_est.predict_proba(X_val), baseline_est.classes_
        )

        # 2. Inner CV GridSearchCV strictly on outer training fold
        inner_cv = StratifiedKFold(
            n_splits=n_splits,
            shuffle=shuffle,
            random_state=random_state if shuffle else None,
        )
        grid_search = GridSearchCV(
            estimator=clone(estimator),
            param_grid=param_grid,
            scoring="average_precision",
            cv=inner_cv,
            refit=True,
            n_jobs=1,
            pre_dispatch=1,
            return_train_score=False,
            error_score="raise",
        )
        grid_search.fit(X_train, y_train)

        tuned_val_prob = _extract_positive_proba(
            grid_search.best_estimator_.predict_proba(X_val),
            grid_search.best_estimator_.classes_,
        )

        oof_prob_by_variant["baseline"][val_idx] = base_val_prob
        oof_prob_by_variant["tuned"][val_idx] = tuned_val_prob
        oof_fold[val_idx] = fold_idx
        prediction_counts[val_idx] += 1

        # Record all 17 inner CV candidates
        cv_results = grid_search.cv_results_
        n_cand = len(cv_results["params"])
        for cand_idx in range(n_cand):
            raw_params = cv_results["params"][cand_idx]
            clean_params = {
                param_name: raw_params[f"{prefix}{param_name}"]
                for param_name in BASELINE_GB_PARAMS
            }
            is_baseline_cand = all(
                clean_params[k] == BASELINE_GB_PARAMS[k] for k in BASELINE_GB_PARAMS
            )
            search_rows.append(
                {
                    "config_key": config.key,
                    "config_label": config.label,
                    "model": config.model_name,
                    "scenario": config.scenario,
                    "imbalance_method": config.imbalance_method,
                    "fold": int(fold_idx),
                    "candidate_index": int(cand_idx),
                    "is_baseline_candidate": bool(is_baseline_cand),
                    "n_estimators": int(clean_params["n_estimators"]),
                    "learning_rate": float(clean_params["learning_rate"]),
                    "max_depth": int(clean_params["max_depth"]),
                    "min_samples_leaf": int(clean_params["min_samples_leaf"]),
                    "mean_test_ap": float(cv_results["mean_test_score"][cand_idx]),
                    "std_test_ap": float(cv_results["std_test_score"][cand_idx]),
                    "rank_test_ap": int(cv_results["rank_test_score"][cand_idx]),
                    "mean_fit_time_sec": float(cv_results["mean_fit_time"][cand_idx]),
                    "std_fit_time_sec": float(cv_results["std_fit_time"][cand_idx]),
                    "mean_score_time_sec": float(cv_results["mean_score_time"][cand_idx]),
                }
            )

        best_clean_params = {
            param_name: grid_search.best_params_[f"{prefix}{param_name}"]
            for param_name in BASELINE_GB_PARAMS
        }
        inner_best_ap = float(grid_search.best_score_)

        # Evaluate both variants on untouched outer validation fold
        variant_metrics: dict[str, dict[str, float]] = {}
        for variant, val_prob, sel_params, cv_ap in (
            ("baseline", base_val_prob, BASELINE_GB_PARAMS, float("nan")),
            ("tuned", tuned_val_prob, best_clean_params, inner_best_ap),
        ):
            prob_m = compute_probability_metrics(y_true=y_val, y_prob=val_prob)
            topk_m = _compute_top_k_metrics(y_true=y_val, y_prob=val_prob)
            combined_m = {**prob_m, **topk_m}
            variant_metrics[variant] = combined_m

            fold_rows.append(
                {
                    "config_key": config.key,
                    "config_label": config.label,
                    "model": config.model_name,
                    "scenario": config.scenario,
                    "imbalance_method": config.imbalance_method,
                    "variant": variant,
                    "fold": int(fold_idx),
                    "n_samples": int(len(y_val)),
                    "n_positive": int(np.sum(y_val == 1)),
                    "selected_n_estimators": int(sel_params["n_estimators"]),
                    "selected_learning_rate": float(sel_params["learning_rate"]),
                    "selected_max_depth": int(sel_params["max_depth"]),
                    "selected_min_samples_leaf": int(sel_params["min_samples_leaf"]),
                    "inner_cv_best_ap": cv_ap,
                    **combined_m,
                }
            )

        # Paired comparison (tuned - baseline) on matching outer validation fold
        paired_row: dict[str, Any] = {
            "config_key": config.key,
            "config_label": config.label,
            "model": config.model_name,
            "scenario": config.scenario,
            "imbalance_method": config.imbalance_method,
            "fold": int(fold_idx),
            "selected_n_estimators": int(best_clean_params["n_estimators"]),
            "selected_learning_rate": float(best_clean_params["learning_rate"]),
            "selected_max_depth": int(best_clean_params["max_depth"]),
            "selected_min_samples_leaf": int(best_clean_params["min_samples_leaf"]),
            "inner_cv_best_ap": inner_best_ap,
        }
        for metric in PROBABILITY_METRIC_KEYS:
            b_val = float(variant_metrics["baseline"][metric])
            t_val = float(variant_metrics["tuned"][metric])
            paired_row[f"{metric}_baseline"] = b_val
            paired_row[f"{metric}_tuned"] = t_val
            paired_row[f"{metric}_diff"] = t_val - b_val
        for metric in topk_keys:
            b_val = float(variant_metrics["baseline"][metric])
            t_val = float(variant_metrics["tuned"][metric])
            paired_row[f"{metric}_baseline"] = b_val
            paired_row[f"{metric}_tuned"] = t_val
            paired_row[f"{metric}_diff"] = t_val - b_val
        paired_rows.append(paired_row)

    if not np.all(prediction_counts == 1):
        raise RuntimeError(
            "OOF coverage invariant violated: every observation must be predicted exactly once."
        )

    oof_frames: list[pd.DataFrame] = []
    summary_rows: list[dict[str, Any]] = []
    fold_df_cfg = pd.DataFrame(fold_rows)

    for variant in ("baseline", "tuned"):
        v_prob = oof_prob_by_variant[variant]
        oof_frames.append(
            pd.DataFrame(
                {
                    "config_key": config.key,
                    "config_label": config.label,
                    "model": config.model_name,
                    "scenario": config.scenario,
                    "imbalance_method": config.imbalance_method,
                    "variant": variant,
                    "subscription_id": metadata_df["subscription_id"].to_numpy(),
                    "account_id": metadata_df["account_id"].to_numpy(),
                    "target": target,
                    "y_true": y,
                    "y_probability": v_prob,
                    "fold": oof_fold,
                }
            )
        )

        pooled_prob = compute_probability_metrics(y_true=y, y_prob=v_prob)

        sub_folds = fold_df_cfg[fold_df_cfg["variant"] == variant]
        row: dict[str, Any] = {
            "config_key": config.key,
            "config_label": config.label,
            "model": config.model_name,
            "scenario": config.scenario,
            "imbalance_method": config.imbalance_method,
            "variant": variant,
            "target": target,
            "n_samples": int(len(y)),
            "n_positive": int(np.sum(y == 1)),
            "calibrated": False,
        }
        # Primary evaluation metrics: outer-fold Mean ± Std; pooled OOF is diagnostic only.
        for metric in PROBABILITY_METRIC_KEYS:
            stats = _summarize_metric_values(sub_folds[metric].to_numpy(dtype=float))
            row[f"{metric}_mean"] = stats["mean"]
            row[f"{metric}_std"] = stats["std"]
            row[f"{metric}_oof_diagnostic"] = float(pooled_prob[metric])

        for metric in topk_keys:
            stats = _summarize_metric_values(sub_folds[metric].to_numpy(dtype=float))
            row[f"{metric}_mean"] = stats["mean"]
            row[f"{metric}_std"] = stats["std"]
        summary_rows.append(row)

    return {
        "search_rows": search_rows,
        "fold_rows": fold_rows,
        "paired_rows": paired_rows,
        "oof_df": pd.concat(oof_frames, ignore_index=True),
        "summary_rows": summary_rows,
    }


def build_paired_summary(paired_df: pd.DataFrame) -> pd.DataFrame:
    """Aggregate per-fold `tuned - baseline` differences into win/loss/tie counts and Mean ± Std."""
    if paired_df.empty:
        return pd.DataFrame()

    rows: list[dict[str, Any]] = []
    grouped = paired_df.groupby(
        ["config_key", "config_label", "model", "scenario", "imbalance_method"],
        sort=False,
    )
    for (cfg_key, cfg_label, model, scenario, imb_method), grp in grouped:
        row: dict[str, Any] = {
            "config_key": cfg_key,
            "config_label": cfg_label,
            "model": model,
            "scenario": scenario,
            "imbalance_method": imb_method,
            "n_folds": int(len(grp)),
        }
        for metric in PROBABILITY_METRIC_KEYS:
            diffs = grp[f"{metric}_diff"].to_numpy(dtype=float)
            higher_is_better = METRIC_HIGHER_IS_BETTER[metric]
            improved = int(np.sum(diffs > 0.0)) if higher_is_better else int(np.sum(diffs < 0.0))
            worsened = int(np.sum(diffs < 0.0)) if higher_is_better else int(np.sum(diffs > 0.0))
            tied = int(np.sum(diffs == 0.0))
            stats = _summarize_metric_values(diffs)
            row[f"{metric}_diff_mean"] = stats["mean"]
            row[f"{metric}_diff_std"] = stats["std"]
            row[f"{metric}_diff_min"] = stats["min"]
            row[f"{metric}_diff_max"] = stats["max"]
            row[f"{metric}_improved_folds"] = improved
            row[f"{metric}_worsened_folds"] = worsened
            row[f"{metric}_tied_folds"] = tied
        rows.append(row)
    return pd.DataFrame(rows)


def plot_hyperparameter_comparison(
    summary_df: pd.DataFrame,
    positive_rate: float,
    output_path: Path,
    outer_n_splits: int,
) -> Path:
    """
    Render a grouped bar chart comparing Baseline vs. Tuned Average Precision
    (outer-fold Mean ± Std) across all four Gradient Boosting configurations.
    """
    out_path = Path(output_path)
    out_path.parent.mkdir(parents=True, exist_ok=True)

    fig, ax = plt.subplots(figsize=(11.5, 6.5))

    config_keys = [cfg.key for cfg in HYPERPARAM_MODEL_CONFIGS]
    config_labels = [
        f"{cfg.model_name}\n({cfg.scenario}, {cfg.imbalance_method})"
        for cfg in HYPERPARAM_MODEL_CONFIGS
    ]
    x = np.arange(len(config_keys))
    bar_width = 0.34

    base_sub = (
        summary_df[summary_df["variant"] == "baseline"]
        .set_index("config_key")
        .loc[config_keys]
    )
    tuned_sub = (
        summary_df[summary_df["variant"] == "tuned"]
        .set_index("config_key")
        .loc[config_keys]
    )

    base_mean = base_sub["average_precision_mean"].to_numpy(dtype=float)
    base_std = base_sub["average_precision_std"].to_numpy(dtype=float)
    tuned_mean = tuned_sub["average_precision_mean"].to_numpy(dtype=float)
    tuned_std = tuned_sub["average_precision_std"].to_numpy(dtype=float)

    bars_b = ax.bar(
        x - bar_width / 2,
        base_mean,
        width=bar_width,
        yerr=base_std,
        capsize=4,
        color="#4C566A",
        alpha=0.9,
        edgecolor="white",
        error_kw={"elinewidth": 1.2, "ecolor": "#2E3440"},
        label="Baseline GB (Sabit Parametreler)",
    )
    bars_t = ax.bar(
        x + bar_width / 2,
        tuned_mean,
        width=bar_width,
        yerr=tuned_std,
        capsize=4,
        color="#2E86AB",
        alpha=0.9,
        edgecolor="white",
        error_kw={"elinewidth": 1.2, "ecolor": "#1B4965"},
        label="Tuned GB (Nested GridSearchCV)",
    )

    ax.axhline(
        positive_rate,
        color="#BF616A",
        linestyle="--",
        linewidth=1.2,
        label=f"Rastgele Sınıflandırıcı AP Referansı (%{positive_rate * 100:.2f})",
    )

    for bar, val, err in zip(bars_b, base_mean, base_std):
        label_y = val + (err if np.isfinite(err) else 0.0) + 0.006
        ax.text(
            bar.get_x() + bar.get_width() / 2,
            label_y,
            f"{val:.4f}",
            ha="center",
            va="bottom",
            fontsize=8.5,
            color="#2E3440",
            fontweight="bold",
        )
    for bar, val, err in zip(bars_t, tuned_mean, tuned_std):
        label_y = val + (err if np.isfinite(err) else 0.0) + 0.006
        ax.text(
            bar.get_x() + bar.get_width() / 2,
            label_y,
            f"{val:.4f}",
            ha="center",
            va="bottom",
            fontsize=8.5,
            color="#1B4965",
            fontweight="bold",
        )

    max_y = float(np.nanmax(np.concatenate([base_mean + base_std, tuned_mean + tuned_std])))
    ax.set_ylim(0.0, max(0.30, min(1.0, max_y + 0.06)))
    ax.set_xticks(x)
    ax.set_xticklabels(config_labels, fontsize=9.5)
    ax.set_ylabel(
        f"Average Precision ({outer_n_splits}-Fold Ortalama ± Std)",
        fontsize=10.5,
        fontweight="bold",
    )
    ax.set_xlabel("Model Konfigürasyonu", fontsize=10.5, fontweight="bold")
    ax.set_title(
        f"Nested Hiperparametre Optimizasyonu: Baseline vs. Tuned Average Precision (Dış {outer_n_splits}-Fold CV)",
        fontsize=12,
        fontweight="bold",
        pad=12,
    )
    ax.grid(True, axis="y", linestyle=":", alpha=0.55)
    ax.set_axisbelow(True)
    ax.legend(loc="upper right", fontsize=9.5, frameon=True)

    fig.tight_layout()
    fig.savefig(out_path, dpi=150)
    plt.close(fig)
    return out_path


def _render_experiment_markdown(
    payload: dict[str, Any],
    summary_df: pd.DataFrame,
    fold_df: pd.DataFrame,
    paired_summary_df: pd.DataFrame,
) -> str:
    """Render the complete Turkish Markdown report for hyperparameter optimization."""
    dist = payload["class_distribution"]
    cv_cfg = payload["cv_config"]
    n_outer = int(cv_cfg["n_splits"])
    n_inner = int(cv_cfg["inner_n_splits"])
    n_configs = int(payload["configuration_count"])
    n_candidates = int(payload["candidate_count_per_config"])

    lines: list[str] = [
        "# İç İçe (Nested) Hiperparametre Optimizasyonu Deney Raporu",
        "",
        "## 1. Deney Amacı ve Kapsamı",
        "",
        "Bu deney, mevcut Gradient Boosting modelinin hiperparametrelerini sızıntısız iç içe (nested) çapraz doğrulama düzeninde optimize ederek, hiperparametre aramasının genelleme performansını (`Average Precision`) baseline sabit parametrelere kıyasla gerçekten iyileştirip iyileştirmediğini ölçmek amacıyla tasarlanmıştır.",
        "",
        f"- **Hedef Değişken**: `{payload['target']}`",
        "- **Başlangıç Referansı (Önceki Kalibrasyon Deneyi)**: `balanced_gb_region_excluded` + Sigmoid kalibrasyon sonrası ortalama AP ≈ `0.1907`, ROC-AUC ≈ `0.5927`.",
        "- **Dört Konfigürasyon**: `baseline_gb_region_included`, `baseline_gb_region_excluded`, `balanced_gb_region_included`, `balanced_gb_region_excluded`.",
        f"- **Arama Sonucu Satır Sayısı**: `{n_configs}` konfigürasyon × `{n_candidates}` aday × `{n_outer}` dış fold (`{n_inner}` iç fold) = **`{payload['search_result_row_count']}` iç CV arama satırı**.",
        f"- **Dış Fold Değerlendirme Satır Sayısı**: `{n_configs}` konfigürasyon × `2` varyant (`baseline`, `tuned`) × `{n_outer}` dış fold = **`{payload['fold_metric_row_count']}` dış fold değerlendirme satırı**.",
        "- **Kapsam Dışı**: Logistic Regression, ek model aileleri (XGBoost/LightGBM/CatBoost), olasılık kalibrasyonu (Sigmoid/Isotonic) ve F1-optimal eşik optimizasyonu bu aşamanın kapsamı dışındadır. Full-cohort `.joblib` dosyası üretilmemiştir.",
        "",
        "---",
        "",
        "## 2. Veri Seti ve CV Yapılandırması",
        "",
        f"- **Veri Seti**: `{payload['dataset_path']}`",
        f"- **Feature Manifest**: `{payload['manifest_path']}` (Sürüm: `{payload['manifest_version']}` — Slim-No-Lag)",
        f"- **Veri Seti Parmak İzi (SHA-256)**: `{payload['dataset_fingerprint']}`",
        f"- **Toplam Gözlem**: **{dist['n_samples']:,}** | **Pozitif (Churn = 1)**: **{dist['n_positive']:,}** (%{dist['positive_rate_pct']:.2f}) | **Negatif**: **{dist['n_negative']:,}**",
        f"- **Dış CV**: `StratifiedKFold(n_splits={n_outer}, shuffle={cv_cfg['shuffle']}, random_state={cv_cfg['random_state']})`",
        f"- **Dış CV Split Parmak İzi**: `{cv_cfg['splits_fingerprint']}`",
        f"- **İç CV (GridSearchCV)**: Her dış eğitim fold'u içinde `StratifiedKFold(n_splits={n_inner}, shuffle={cv_cfg['shuffle']}, random_state={cv_cfg['random_state']})` (`scoring='average_precision'`, `refit=True`, `n_jobs=1`, `pre_dispatch=1`, `return_train_score=False`, `error_score='raise'`)",
        "",
        "---",
        "",
        "## 3. Nested CV Yapısı ve Veri Sızıntısı Koruması",
        "",
        f"Her dış fold (`0..{n_outer - 1}`) için aşağıdaki izole akış uygulanmıştır:",
        "1. Paylaşılan dış split'ler ile outer training (`X_train`, `y_train`) ve outer validation (`X_val`, `y_val`) ayrılır.",
        "2. Sabit baseline parametreli model (`baseline`) yalnızca `X_train`, `y_train` üzerinde eğitilip `X_val` üzerinde değerlendirilir.",
        f"3. Yalnızca `X_train`, `y_train` üzerinde {n_inner}-fold iç `GridSearchCV` çalıştırılarak `average_precision` skoruna göre en iyi hiperparametreler seçilir ve `refit=True` ile outer training verisinin tamamına yeniden eğitilir.",
        "4. `balanced_sample_weight` konfigürasyonlarında `BalancedSampleWeightClassifier` kullanılır; böylece hem her iç fold'da hem de dış fit çağrılarında `compute_sample_weight('balanced', y=y)` yalnızca o fit çağrısına verilen eğitim etiketlerinden hesaplanır.",
        "5. Outer validation verisi (`X_val`, `y_val`) hiçbir şekilde ön işleme fit işlemine, hiperparametre seçimine veya model eğitimine dahil edilmez.",
        "",
        "---",
        "",
        "## 4. Hiperparametre Arama Uzayı ve Kalibrasyon Kararı",
        "",
        "- **Baseline Referansı (1 aday)**: `n_estimators=100`, `learning_rate=0.1`, `max_depth=3`, `min_samples_leaf=1`",
        "- **Alternatif Arama Uzayı (16 aday)**: `n_estimators=[100, 150]`, `learning_rate=[0.05, 0.1]`, `max_depth=[1, 2]`, `min_samples_leaf=[5, 10]`",
        "- **Toplam Aday Sayısı**: Her konfigürasyon için **17 aday** (normal pipeline için `classifier__*`, balanced wrapper için `estimator__classifier__*`).",
        "- **Kalibrasyon Kararı**: Bu deneyde birincil hedef olan `Average Precision` (sıralama kalitesi) optimize edildiği için Sigmoid veya Isotonic kalibrasyon **uygulanmamıştır**. Raporlanan `Brier Score` ve `Log Loss` değerleri **kalibre edilmemiş olasılıklar** üzerinden hesaplanmıştır ve tek başına nihai model seçme kriteri olarak kullanılmamalıdır.",
        "",
        "---",
        "",
        "## 5. Konfigürasyon Sonuçları: Baseline vs. Tuned (Ana Ölçüt: Dış Fold Mean ± Std)",
        "",
        "> [!NOTE]",
        f"> **Metodolojik Not (`Mean ± Std` ve Tanısal OOF)**: Bu deneyde **ana değerlendirme ölçütleri** {n_outer} dış CV fold'u üzerindeki `Mean ± Std` (`ddof=1`) sonuçlarıdır; `Mean ± Std` değerleri güven aralığı veya istatistiksel anlamlılık kanıtı değildir. Tablodaki `Tanısal OOF` (`*_oof_diagnostic`) AP ve ROC-AUC sütunları ise yalnızca yardımcı/tanısal amaçlıdır.",
        "",
        "| Konfigürasyon | Varyant | AP (Mean ± Std) | ROC-AUC (Mean ± Std) | Brier* (Mean ± Std) | Log Loss* (Mean ± Std) | AP (Tanısal OOF) | ROC-AUC (Tanısal OOF) |",
        "|---|---|---:|---:|---:|---:|---:|---:|",
    ]

    for _, r in summary_df.iterrows():
        lines.append(
            f"| `{r['config_key']}` | `{r['variant']}` | "
            f"{r['average_precision_mean']:.4f} ± {r['average_precision_std']:.4f} | "
            f"{r['roc_auc_mean']:.4f} ± {r['roc_auc_std']:.4f} | "
            f"{r['brier_score_mean']:.4f} ± {r['brier_score_std']:.4f} | "
            f"{r['log_loss_mean']:.4f} ± {r['log_loss_std']:.4f} | "
            f"{r['average_precision_oof_diagnostic']:.4f} | {r['roc_auc_oof_diagnostic']:.4f} |"
        )

    lines.extend(
        [
            "",
            "*(*) Brier Score ve Log Loss kalibre edilmemiş olasılıklar üzerinden hesaplanmıştır.*",
            "",
            "---",
            "",
            "## 6. Paired Fold Değerlendirmeleri (`Tuned - Baseline`)",
            "",
            "| Konfigürasyon | AP Farkı (Mean ± Std) | AP (İ/K/E) | ROC-AUC Farkı (Mean ± Std) | ROC-AUC (İ/K/E) | Brier* Farkı (Mean ± Std) | Log Loss* Farkı (Mean ± Std) |",
            "|---|---:|:---:|---:|:---:|---:|---:|",
        ]
    )

    for _, r in paired_summary_df.iterrows():
        ap_ike = f"{int(r['average_precision_improved_folds'])}/{int(r['average_precision_worsened_folds'])}/{int(r['average_precision_tied_folds'])}"
        auc_ike = f"{int(r['roc_auc_improved_folds'])}/{int(r['roc_auc_worsened_folds'])}/{int(r['roc_auc_tied_folds'])}"
        lines.append(
            f"| `{r['config_key']}` | "
            f"{r['average_precision_diff_mean']:+.4f} ± {r['average_precision_diff_std']:.4f} | {ap_ike} | "
            f"{r['roc_auc_diff_mean']:+.4f} ± {r['roc_auc_diff_std']:.4f} | {auc_ike} | "
            f"{r['brier_score_diff_mean']:+.4f} ± {r['brier_score_diff_std']:.4f} | "
            f"{r['log_loss_diff_mean']:+.4f} ± {r['log_loss_diff_std']:.4f} |"
        )

    lines.extend(
        [
            "",
            "### Fold Bazında Seçilen Hiperparametreler (`Tuned`)",
            "",
            "| Konfigürasyon | Fold | İç CV En İyi AP | Dış Validation AP | n_estimators | learning_rate | max_depth | min_samples_leaf |",
            "|---|---:|---:|---:|---:|---:|---:|---:|",
        ]
    )

    tuned_folds = fold_df[fold_df["variant"] == "tuned"]
    for _, r in tuned_folds.iterrows():
        lines.append(
            f"| `{r['config_key']}` | {int(r['fold'])} | {r['inner_cv_best_ap']:.4f} | "
            f"{r['average_precision']:.4f} | {int(r['selected_n_estimators'])} | "
            f"{r['selected_learning_rate']:.2f} | {int(r['selected_max_depth'])} | {int(r['selected_min_samples_leaf'])} |"
        )

    lines.extend(
        [
            "",
            "---",
            "",
            "## 7. Top-K Kapasite Sonuçları (Outer Validation, Fold Mean ± Std)",
            "",
            "> [!IMPORTANT]",
            "> **Top-K Değerlendirme Kuralı**: Aşağıdaki değerler her outer validation fold'unda ayrı ayrı hesaplanan Top-K metriklerinin `Mean ± Std` özetidir. Farklı fold modellerinin ürettiği olasılıkları tek bir global Top-K listesinde birleştirip sıralamak üretim operasyonunu temsil etmez; bu nedenle pooled Top-K sonuçları ana model seçimi veya üretim kapasitesi kararı için kullanılmamıştır.",
            "",
            "| Konfigürasyon | Varyant | Top %5 Prec / Lift | Top %10 Prec / Lift | Top %15 Prec / Lift | Top %20 Prec / Lift | Top %20 Recall |",
            "|---|---|---|---|---|---|---|",
        ]
    )

    for _, r in summary_df.iterrows():
        lines.append(
            f"| `{r['config_key']}` | `{r['variant']}` | "
            f"{r['top_5_precision_mean']:.4f} ({r['top_5_lift_mean']:.2f}x) | "
            f"{r['top_10_precision_mean']:.4f} ({r['top_10_lift_mean']:.2f}x) | "
            f"{r['top_15_precision_mean']:.4f} ({r['top_15_lift_mean']:.2f}x) | "
            f"{r['top_20_precision_mean']:.4f} ({r['top_20_lift_mean']:.2f}x) | "
            f"{r['top_20_recall_mean']:.4f} ± {r['top_20_recall_std']:.4f} |"
        )

    approx_pos_per_fold = dist["n_positive"] / n_outer if n_outer > 0 else float("nan")

    lines.extend(
        [
            "",
            "---",
            "",
            "## 8. Grafik ve Yorumlar",
            "",
            "Dört konfigürasyonun baseline ve tuned Average Precision karşılaştırması `hyperparameter_comparison.png` dosyasına kaydedilmiştir.",
            "",
            "---",
            "",
            "## 9. Metodolojik Sınırlılıklar",
            "",
            f"1. **Veri Seti Büyüklüğü**: Veri seti toplam {dist['n_samples']:,} gözlem, {dist['n_positive']:,} pozitif (%{dist['positive_rate_pct']:.2f}) ve {dist['n_negative']:,} negatif örnek içermektedir.",
            f"2. **Fold Başına Pozitif Örnek Sayısı**: {n_outer}-fold outer CV düzeninde her fold başına yaklaşık {approx_pos_per_fold:.1f} pozitif örnek düşmektedir.",
            "3. **Mean ± Std Yorumu**: Raporlanan `Mean ± Std` değerleri güven aralığı veya istatistiksel anlamlılık kanıtı değildir.",
            "4. **Nested CV ve Seçim Yanlılığı**: Nested CV, hiperparametre seçiminden kaynaklı outer validation sızıntısını önler; ancak önceki deneylerde aynı veri seti ve split yapısının tekrar kullanılmış olması nedeniyle tüm deney geçmişi açısından seçim yanlılığı riski tamamen ortadan kalkmış sayılmaz.",
            "5. **Çoklu Konfigürasyon Seçimi Yanlılığı ve Bağımsız Test Seti Yokluğu**: Tamamen bağımsız (hold-out) bir dış test seti mevcut değildir. Dört konfigürasyonun aynı outer CV bölmeleri üzerinde karşılaştırılması ve bu sonuçlardan bir kazanan seçilmesi, seçilen modelin bağımsız veri üzerindeki performansını tarafsız biçimde ölçmez; nihai performans iddiası için bağımsız bir test veri seti veya ayrıca tasarlanmış dış değerlendirme gerekir.",
            "6. **İyileşme Garantisi Olmaması**: Hiperparametre optimizasyonunun baseline modele kıyasla genelleme performansı artışı sağlaması garanti değildir.",
            "7. **Kalibrasyonsuz Olasılıklar**: Bu deneyde olasılık kalibrasyonu uygulanmamıştır; Brier Score ve Log Loss kalibre edilmemiş olasılıklar üzerinden hesaplanmıştır.",
            "8. **Birleştirilmiş OOF ve Top-K Sınırlılığı**: Birleştirilmiş OOF AP ve ROC-AUC değerleri yalnızca tanısal/yardımcı amaçlıdır; farklı fold modellerinin olasılıklarını tek bir global Top-K listesinde sıralamak üretim operasyonunu temsil etmez ve üretim kapasitesi kararı için kullanılmamalıdır.",
        ]
    )

    base_rows = summary_df[summary_df["variant"] == "baseline"].copy()
    tuned_indexed = summary_df[summary_df["variant"] == "tuned"].set_index("config_key")
    paired_indexed = paired_summary_df.set_index("config_key")

    n_configs_improved_ap = sum(
        1
        for _, br in base_rows.iterrows()
        if float(tuned_indexed.loc[br["config_key"], "average_precision_mean"])
        > float(br["average_precision_mean"])
    )

    best_base_row = base_rows.loc[base_rows["average_precision_mean"].idxmax()]
    best_cfg_key = str(best_base_row["config_key"])
    best_base_ap_mean = float(best_base_row["average_precision_mean"])
    best_base_ap_std = float(best_base_row["average_precision_std"])
    best_tuned_row = tuned_indexed.loc[best_cfg_key]
    best_tuned_ap_mean = float(best_tuned_row["average_precision_mean"])
    best_tuned_ap_std = float(best_tuned_row["average_precision_std"])

    best_paired_row = paired_indexed.loc[best_cfg_key]
    best_ap_diff_mean = float(best_paired_row["average_precision_diff_mean"])
    best_ap_diff_std = float(best_paired_row["average_precision_diff_std"])
    best_ap_imp = int(best_paired_row["average_precision_improved_folds"])
    best_ap_wors = int(best_paired_row["average_precision_worsened_folds"])
    best_ap_tied = int(best_paired_row["average_precision_tied_folds"])

    best_top10_row = summary_df.loc[summary_df["top_10_precision_mean"].idxmax()]

    if n_configs_improved_ap == 0:
        tuning_outcome_line = (
            f"- **Hiperparametre Optimizasyonu Bulgusu**: Dört konfigürasyonun **hiçbirinde** (`0/{n_configs}`) "
            "`tuned` modelin outer-fold ortalama Average Precision (AP) değeri `baseline` değerini aşmamıştır. "
            "Hiperparametre optimizasyonu bu arama uzayında baseline modele karşı AP iyileşmesi sağlamadığı için "
            "mevcut sabit `baseline` estimator yapısının korunması daha makuldür."
        )
    else:
        tuning_outcome_line = (
            f"- **Hiperparametre Optimizasyonu Bulgusu**: {n_configs} konfigürasyondan **`{n_configs_improved_ap}/{n_configs}`** "
            "tanesinde `tuned` modelin outer-fold ortalama AP değeri `baseline` değerini aşmıştır; diğer konfigürasyonlarda "
            "iyileşme gözlenmemiştir."
        )

    lines.extend(
        [
            "",
            "---",
            "",
            "## 10. Sonuç ve Öneriler",
            "",
            tuning_outcome_line,
            (
                f"- **En Yüksek Gözlenen Baseline AP**: `{best_cfg_key}` konfigürasyonunda "
                f"**{best_base_ap_mean:.4f} ± {best_base_ap_std:.4f}** olarak gözlenmiştir "
                f"(aynı konfigürasyonun `tuned` AP değeri: **{best_tuned_ap_mean:.4f} ± {best_tuned_ap_std:.4f}**; "
                f"paired AP farkı: **{best_ap_diff_mean:+.4f} ± {best_ap_diff_std:.4f}**; "
                f"paired fold sonuçları: **{best_ap_imp} iyileşen / {best_ap_wors} kötüleşen / {best_ap_tied} eşit**)."
            ),
            (
                "- **İkincil Metrikler (Brier, Log Loss ve Top-K)**: Bu deneyde olasılık kalibrasyonu uygulanmadığı için "
                "`Brier Score` ve `Log Loss` değerleri kalibre edilmemiş olasılıkları yansıtır ve ana model seçme ölçütü değildir "
                "(ana ölçüt **AP** olarak korunmuştur). Outer-fold Top-K sıralamasında `top_10_precision` açısından en yüksek ortalama "
                f"`{best_top10_row['config_key']}` (`{best_top10_row['variant']}`) ile **{float(best_top10_row['top_10_precision_mean']):.4f}** "
                f"(Lift: **{float(best_top10_row['top_10_lift_mean']):.2f}x**) olarak gözlenmiştir."
            ),
            (
                "- **Önceki Kalibrasyon Deneyiyle İlişki**: Önceki olasılık kalibrasyonu deneyinde `balanced_gb_region_excluded` "
                "baseline konfigürasyonu için Sigmoid kalibrasyonu olumlu sonuç vermişti (referans benchmark AP ≈ `0.1907`, "
                "ROC-AUC ≈ `0.5927`). Mevcut baseline aday değişmediği için aynı kalibrasyon çalışmasının gereksiz yere yeniden "
                "tekrarlanmasına gerek yoktur; önceki Sigmoid kalibrasyon sonucu bu baseline aday için referans olarak korunabilir. "
                "Bununla birlikte farklı veri veya pipeline koşullarında kalibrasyonun yeniden doğrulanması gerekebilir."
            ),
            (
                "- **Metodolojik Uyarı**: En yüksek CV ortalamasına sahip baseline konfigürasyonu kesin ve bağımsız olarak "
                "kanıtlanmış bir production modeli değildir. Dört konfigürasyon aynı outer CV split'leri üzerinde karşılaştırılmıştır, "
                "bağımsız bir hold-out test seti bulunmamaktadır ve ulaşılan sonuç yalnızca gözlenen CV performansına dayanmaktadır."
            ),
        ]
    )
    return "\n".join(lines) + "\n"


def run_hyperparameter_optimization_experiment(
    dataset_path: Path = DEFAULT_DATASET_PATH,
    manifest_path: Path = DEFAULT_MANIFEST_PATH,
    output_dir: Path = DEFAULT_HYPERPARAMETER_OPTIMIZATION_DIR,
    target: str = PRIMARY_TARGET,
    n_splits: int = DEFAULT_CV_SPLITS,
    shuffle: bool = True,
    random_state: int = RANDOM_STATE,
    registry: ModelRegistry | None = None,
    verify_expected_fingerprints: bool = True,
) -> dict[str, Any]:
    """
    Execute the nested Gradient Boosting hyperparameter optimization experiment
    across all four configurations and write all CSV, JSON, Markdown, and PNG
    outputs to `output_dir`.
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
    y_arr = validate_binary_target(df[target], name=target)
    class_dist = compute_class_distribution(y_arr)

    shared_splits = generate_cv_splits(
        y=y_arr,
        n_splits=n_splits,
        shuffle=shuffle,
        random_state=random_state,
    )
    splits_fingerprint = compute_splits_fingerprint(shared_splits)

    if verify_expected_fingerprints:
        if dataset_fingerprint != EXPECTED_DATASET_FINGERPRINT:
            raise ValueError(
                f"Dataset fingerprint mismatch: expected {EXPECTED_DATASET_FINGERPRINT}, "
                f"got {dataset_fingerprint}"
            )
        if (
            class_dist["n_samples"] != EXPECTED_N_SAMPLES
            or class_dist["n_positive"] != EXPECTED_N_POSITIVE
        ):
            raise ValueError(
                f"Dataset row/positive count mismatch: expected ({EXPECTED_N_SAMPLES}, {EXPECTED_N_POSITIVE}), "
                f"got ({class_dist['n_samples']}, {class_dist['n_positive']})"
            )
        if splits_fingerprint != EXPECTED_SPLITS_FINGERPRINT:
            raise ValueError(
                f"Outer CV splits fingerprint mismatch: expected {EXPECTED_SPLITS_FINGERPRINT}, "
                f"got {splits_fingerprint}"
            )

    active_registry = registry or get_default_registry()
    metadata_df = df[list(schema.metadata_columns)].copy()
    fold_distributions = summarize_fold_class_distributions(y_arr, shared_splits)

    scenario_features_cache: dict[str, tuple[pd.DataFrame, list[str], list[str]]] = {}
    for cfg in HYPERPARAM_MODEL_CONFIGS:
        if cfg.scenario not in scenario_features_cache:
            selected_features, categorical_features, numeric_features = resolve_scenario_features(
                scenario=cfg.scenario,
                schema=schema,
            )
            X_scenario = prepare_feature_matrix(
                df=df,
                feature_columns=selected_features,
                categorical_columns=categorical_features,
                metadata_columns=schema.metadata_columns,
                target_columns=schema.target_columns,
                excluded_columns=schema.excluded_columns,
            )
            scenario_features_cache[cfg.scenario] = (
                X_scenario,
                categorical_features,
                numeric_features,
            )

    all_search_rows: list[dict[str, Any]] = []
    all_fold_rows: list[dict[str, Any]] = []
    all_paired_rows: list[dict[str, Any]] = []
    all_oof_frames: list[pd.DataFrame] = []
    all_summary_rows: list[dict[str, Any]] = []

    for cfg in HYPERPARAM_MODEL_CONFIGS:
        X_scenario, categorical_features, numeric_features = scenario_features_cache[cfg.scenario]
        logger.info(
            "Hyperparameter optimization nested CV | config=%s | scenario=%s | imbalance=%s",
            cfg.key,
            cfg.scenario,
            cfg.imbalance_method,
        )

        estimator = build_gb_estimator(
            config=cfg,
            categorical_features=categorical_features,
            numeric_features=numeric_features,
            random_state=random_state,
            registry=active_registry,
        )

        res = evaluate_config_nested_hyperparams(
            config=cfg,
            estimator=estimator,
            X=X_scenario,
            y=y_arr,
            metadata_df=metadata_df,
            outer_splits=shared_splits,
            target=target,
            n_splits=n_splits,
            shuffle=shuffle,
            random_state=random_state,
        )

        all_search_rows.extend(res["search_rows"])
        all_fold_rows.extend(res["fold_rows"])
        all_paired_rows.extend(res["paired_rows"])
        all_oof_frames.append(res["oof_df"])
        all_summary_rows.extend(res["summary_rows"])

    search_df = pd.DataFrame(all_search_rows)
    fold_df = pd.DataFrame(all_fold_rows)
    paired_df = pd.DataFrame(all_paired_rows)
    paired_summary_df = build_paired_summary(paired_df)
    oof_all_df = pd.concat(all_oof_frames, ignore_index=True)
    summary_df = pd.DataFrame(all_summary_rows)

    out_dir = Path(output_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    search_csv_path = out_dir / "search_results.csv"
    fold_csv_path = out_dir / "fold_metrics.csv"
    oof_csv_path = out_dir / "oof_predictions.csv"
    summary_csv_path = out_dir / "summary_metrics.csv"
    paired_csv_path = out_dir / "paired_comparisons.csv"
    comparison_png_path = out_dir / "hyperparameter_comparison.png"
    report_md_path = out_dir / "experiment_report.md"
    summary_json_path = out_dir / "experiment_summary.json"

    search_df.to_csv(search_csv_path, index=False)
    fold_df.to_csv(fold_csv_path, index=False)
    oof_all_df.to_csv(oof_csv_path, index=False)
    summary_df.to_csv(summary_csv_path, index=False)
    paired_df.to_csv(paired_csv_path, index=False)

    plot_hyperparameter_comparison(
        summary_df=summary_df,
        positive_rate=float(class_dist["positive_rate"]),
        output_path=comparison_png_path,
        outer_n_splits=n_splits,
    )

    payload: dict[str, Any] = {
        "experiment_name": "hyperparameter_optimization",
        "manifest_version": schema.version,
        "observation_date": schema.observation_date,
        "dataset_cutoff_date": schema.dataset_cutoff_date,
        "dataset_path": to_relative_path(dataset_file),
        "manifest_path": to_relative_path(manifest_path),
        "dataset_row_count": int(len(df)),
        "dataset_fingerprint": dataset_fingerprint,
        "target": target,
        "class_distribution": class_dist,
        "calibration_applied": False,
        "reference_benchmark": REFERENCE_BENCHMARK,
        "cv_config": {
            "outer_strategy": "StratifiedKFold",
            "inner_strategy": "StratifiedKFold",
            "n_splits": n_splits,
            "inner_n_splits": n_splits,
            "shuffle": shuffle,
            "random_state": random_state,
            "scoring": "average_precision",
            "refit": True,
            "n_jobs": 1,
            "pre_dispatch": 1,
            "return_train_score": False,
            "error_score": "raise",
            "splits_fingerprint": splits_fingerprint,
            "fold_distributions": fold_distributions,
        },
        "search_space": {
            "baseline_reference": BASELINE_GB_PARAMS,
            "alternative_grid": ALTERNATIVE_GB_PARAM_GRID,
            "candidate_count_per_config": 17,
        },
        "configurations": [
            {
                "key": cfg.key,
                "label": cfg.label,
                "model": cfg.model_name,
                "scenario": cfg.scenario,
                "imbalance_method": cfg.imbalance_method,
                "param_prefix": get_param_prefix(cfg.imbalance_method),
            }
            for cfg in HYPERPARAM_MODEL_CONFIGS
        ],
        "configuration_count": len(HYPERPARAM_MODEL_CONFIGS),
        "candidate_count_per_config": 17,
        "search_result_row_count": int(len(search_df)),
        "fold_metric_row_count": int(len(fold_df)),
        "oof_prediction_row_count": int(len(oof_all_df)),
        "summary_row_count": int(len(summary_df)),
        "paired_comparison_row_count": int(len(paired_df)),
        "summary_metrics": all_summary_rows,
        "paired_summary": paired_summary_df.to_dict(orient="records"),
        "output_files": {
            "search_results_csv": to_relative_path(search_csv_path),
            "fold_metrics_csv": to_relative_path(fold_csv_path),
            "oof_predictions_csv": to_relative_path(oof_csv_path),
            "summary_metrics_csv": to_relative_path(summary_csv_path),
            "paired_comparisons_csv": to_relative_path(paired_csv_path),
            "hyperparameter_comparison_png": to_relative_path(comparison_png_path),
            "experiment_report_md": to_relative_path(report_md_path),
        },
    }

    report_md = _render_experiment_markdown(
        payload=payload,
        summary_df=summary_df,
        fold_df=fold_df,
        paired_summary_df=paired_summary_df,
    )
    report_md_path.write_text(report_md, encoding="utf-8")

    with open(summary_json_path, "w", encoding="utf-8") as f:
        json.dump(payload, f, indent=2, ensure_ascii=False, default=str)

    logger.info(
        "Hyperparameter optimization experiment complete (%d configs, %d search rows, %d fold rows). Outputs in %s",
        len(HYPERPARAM_MODEL_CONFIGS),
        len(search_df),
        len(fold_df),
        to_relative_path(out_dir),
    )
    return payload


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Run nested Gradient Boosting hyperparameter optimization CV experiment on target_churn_365d."
    )
    parser.add_argument("--dataset-path", type=Path, default=DEFAULT_DATASET_PATH)
    parser.add_argument("--manifest-path", type=Path, default=DEFAULT_MANIFEST_PATH)
    parser.add_argument(
        "--output-dir", type=Path, default=DEFAULT_HYPERPARAMETER_OPTIMIZATION_DIR
    )
    parser.add_argument("--target", type=str, default=PRIMARY_TARGET)
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> None:
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s [%(levelname)s] %(message)s",
        datefmt="%Y-%m-%d %H:%M:%S",
    )
    args = parse_args(argv)
    run_hyperparameter_optimization_experiment(
        dataset_path=args.dataset_path,
        manifest_path=args.manifest_path,
        output_dir=args.output_dir,
        target=args.target,
    )


if __name__ == "__main__":
    main()
