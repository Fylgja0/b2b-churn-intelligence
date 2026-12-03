"""
Decision Threshold Optimization Experiment Runner (`target_churn_365d`).

Evaluates six decision strategies across four Sigmoid-calibrated model
configurations in a strict nested cross-validation setup without data leakage:
  - `baseline_gb_region_included`: Gradient Boosting (`region_included`, baseline) + Sigmoid
  - `baseline_gb_region_excluded`: Gradient Boosting (`region_excluded`, baseline) + Sigmoid
  - `balanced_gb_region_excluded`: Gradient Boosting (`region_excluded`, balanced_sample_weight) + Sigmoid
  - `baseline_lr_region_excluded`: Logistic Regression (`region_excluded`, baseline) + Sigmoid

Decision strategies compared per configuration and outer fold:
  1. `fixed_0_5`: Fixed probability threshold at 0.5
  2. `f1_optimal`: Nested F1-optimal threshold selected strictly from outer-training OOF predictions
  3. `top_5_pct`: Top 5% highest predicted churn probability customers
  4. `top_10_pct`: Top 10% highest predicted churn probability customers
  5. `top_15_pct`: Top 15% highest predicted churn probability customers
  6. `top_20_pct`: Top 20% highest predicted churn probability customers

Nested CV structure (compatible with `scikit-learn>=1.4.2`, without `TunedThresholdClassifierCV`):
  - Outer CV: 5-fold `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` via `generate_cv_splits()`.
  - Threshold-selection inner CV (per outer fold): 5-fold `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)`
    using `cross_val_predict(..., method="predict_proba", n_jobs=1)` on the Sigmoid
    `CalibratedClassifierCV` estimator built via `build_calibration_estimator()`.
  - Final outer model: Sigmoid `CalibratedClassifierCV` refit strictly on the full outer training fold
    and evaluated on the untouched outer validation fold.

No full-cohort `.joblib` model artifacts are saved in this experiment.
"""

from __future__ import annotations

import argparse
import json
import logging
import math
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Sequence

import matplotlib

matplotlib.use("Agg")

import matplotlib.pyplot as plt
import numpy as np
import pandas as pd
from sklearn.base import clone
from sklearn.metrics import (
    average_precision_score,
    brier_score_loss,
    confusion_matrix,
    log_loss,
    roc_auc_score,
)
from sklearn.model_selection import StratifiedKFold, cross_val_predict

from ml.src.evaluation.metrics import compute_class_distribution, validate_binary_target
from ml.src.models.cross_validation import (
    generate_cv_splits,
    summarize_fold_class_distributions,
    validate_cv_splits,
)
from ml.src.models.experiment_config import (
    DECISION_THRESHOLD,
    DEFAULT_CV_SPLITS,
    DEFAULT_DATASET_PATH,
    DEFAULT_EXPERIMENTS_REPORTS_DIR,
    DEFAULT_MANIFEST_PATH,
    PRIMARY_TARGET,
    RANDOM_STATE,
    load_feature_schema,
    resolve_scenario_features,
    to_relative_path,
)
from ml.src.models.model_registry import ModelRegistry, get_default_registry
from ml.src.models.preprocessing import prepare_feature_matrix
from ml.src.models.probability_calibration_experiment import (
    CALIBRATION_MODEL_CONFIGS,
    EXPECTED_DATASET_FINGERPRINT,
    EXPECTED_N_POSITIVE,
    EXPECTED_N_SAMPLES,
    EXPECTED_SPLITS_FINGERPRINT,
    CalibrationModelConfig,
    build_calibration_estimator,
)
from ml.src.models.temporal_feature_ablation import compute_splits_fingerprint
from ml.src.models.train import compute_dataset_fingerprint

logger = logging.getLogger(__name__)

DEFAULT_THRESHOLD_OPTIMIZATION_DIR = DEFAULT_EXPERIMENTS_REPORTS_DIR / "threshold_optimization"
CALIBRATION_METHOD = "sigmoid"

DECISION_METRIC_KEYS: tuple[str, ...] = (
    "precision",
    "recall",
    "f1",
    "specificity",
    "balanced_accuracy",
    "selected_count",
    "selected_rate",
    "precision_lift",
)

CONFUSION_METRIC_KEYS: tuple[str, ...] = ("tp", "fp", "tn", "fn")

PROBABILITY_METRIC_KEYS: tuple[str, ...] = (
    "average_precision",
    "roc_auc",
    "brier_score",
    "log_loss",
)

ALL_SUMMARY_METRIC_KEYS: tuple[str, ...] = (
    *DECISION_METRIC_KEYS,
    *PROBABILITY_METRIC_KEYS,
)


@dataclass(frozen=True)
class DecisionStrategySpec:
    """Declarative specification for a decision strategy."""

    key: str
    label: str
    short_label: str
    kind: str  # "fixed_threshold" | "f1_optimal" | "top_k"
    threshold: float | None = None
    capacity_fraction: float | None = None
    description: str = ""


DECISION_STRATEGIES: tuple[DecisionStrategySpec, ...] = (
    DecisionStrategySpec(
        key="fixed_0_5",
        label="Sabit Eşik (0.5)",
        short_label="Sabit 0.5",
        kind="fixed_threshold",
        threshold=DECISION_THRESHOLD,
        description="Kalibre edilmiş olasılık >= 0.5 kuralını uygulayan sabit referans karar eşiği.",
    ),
    DecisionStrategySpec(
        key="f1_optimal",
        label="F1-Optimal (Nested)",
        short_label="F1-Optimal",
        kind="f1_optimal",
        description=(
            "Her dış eğitim fold'unda 5-fold iç OOF olasılıkları üzerinden F1 skorunu "
            "maksimize eden (eşitlikte daha yüksek eşiği seçen) istatistiksel referans eşiği."
        ),
    ),
    DecisionStrategySpec(
        key="top_5_pct",
        label="Top %5 Kapasite",
        short_label="İlk %5",
        kind="top_k",
        capacity_fraction=0.05,
        description="Her dış doğrulama fold'unda en yüksek olasılıklı ilk %5 müşteriyi seçen sıralama politikası.",
    ),
    DecisionStrategySpec(
        key="top_10_pct",
        label="Top %10 Kapasite",
        short_label="İlk %10",
        kind="top_k",
        capacity_fraction=0.10,
        description="Her dış doğrulama fold'unda en yüksek olasılıklı ilk %10 müşteriyi seçen sıralama politikası.",
    ),
    DecisionStrategySpec(
        key="top_15_pct",
        label="Top %15 Kapasite",
        short_label="İlk %15",
        kind="top_k",
        capacity_fraction=0.15,
        description="Her dış doğrulama fold'unda en yüksek olasılıklı ilk %15 müşteriyi seçen sıralama politikası.",
    ),
    DecisionStrategySpec(
        key="top_20_pct",
        label="Top %20 Kapasite",
        short_label="İlk %20",
        kind="top_k",
        capacity_fraction=0.20,
        description="Her dış doğrulama fold'unda en yüksek olasılıklı ilk %20 müşteriyi seçen sıralama politikası.",
    ),
)


def _validate_probabilities(y_prob: Sequence[float] | np.ndarray | pd.Series) -> np.ndarray:
    """Validate 1-D finite probabilities strictly within [0, 1]."""
    arr = np.asarray(y_prob, dtype=float)
    if arr.ndim != 1:
        raise ValueError(f"y_prob must be a 1-dimensional array, got shape {arr.shape}.")
    if len(arr) == 0:
        raise ValueError("y_prob must not be empty.")
    if np.any(~np.isfinite(arr)) or np.any(arr < 0.0) or np.any(arr > 1.0):
        raise ValueError("y_prob must contain finite probabilities in [0, 1].")
    return arr


def select_f1_optimal_threshold(
    y_true: Sequence[Any] | np.ndarray | pd.Series,
    y_prob: Sequence[float] | np.ndarray | pd.Series,
) -> tuple[float, float]:
    """
    Deterministically select the probability threshold maximizing F1 score
    under the decision rule `y_prob >= threshold`.

    Candidate thresholds are the unique values observed in `y_prob`.
    On exact F1 ties, the higher threshold is chosen so that fewer interventions
    are triggered for identical F1 performance. Handles boundary probabilities
    `0.0` and `1.0` cleanly.

    Returns
    -------
    tuple[float, float]
        `(selected_threshold, best_f1)`.
    """
    y_true_arr = validate_binary_target(y_true, name="y_true")
    y_prob_arr = _validate_probabilities(y_prob)
    if len(y_true_arr) != len(y_prob_arr):
        raise ValueError(
            f"Length mismatch: len(y_true)={len(y_true_arr)} != len(y_prob)={len(y_prob_arr)}"
        )

    order = np.argsort(-y_prob_arr, kind="mergesort")
    sorted_probs = y_prob_arr[order]
    sorted_y = y_true_arr[order]

    total_pos = int(np.sum(sorted_y == 1))
    cumsum_pos = np.cumsum(sorted_y)

    # Evaluate at the last index of each distinct probability value so all tied
    # probabilities are included together under `y_prob >= threshold`.
    distinct_mask = np.empty(len(sorted_probs), dtype=bool)
    distinct_mask[:-1] = sorted_probs[:-1] != sorted_probs[1:]
    distinct_mask[-1] = True
    threshold_indices = np.flatnonzero(distinct_mask)

    best_f1 = -1.0
    best_threshold = float(sorted_probs[threshold_indices[0]])

    # `sorted_probs[threshold_indices]` is strictly descending, so keeping the
    # first maximum (`f1 > best_f1 + 1e-12`) breaks ties in favor of the higher threshold.
    for idx in threshold_indices:
        selected = int(idx) + 1
        tp = int(cumsum_pos[idx])
        denom = selected + total_pos
        f1 = (2.0 * tp / denom) if denom > 0 else 0.0
        if f1 > best_f1 + 1e-12:
            best_f1 = float(f1)
            best_threshold = float(sorted_probs[idx])

    return best_threshold, best_f1


def select_top_k_predictions(
    y_prob: Sequence[float] | np.ndarray | pd.Series,
    capacity_fraction: float,
) -> tuple[np.ndarray, float, int]:
    """
    Select exactly `k = max(1, floor(n_samples * capacity_fraction))` customers
    ranked by descending predicted probability using deterministic, label-independent
    stable sorting (`np.argsort(-y_prob, kind="stable")`).

    Returns
    -------
    tuple[np.ndarray, float, int]
        `(y_pred, cutoff_probability, k)` where `cutoff_probability` is the lowest
        probability among the selected customers.
    """
    y_prob_arr = _validate_probabilities(y_prob)
    if not (0.0 < capacity_fraction <= 1.0):
        raise ValueError(
            f"capacity_fraction must be in (0, 1], got {capacity_fraction}."
        )

    n_samples = len(y_prob_arr)
    k = min(n_samples, max(1, int(math.floor(n_samples * capacity_fraction))))
    order = np.argsort(-y_prob_arr, kind="stable")
    selected_idx = order[:k]

    y_pred = np.zeros(n_samples, dtype=int)
    y_pred[selected_idx] = 1
    cutoff_probability = float(y_prob_arr[selected_idx[-1]])
    return y_pred, cutoff_probability, k


def apply_threshold_predictions(
    y_prob: Sequence[float] | np.ndarray | pd.Series,
    threshold: float,
) -> np.ndarray:
    """Apply binary decision rule `y_prob >= threshold` cleanly including 0.0 and 1.0."""
    y_prob_arr = _validate_probabilities(y_prob)
    if not np.isfinite(threshold) or threshold < 0.0 or threshold > 1.0:
        raise ValueError(f"threshold must be finite and in [0, 1], got {threshold}.")
    return (y_prob_arr >= threshold).astype(int)


def compute_probability_metrics(
    y_true: Sequence[Any] | np.ndarray | pd.Series,
    y_prob: Sequence[float] | np.ndarray | pd.Series,
) -> dict[str, float]:
    """Compute threshold-independent probability and ranking metrics."""
    y_true_arr = validate_binary_target(y_true, name="y_true")
    y_prob_arr = _validate_probabilities(y_prob)
    if len(y_true_arr) != len(y_prob_arr):
        raise ValueError(
            f"Length mismatch: len(y_true)={len(y_true_arr)} != len(y_prob)={len(y_prob_arr)}"
        )

    n_classes = len(np.unique(y_true_arr))
    if n_classes < 2:
        ap = float("nan")
        roc_auc = float("nan")
    else:
        ap = float(average_precision_score(y_true_arr, y_prob_arr))
        roc_auc = float(roc_auc_score(y_true_arr, y_prob_arr))

    brier = float(brier_score_loss(y_true_arr, y_prob_arr))
    ll = float(log_loss(y_true_arr, y_prob_arr, labels=[0, 1]))
    return {
        "average_precision": ap,
        "roc_auc": roc_auc,
        "brier_score": brier,
        "log_loss": ll,
    }


def compute_decision_metrics(
    y_true: Sequence[Any] | np.ndarray | pd.Series,
    y_pred: Sequence[Any] | np.ndarray | pd.Series,
) -> dict[str, float | int]:
    """
    Compute decision-level classification metrics directly from `y_true` and `y_pred`
    with fixed confusion matrix class order `[0, 1]` and safe zero-division handling.
    """
    y_true_arr = validate_binary_target(y_true, name="y_true")
    y_pred_arr = validate_binary_target(y_pred, name="y_pred")
    if len(y_true_arr) != len(y_pred_arr):
        raise ValueError(
            f"Length mismatch: len(y_true)={len(y_true_arr)} != len(y_pred)={len(y_pred_arr)}"
        )

    tn, fp, fn, tp = confusion_matrix(y_true_arr, y_pred_arr, labels=[0, 1]).ravel()
    tp_i, fp_i, tn_i, fn_i = int(tp), int(fp), int(tn), int(fn)
    n_samples = len(y_true_arr)

    selected_count = tp_i + fp_i
    selected_rate = float(selected_count / n_samples) if n_samples > 0 else 0.0
    pos_count = tp_i + fn_i
    neg_count = tn_i + fp_i
    positive_rate = float(pos_count / n_samples) if n_samples > 0 else 0.0

    precision = float(tp_i / selected_count) if selected_count > 0 else 0.0
    recall = float(tp_i / pos_count) if pos_count > 0 else 0.0
    f1_denom = 2 * tp_i + fp_i + fn_i
    f1 = float((2 * tp_i) / f1_denom) if f1_denom > 0 else 0.0
    specificity = float(tn_i / neg_count) if neg_count > 0 else 0.0
    balanced_accuracy = float(0.5 * (recall + specificity))
    precision_lift = float(precision / positive_rate) if positive_rate > 0.0 else 0.0

    return {
        "precision": precision,
        "recall": recall,
        "f1": f1,
        "specificity": specificity,
        "balanced_accuracy": balanced_accuracy,
        "tp": tp_i,
        "fp": fp_i,
        "tn": tn_i,
        "fn": fn_i,
        "selected_count": int(selected_count),
        "selected_rate": selected_rate,
        "precision_lift": precision_lift,
    }


def _extract_positive_proba(proba: np.ndarray, classes: Sequence[Any]) -> np.ndarray:
    """Extract positive-class (1) probability column from `predict_proba` output."""
    classes_list = list(classes)
    if 1 in classes_list:
        pos_col = classes_list.index(1)
        return np.asarray(proba[:, pos_col], dtype=float)
    return np.zeros(len(proba), dtype=float)


def _summarize_metric_values(values: Sequence[float]) -> dict[str, float]:
    """Compute Mean, Sample Std (ddof=1), Min, Max ignoring NaNs."""
    arr = np.asarray(values, dtype=float)
    valid = arr[~np.isnan(arr)]
    if len(valid) == 0:
        return {"mean": float("nan"), "std": float("nan"), "min": float("nan"), "max": float("nan")}
    ddof = 1 if len(valid) > 1 else 0
    return {
        "mean": float(np.mean(valid)),
        "std": float(np.std(valid, ddof=ddof)),
        "min": float(np.min(valid)),
        "max": float(np.max(valid)),
    }


def evaluate_config_nested_thresholds(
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
    Execute nested threshold optimization for a single Sigmoid-calibrated model
    configuration across all outer CV folds without validation leakage.

    For each outer fold:
      1. Split outer training data with a fresh 5-fold StratifiedKFold.
      2. Generate outer-training OOF probabilities via `cross_val_predict(..., n_jobs=1)`
         on a clone of the Sigmoid `CalibratedClassifierCV` estimator.
      3. Select the F1-optimal threshold strictly from those outer-training OOF probabilities.
      4. Refit a fresh clone of the Sigmoid `CalibratedClassifierCV` estimator on the
         entire outer training fold and predict probabilities on the outer validation fold.
      5. Evaluate all 6 decision strategies on the outer validation fold.
    """
    n_samples = len(X)
    validated_splits = validate_cv_splits(outer_splits, n_samples=n_samples)

    oof_prob = np.full(n_samples, np.nan, dtype=float)
    oof_fold = np.full(n_samples, -1, dtype=int)
    prediction_counts = np.zeros(n_samples, dtype=int)

    strategy_oof_preds: dict[str, np.ndarray] = {
        s.key: np.full(n_samples, -1, dtype=int) for s in DECISION_STRATEGIES
    }
    strategy_oof_cutoffs: dict[str, np.ndarray] = {
        s.key: np.full(n_samples, np.nan, dtype=float) for s in DECISION_STRATEGIES
    }

    threshold_records: list[dict[str, Any]] = []
    fold_metric_rows: list[dict[str, Any]] = []

    for fold_idx, (train_idx, val_idx) in enumerate(validated_splits):
        X_train = X.iloc[train_idx]
        y_train = y[train_idx]
        X_val = X.iloc[val_idx]
        y_val = y[val_idx]

        # Inner CV strictly on outer training fold to produce threshold-training OOF probabilities
        threshold_inner_cv = StratifiedKFold(
            n_splits=n_splits,
            shuffle=shuffle,
            random_state=random_state if shuffle else None,
        )
        inner_oof_proba_matrix = cross_val_predict(
            clone(estimator),
            X_train,
            y_train,
            cv=threshold_inner_cv,
            method="predict_proba",
            n_jobs=1,
        )
        if inner_oof_proba_matrix.ndim != 2 or inner_oof_proba_matrix.shape[1] != 2:
            raise RuntimeError(
                f"Expected binary predict_proba output shape (n, 2), got {inner_oof_proba_matrix.shape}."
            )
        inner_oof_prob = np.asarray(inner_oof_proba_matrix[:, 1], dtype=float)

        selected_threshold, inner_oof_f1 = select_f1_optimal_threshold(
            y_true=y_train,
            y_prob=inner_oof_prob,
        )

        threshold_records.append(
            {
                "config_key": config.key,
                "config_label": config.label,
                "model": config.model_name,
                "scenario": config.scenario,
                "imbalance_method": config.imbalance_method,
                "calibration_method": CALIBRATION_METHOD,
                "fold": int(fold_idx),
                "selected_threshold": float(selected_threshold),
                "inner_oof_f1": float(inner_oof_f1),
                "inner_oof_sample_count": int(len(y_train)),
                "inner_oof_positive_count": int(np.sum(y_train == 1)),
            }
        )

        # Refit final outer model strictly on the full outer training fold
        outer_model = clone(estimator)
        outer_model.fit(X_train, y_train)
        val_proba_matrix = outer_model.predict_proba(X_val)
        val_prob = _extract_positive_proba(val_proba_matrix, outer_model.classes_)

        oof_prob[val_idx] = val_prob
        oof_fold[val_idx] = fold_idx
        prediction_counts[val_idx] += 1

        # Probability metrics are invariant across decision strategies for this (config, fold)
        prob_metrics = compute_probability_metrics(y_true=y_val, y_prob=val_prob)

        for strategy in DECISION_STRATEGIES:
            if strategy.kind == "fixed_threshold":
                assert strategy.threshold is not None
                cutoff_prob = float(strategy.threshold)
                val_pred = apply_threshold_predictions(val_prob, threshold=cutoff_prob)
            elif strategy.kind == "f1_optimal":
                cutoff_prob = float(selected_threshold)
                val_pred = apply_threshold_predictions(val_prob, threshold=cutoff_prob)
            elif strategy.kind == "top_k":
                assert strategy.capacity_fraction is not None
                val_pred, cutoff_prob, _ = select_top_k_predictions(
                    val_prob, capacity_fraction=strategy.capacity_fraction
                )
            else:
                raise ValueError(f"Unsupported strategy kind: {strategy.kind}")

            strategy_oof_preds[strategy.key][val_idx] = val_pred
            strategy_oof_cutoffs[strategy.key][val_idx] = cutoff_prob

            dec_metrics = compute_decision_metrics(y_true=y_val, y_pred=val_pred)

            fold_metric_rows.append(
                {
                    "config_key": config.key,
                    "config_label": config.label,
                    "model": config.model_name,
                    "scenario": config.scenario,
                    "imbalance_method": config.imbalance_method,
                    "calibration_method": CALIBRATION_METHOD,
                    "strategy": strategy.key,
                    "strategy_label": strategy.label,
                    "fold": int(fold_idx),
                    "cutoff_probability": float(cutoff_prob),
                    "n_samples": int(len(y_val)),
                    "n_positive": int(np.sum(y_val == 1)),
                    **dec_metrics,
                    **prob_metrics,
                }
            )

    if not np.all(prediction_counts == 1):
        raise RuntimeError(
            "OOF coverage invariant violated: every observation must be predicted exactly once."
        )

    oof_df = pd.DataFrame(
        {
            "config_key": config.key,
            "config_label": config.label,
            "model": config.model_name,
            "scenario": config.scenario,
            "imbalance_method": config.imbalance_method,
            "calibration_method": CALIBRATION_METHOD,
            "subscription_id": metadata_df["subscription_id"].to_numpy(),
            "account_id": metadata_df["account_id"].to_numpy(),
            "target": target,
            "y_true": y,
            "y_probability": oof_prob,
            "fold": oof_fold,
        }
    )

    pooled_prob_metrics = compute_probability_metrics(y_true=y, y_prob=oof_prob)
    decision_frames: list[pd.DataFrame] = []
    summary_rows: list[dict[str, Any]] = []
    fold_df_config = pd.DataFrame(fold_metric_rows)

    for strategy in DECISION_STRATEGIES:
        s_pred = strategy_oof_preds[strategy.key]
        s_cutoff = strategy_oof_cutoffs[strategy.key]

        decision_frames.append(
            pd.DataFrame(
                {
                    "config_key": config.key,
                    "strategy": strategy.key,
                    "subscription_id": metadata_df["subscription_id"].to_numpy(),
                    "account_id": metadata_df["account_id"].to_numpy(),
                    "fold": oof_fold,
                    "y_true": y,
                    "y_probability": oof_prob,
                    "y_pred": s_pred,
                    "cutoff_probability": s_cutoff,
                }
            )
        )

        pooled_dec = compute_decision_metrics(y_true=y, y_pred=s_pred)
        sub_folds = fold_df_config[fold_df_config["strategy"] == strategy.key]
        cutoff_stats = _summarize_metric_values(sub_folds["cutoff_probability"].to_numpy(dtype=float))

        row: dict[str, Any] = {
            "config_key": config.key,
            "config_label": config.label,
            "model": config.model_name,
            "scenario": config.scenario,
            "imbalance_method": config.imbalance_method,
            "calibration_method": CALIBRATION_METHOD,
            "strategy": strategy.key,
            "strategy_label": strategy.label,
            "target": target,
            "n_samples": int(len(y)),
            "n_positive": int(np.sum(y == 1)),
            "cutoff_probability_mean": cutoff_stats["mean"],
            "cutoff_probability_std": cutoff_stats["std"],
            "cutoff_probability_min": cutoff_stats["min"],
            "cutoff_probability_max": cutoff_stats["max"],
        }

        for metric in DECISION_METRIC_KEYS:
            stats = _summarize_metric_values(sub_folds[metric].to_numpy(dtype=float))
            row[f"{metric}_mean"] = stats["mean"]
            row[f"{metric}_std"] = stats["std"]
            row[f"{metric}_oof"] = float(pooled_dec[metric])

        for cm_key in CONFUSION_METRIC_KEYS:
            row[f"{cm_key}_oof"] = int(pooled_dec[cm_key])

        for metric in PROBABILITY_METRIC_KEYS:
            stats = _summarize_metric_values(sub_folds[metric].to_numpy(dtype=float))
            row[f"{metric}_mean"] = stats["mean"]
            row[f"{metric}_std"] = stats["std"]
            row[f"{metric}_oof"] = float(pooled_prob_metrics[metric])

        summary_rows.append(row)

    return {
        "oof_df": oof_df,
        "decision_df": pd.concat(decision_frames, ignore_index=True),
        "threshold_records": threshold_records,
        "fold_metric_rows": fold_metric_rows,
        "summary_rows": summary_rows,
        "pooled_probability_metrics": pooled_prob_metrics,
    }


def plot_decision_strategy_comparison(
    summary_df: pd.DataFrame,
    positive_rate: float,
    output_path: Path,
) -> Path:
    """
    Render a 2x2 Turkish visualization comparing Precision and Recall (5-fold Mean ± Std)
    across the six decision strategies for all four Sigmoid-calibrated model configurations.
    """
    out_path = Path(output_path)
    out_path.parent.mkdir(parents=True, exist_ok=True)

    fig, axes = plt.subplots(2, 2, figsize=(15, 10.5), sharey=True)
    axes_flat = axes.ravel()

    strategy_keys = [s.key for s in DECISION_STRATEGIES]
    strategy_labels = [s.short_label for s in DECISION_STRATEGIES]
    x = np.arange(len(strategy_keys))
    bar_width = 0.36

    precision_color = "#2E86AB"
    recall_color = "#E07A5F"
    baseline_color = "#4C566A"

    for ax, config in zip(axes_flat, CALIBRATION_MODEL_CONFIGS):
        sub = (
            summary_df[summary_df["config_key"] == config.key]
            .set_index("strategy")
            .loc[strategy_keys]
        )

        prec_mean = sub["precision_mean"].to_numpy(dtype=float)
        prec_std = sub["precision_std"].to_numpy(dtype=float)
        rec_mean = sub["recall_mean"].to_numpy(dtype=float)
        rec_std = sub["recall_std"].to_numpy(dtype=float)

        bars_p = ax.bar(
            x - bar_width / 2,
            prec_mean,
            width=bar_width,
            yerr=prec_std,
            capsize=3,
            color=precision_color,
            alpha=0.9,
            edgecolor="white",
            linewidth=0.6,
            error_kw={"elinewidth": 1.1, "ecolor": "#1B4965"},
            label="Precision (Kesinlik)",
        )
        bars_r = ax.bar(
            x + bar_width / 2,
            rec_mean,
            width=bar_width,
            yerr=rec_std,
            capsize=3,
            color=recall_color,
            alpha=0.9,
            edgecolor="white",
            linewidth=0.6,
            error_kw={"elinewidth": 1.1, "ecolor": "#9C3D24"},
            label="Recall (Duyarlılık)",
        )

        ax.axhline(
            positive_rate,
            color=baseline_color,
            linestyle="--",
            linewidth=1.2,
            label=f"Pozitif Sınıf Oranı (%{positive_rate * 100:.2f})",
        )

        for bar, val, err in zip(bars_p, prec_mean, prec_std):
            label_y = min(val + (err if np.isfinite(err) else 0.0) + 0.018, 0.99)
            ax.text(
                bar.get_x() + bar.get_width() / 2,
                label_y,
                f"{val:.2f}",
                ha="center",
                va="bottom",
                fontsize=7.5,
                color="#1B4965",
                fontweight="bold",
            )
        for bar, val, err in zip(bars_r, rec_mean, rec_std):
            label_y = min(val + (err if np.isfinite(err) else 0.0) + 0.018, 0.99)
            ax.text(
                bar.get_x() + bar.get_width() / 2,
                label_y,
                f"{val:.2f}",
                ha="center",
                va="bottom",
                fontsize=7.5,
                color="#9C3D24",
                fontweight="bold",
            )

        ax.set_title(f"{config.label} (Sigmoid)", fontsize=11.5, fontweight="bold", pad=8)
        ax.set_xticks(x)
        ax.set_xticklabels(strategy_labels, fontsize=9, rotation=15, ha="right")
        ax.set_ylim(0.0, 1.05)
        ax.grid(True, axis="y", linestyle=":", alpha=0.55)
        ax.set_axisbelow(True)

    for ax in axes[1, :]:
        ax.set_xlabel("Karar Stratejisi", fontsize=10.5, fontweight="bold")
    for ax in axes[:, 0]:
        ax.set_ylabel("Metrik Değeri (5-Fold Ortalama ± Std)", fontsize=10.5, fontweight="bold")

    handles, labels = axes_flat[0].get_legend_handles_labels()
    fig.legend(
        handles,
        labels,
        loc="upper center",
        bbox_to_anchor=(0.5, 0.945),
        ncol=3,
        frameon=True,
        fontsize=10,
    )

    fig.suptitle(
        "Karar Stratejilerine Göre Precision ve Recall Karşılaştırması (5-Fold Dış CV, Sigmoid Kalibrasyon)",
        fontsize=13,
        fontweight="bold",
        y=0.985,
    )
    fig.tight_layout(rect=[0.0, 0.0, 1.0, 0.91])
    fig.savefig(out_path, dpi=150)
    plt.close(fig)
    return out_path


def _render_experiment_markdown(
    payload: dict[str, Any],
    summary_df: pd.DataFrame,
    fold_df: pd.DataFrame,
    threshold_df: pd.DataFrame,
) -> str:
    """Render the complete 13-section Turkish Markdown report."""
    dist = payload["class_distribution"]
    cv_cfg = payload["cv_config"]

    lines: list[str] = [
        "# Karar Eşiği Optimizasyonu (Decision Threshold Optimization) Deney Raporu",
        "",
        "## 1. Deney Amacı ve Kapsamı",
        "",
        "Bu deney, olasılık kalibrasyonu aşamasında Sigmoid (Platt Scaling) ile kalibre edilen dört model konfigürasyonu üzerinde altı farklı karar stratejisini (`fixed_0_5`, `f1_optimal`, `top_5_pct`, `top_10_pct`, `top_15_pct`, `top_20_pct`) sızıntısız iç içe (nested) çapraz doğrulama düzeninde karşılaştırmak amacıyla gerçekleştirilmiştir.",
        "",
        f"- **Hedef Değişken**: `{payload['target']}`",
        f"- **Kalibrasyon Yöntemi**: Yalnızca **Sigmoid (Platt Scaling)** (`ensemble=False`, `n_jobs=1`). Önceki kalibrasyon deneyinde Sigmoid kalibrasyonu AP ve ROC-AUC sıralamasını korurken Brier Score ve Log Loss metriklerini iyileştirdiği için seçilmiştir; Isotonic kalibrasyon bu aşamanın kapsamı dışındadır.",
        f"- **Deney Kapsamı**: `4` model konfigürasyonu × `5` dış fold = **`{payload['outer_model_evaluation_count']}` dış fold model değerlendirmesi**; `4` konfigürasyon × `6` karar stratejisi = **`{payload['summary_row_count']}` özet satırı** ve **`{payload['fold_metric_row_count']}` fold metrik satırı**.",
        "- **Kapsam Sınırı**: Yeni hiperparametre optimizasyonu yapılmamış, mevcut model parametreleri korunmuş ve full-cohort `.joblib` model dosyası üretilmemiştir.",
        "",
        "---",
        "",
        "## 2. Veri Seti ve CV Yapılandırması",
        "",
        f"- **Veri Seti**: `{payload['dataset_path']}`",
        f"- **Feature Manifest**: `{payload['manifest_path']}` (Sürüm: `{payload['manifest_version']}` — Slim-No-Lag)",
        f"- **Veri Seti Parmak İzi (SHA-256)**: `{payload['dataset_fingerprint']}`",
        f"- **Toplam Gözlem**: **{dist['n_samples']:,}** | **Pozitif (Churn = 1)**: **{dist['n_positive']:,}** (%{dist['positive_rate_pct']:.2f}) | **Negatif**: **{dist['n_negative']:,}**",
        f"- **Dış CV**: `StratifiedKFold(n_splits={cv_cfg['n_splits']}, shuffle={cv_cfg['shuffle']}, random_state={cv_cfg['random_state']})`",
        f"- **Dış CV Split Parmak İzi**: `{cv_cfg['splits_fingerprint']}`",
        f"- **Eşik Seçimi İç CV**: Her dış eğitim fold'u içinde `StratifiedKFold(n_splits={cv_cfg['threshold_inner_n_splits']}, shuffle={cv_cfg['shuffle']}, random_state={cv_cfg['random_state']})` (`cross_val_predict(..., n_jobs=1)`)",
        f"- **Kalibrasyon İç CV**: `CalibratedClassifierCV(..., method='sigmoid', cv=StratifiedKFold(5, shuffle=True, random_state=42), ensemble=False, n_jobs=1)`",
        "",
        "---",
        "",
        "## 3. Nested Threshold Optimization Yöntemi",
        "",
        "Her dış fold (`0..4`) için karar eşiği optimizasyonu aşağıdaki adımlarla tamamen bağımsız ve iç içe (nested) biçimde yürütülmüştür:",
        "",
        "1. **Dış Eğitim/Doğrulama Ayrımı**: Paylaşılan dış CV split'leri kullanılarak outer training (`X_train`, `y_train`) ve outer validation (`X_val`, `y_val`) ayrılır.",
        "2. **İç OOF Olasılık Üretimi**: Yalnızca outer training verisi üzerinde yeni bir 5-fold `StratifiedKFold(shuffle=True, random_state=42)` oluşturulur. Sigmoid `CalibratedClassifierCV` estimator'ı doğrudan `cross_val_predict(..., method='predict_proba', n_jobs=1)` içine verilir. Böylece her iç fold'da temel estimator yalnızca iç eğitim verisiyle eğitilir, Sigmoid kalibrasyonu da yalnızca o iç eğitim verisinin kendi iç CV'sinde öğrenilir ve tahmin ilgili iç doğrulama parçasına üretilir.",
        "3. **Deterministik F1-Optimal Eşik Seçimi**: Yalnızca outer training OOF olasılıkları ve `y_train` etiketleri kullanılarak `probability >= threshold` kuralı altında F1 skorunu maksimize eden aday eşik seçilir. Aday eşikler iç OOF olasılıklarının tekil değerlerinden türetilir; eşit F1 durumunda daha az müdahale tetikleyen **daha yüksek eşik** seçilir.",
        "4. **Final Dış Model Eğitimi ve Değerlendirme**: Eşik belirlendikten sonra aynı Sigmoid `CalibratedClassifierCV` estimator'ı yalnızca outer training verisinin tamamıyla yeniden eğitilir, outer validation olasılıkları üretilir ve seçilen eşik bu olasılıklara uygulanır.",
        "5. **Bağımsız 5 Eşik**: Beş dış fold'un her biri kendi F1-optimal eşiğini öğrenir. Tüm veri seti üzerinde tek seferde eşik seçip aynı OOF tahminlerinde değerlendirme yapılmamıştır.",
        "",
        "*(Not: Eşik seçimi için üretilen iç OOF tahminleri yalnızca eşik belirleme amacıyla kullanılmış; bağımsız model genelleme performansı olarak raporlanmamıştır.)*",
        "",
        "---",
        "",
        "## 4. Leakage Kontrolleri",
        "",
        "- **Outer Validation İzolasyonu**: Outer validation verisi (`X_val`, `y_val`) model eğitimi, ön işleme (`SimpleImputer`, `OneHotEncoder`, `StandardScaler`), örnek ağırlığı hesaplama (`BalancedSampleWeightClassifier`), Sigmoid kalibratör eğitimi ve F1-optimal eşik seçimi süreçlerinin hiçbirine dahil edilmez.",
        "- **Etiketten Bağımsız Top-K Seçimi**: Top-K stratejilerinde müşteriler yalnızca tahmin edilen olasılıklara göre azalan sırada (`np.argsort(-y_prob, kind='stable')`) sıralanır; eşit olasılıklarda yalnızca mevcut satır sırası kullanılır, `y_true` hiçbir aşamada sıralama veya seçime girmez.",
        "- **Metadata ve Sızıntı Sütunu Koruması**: `subscription_id` ve `account_id` yalnızca çıktı tablolarında izlenebilirlik amacıyla taşınır; model matrisine (`X`) hiçbir koşulda girmez.",
        "- **Parmak İzi Doğrulaması**: Veri seti SHA-256 parmak izi, gözlem/pozitif sayısı ve dış CV split parmak izi deney başında otomatik olarak doğrulanır.",
        "",
        "---",
        "",
        "## 5. Model Konfigürasyonları",
        "",
        "Olasılık ve sıralama metrikleri (`AP`, `ROC-AUC`, `Brier Score`, `Log Loss`) yalnızca kalibre edilmiş olasılıklara bağlıdır; karar stratejisi değiştiğinde bu metrikler **değişmez**. Dört Sigmoid-kalibre model konfigürasyonunun dış 5-fold olasılık performansı aşağıdadır:",
        "",
        "| Konfigürasyon | Model | Senaryo | Dengesizlik Yöntemi | AP (Mean ± Std) | ROC-AUC (Mean ± Std) | Brier (Mean ± Std) | Log Loss (Mean ± Std) | AP (OOF) | Brier (OOF) | Log Loss (OOF) |",
        "|---|---|---|---|---:|---:|---:|---:|---:|---:|---:|",
    ]

    prob_summary = summary_df.drop_duplicates(subset=["config_key"], keep="first")
    for _, r in prob_summary.iterrows():
        lines.append(
            f"| `{r['config_key']}` | `{r['model']}` | `{r['scenario']}` | `{r['imbalance_method']}` | "
            f"{r['average_precision_mean']:.4f} ± {r['average_precision_std']:.4f} | "
            f"{r['roc_auc_mean']:.4f} ± {r['roc_auc_std']:.4f} | "
            f"{r['brier_score_mean']:.4f} ± {r['brier_score_std']:.4f} | "
            f"{r['log_loss_mean']:.4f} ± {r['log_loss_std']:.4f} | "
            f"{r['average_precision_oof']:.4f} | {r['brier_score_oof']:.4f} | {r['log_loss_oof']:.4f} |"
        )

    lines.extend(
        [
            "",
            "---",
            "",
            "## 6. Karar Stratejilerinin Tanımları",
            "",
            "| Strateji | Tür | Tanım |",
            "|---|---|---|",
        ]
    )
    for s in DECISION_STRATEGIES:
        kind_tr = {
            "fixed_threshold": "Sabit Eşik",
            "f1_optimal": "Nested İstatistiksel Eşik",
            "top_k": "Sıralama / Kapasite Politikası",
        }[s.kind]
        lines.append(f"| `{s.key}` | {kind_tr} | {s.description} |")

    lines.extend(
        [
            "",
            "> [!IMPORTANT]",
            "> **Top-K Politikası ve Cutoff Olasılığı Notu**: `top_5_pct`, `top_10_pct`, `top_15_pct` ve `top_20_pct` stratejileri sabit bir global olasılık eşiği değildir; her dış doğrulama grubunda `max(1, floor(n_samples * capacity_fraction))` sayıda müşteriyi olasılık sırasına göre seçen bir müdahale kapasitesi politikasıdır. Eşit olasılıklar (tie) durumunda deterministik satır sırası tie-break uygulandığından, kaydedilen `cutoff_probability` değeri tek başına seçilen müşteri sayısını benzersiz biçimde ifade etmeyebilir.",
            "",
            "---",
            "",
            "## 7. Fold Bazlı Sonuçlar",
            "",
            "Tüm `4 × 6 × 5 = 120` fold değerlendirmesinin tam tablosu `fold_metrics.csv` dosyasında yer almaktadır. Aşağıda her konfigürasyon için `fixed_0_5`, `f1_optimal` ve `top_15_pct` stratejilerinin fold bazlı özet görünümü sunulmuştur:",
            "",
            "| Konfigürasyon | Strateji | Fold | Cutoff / Eşik | Seçilen | Precision | Recall | F1 | Specificity | Bal. Acc | Lift | TP | FP | TN | FN |",
            "|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|",
        ]
    )

    highlight_strategies = ("fixed_0_5", "f1_optimal", "top_15_pct")
    fold_subset = fold_df[fold_df["strategy"].isin(highlight_strategies)]
    for _, r in fold_subset.iterrows():
        lines.append(
            f"| `{r['config_key']}` | `{r['strategy']}` | {int(r['fold'])} | "
            f"{r['cutoff_probability']:.4f} | {int(r['selected_count'])} | "
            f"{r['precision']:.4f} | {r['recall']:.4f} | {r['f1']:.4f} | "
            f"{r['specificity']:.4f} | {r['balanced_accuracy']:.4f} | {r['precision_lift']:.2f}x | "
            f"{int(r['tp'])} | {int(r['fp'])} | {int(r['tn'])} | {int(r['fn'])} |"
        )

    lines.extend(
        [
            "",
            "---",
            "",
            "## 8. Mean ± Std Sonuçları (5 Dış Fold)",
            "",
            "> [!NOTE]",
            "> **Metodolojik Not (`Mean ± Std`)**: Aşağıdaki `Mean ± Std` değerleri yalnızca beş dış CV fold'unun aritmetik ortalamasını ve örneklem standart sapmasını (`ddof=1`) gösterir. Bu değerler güven aralığı (confidence interval) veya istatistiksel anlamlılık kanıtı değildir.",
            "",
            "| Konfigürasyon | Strateji | Precision (Mean ± Std) | Recall (Mean ± Std) | F1 (Mean ± Std) | Specificity (Mean ± Std) | Balanced Acc (Mean ± Std) | Seçim Oranı | Precision Lift (Mean ± Std) | Cutoff (Mean ± Std) |",
            "|---|---|---:|---:|---:|---:|---:|---:|---:|---:|",
        ]
    )

    for _, r in summary_df.iterrows():
        lines.append(
            f"| `{r['config_key']}` | `{r['strategy']}` | "
            f"{r['precision_mean']:.4f} ± {r['precision_std']:.4f} | "
            f"{r['recall_mean']:.4f} ± {r['recall_std']:.4f} | "
            f"{r['f1_mean']:.4f} ± {r['f1_std']:.4f} | "
            f"{r['specificity_mean']:.4f} ± {r['specificity_std']:.4f} | "
            f"{r['balanced_accuracy_mean']:.4f} ± {r['balanced_accuracy_std']:.4f} | "
            f"%{r['selected_rate_mean'] * 100:.2f} | "
            f"{r['precision_lift_mean']:.2f}x ± {r['precision_lift_std']:.2f} | "
            f"{r['cutoff_probability_mean']:.4f} ± {r['cutoff_probability_std']:.4f} |"
        )

    lines.extend(
        [
            "",
            "Karar stratejileri genelinde Precision ve Recall karşılaştırması `decision_strategy_comparison.png` grafiğinde görselleştirilmiştir.",
            "",
            "---",
            "",
            "## 9. Birleştirilmiş OOF Sonuçları",
            "",
            "Her gözlemin yalnızca kendi dış doğrulama fold'undan aldığı karar etiketleri (`decision_predictions.csv`) birleştirilerek hesaplanan tüm kohort OOF metrikleri aşağıdadır:",
            "",
            "| Konfigürasyon | Strateji | Precision (OOF) | Recall (OOF) | F1 (OOF) | Specificity (OOF) | Bal. Acc (OOF) | Seçilen | Seçim Oranı | Lift (OOF) | TP | FP | TN | FN |",
            "|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|",
        ]
    )

    for _, r in summary_df.iterrows():
        lines.append(
            f"| `{r['config_key']}` | `{r['strategy']}` | "
            f"{r['precision_oof']:.4f} | {r['recall_oof']:.4f} | {r['f1_oof']:.4f} | "
            f"{r['specificity_oof']:.4f} | {r['balanced_accuracy_oof']:.4f} | "
            f"{int(round(r['selected_count_oof']))} | %{r['selected_rate_oof'] * 100:.2f} | "
            f"{r['precision_lift_oof']:.2f}x | "
            f"{int(r['tp_oof'])} | {int(r['fp_oof'])} | {int(r['tn_oof'])} | {int(r['fn_oof'])} |"
        )

    lines.extend(
        [
            "",
            "---",
            "",
            "## 10. F1 Threshold Değerlerinin Fold Bazlı Dağılımı",
            "",
            "Her dış fold'da yalnızca outer training iç OOF tahminlerinden seçilen F1-optimal eşikler ve iç OOF F1 değerleri aşağıdadır (ayrıntılar `threshold_selection.csv` dosyasındadır):",
            "",
            "| Konfigürasyon | Fold | Seçilen Eşik | İç OOF F1 | İç OOF Gözlem | İç OOF Pozitif |",
            "|---|---:|---:|---:|---:|---:|",
        ]
    )

    for _, r in threshold_df.iterrows():
        lines.append(
            f"| `{r['config_key']}` | {int(r['fold'])} | {r['selected_threshold']:.4f} | "
            f"{r['inner_oof_f1']:.4f} | {int(r['inner_oof_sample_count'])} | {int(r['inner_oof_positive_count'])} |"
        )

    lines.extend(
        [
            "",
            "### Konfigürasyon Bazında Öğrenilen F1-Optimal Eşik Özeti",
            "",
            "| Konfigürasyon | Ortalama Eşik ± Std | Min Eşik | Max Eşik | Ortalama İç OOF F1 ± Std |",
            "|---|---:|---:|---:|---:|",
        ]
    )

    for config in CALIBRATION_MODEL_CONFIGS:
        sub_t = threshold_df[threshold_df["config_key"] == config.key]
        t_stats = _summarize_metric_values(sub_t["selected_threshold"].to_numpy(dtype=float))
        f1_stats = _summarize_metric_values(sub_t["inner_oof_f1"].to_numpy(dtype=float))
        lines.append(
            f"| `{config.key}` | {t_stats['mean']:.4f} ± {t_stats['std']:.4f} | "
            f"{t_stats['min']:.4f} | {t_stats['max']:.4f} | "
            f"{f1_stats['mean']:.4f} ± {f1_stats['std']:.4f} |"
        )

    lines.extend(
        [
            "",
            "---",
            "",
            "## 11. Top-K Kapasite Karşılaştırması",
            "",
            "Aşağıdaki tablo, dört kapasite diliminde (`%5`, `%10`, `%15`, `%20`) tüm modellerin 5-fold ortalama Precision, Recall, Precision Lift ve birleştirilmiş OOF yakalanan churn (`TP`) sayılarını karşılaştırmaktadır:",
            "",
            "| Kapasite | Konfigürasyon | Precision (Mean ± Std) | Recall (Mean ± Std) | Lift (Mean ± Std) | Yakalanan Churn (OOF TP) | Toplam Seçilen (OOF) |",
            "|---|---|---:|---:|---:|---:|---:|",
        ]
    )

    topk_keys = ("top_5_pct", "top_10_pct", "top_15_pct", "top_20_pct")
    topk_sub = summary_df[summary_df["strategy"].isin(topk_keys)]
    for strat_key in topk_keys:
        for _, r in topk_sub[topk_sub["strategy"] == strat_key].iterrows():
            lines.append(
                f"| `{strat_key}` | `{r['config_key']}` | "
                f"{r['precision_mean']:.4f} ± {r['precision_std']:.4f} | "
                f"{r['recall_mean']:.4f} ± {r['recall_std']:.4f} | "
                f"{r['precision_lift_mean']:.2f}x ± {r['precision_lift_std']:.2f} | "
                f"{int(r['tp_oof'])} / {int(r['n_positive'])} | {int(round(r['selected_count_oof']))} |"
            )

    # Dynamic data-driven highlights for Section 12
    fixed_sub = summary_df[summary_df["strategy"] == "fixed_0_5"]
    f1_sub = summary_df[summary_df["strategy"] == "f1_optimal"]
    best_f1_row = f1_sub.loc[f1_sub["f1_mean"].idxmax()]
    best_top10_row = summary_df[summary_df["strategy"] == "top_10_pct"].sort_values(
        "precision_mean", ascending=False
    ).iloc[0]
    best_top20_row = summary_df[summary_df["strategy"] == "top_20_pct"].sort_values(
        "recall_mean", ascending=False
    ).iloc[0]

    fixed_min_pct = fixed_sub["selected_rate_mean"].min() * 100.0
    fixed_max_pct = fixed_sub["selected_rate_mean"].max() * 100.0
    if fixed_max_pct == 0.0:
        fixed_rate_phrase = "hiçbir gözlem `0.5` eşiğini geçmemektedir (ortalama seçim oranı: %0.00)"
    else:
        fixed_rate_phrase = (
            f"çok az sayıda müşteri seçilmektedir (ortalama seçim oranı: %{fixed_min_pct:.2f} – %{fixed_max_pct:.2f})"
        )

    lines.extend(
        [
            "",
            "---",
            "",
            "## 12. Model ve Strateji Yorumları",
            "",
            f"- **Sabit `0.5` Eşiği Davranışı**: Pozitif sınıf oranı %{dist['positive_rate_pct']:.2f} olan bu veri setinde Sigmoid kalibrasyonu olasılıkları doğal sınıf oranına çektiği için sabit `0.5` eşiğinde {fixed_rate_phrase}. Bu durum, kalibre edilmiş olasılıklar üzerinde varsayılan `0.5` eşiğinin operasyonel Recall açısından yetersiz kaldığını göstermektedir.",
            f"- **F1-Optimal Eşik (İstatistiksel Referans)**: Nested F1 optimizasyonu, tüm modellerde eşiği doğal pozitif oranına yakın seviyelere çekerek Recall ve F1 değerlerini belirgin biçimde yükseltmiştir. En yüksek 5-fold ortalama F1 skoru `{best_f1_row['config_key']}` konfigürasyonunda **{best_f1_row['f1_mean']:.4f} ± {best_f1_row['f1_std']:.4f}** (Precision: {best_f1_row['precision_mean']:.4f}, Recall: {best_f1_row['recall_mean']:.4f}, seçim oranı: %{best_f1_row['selected_rate_mean'] * 100:.2f}) olarak gözlenmiştir. Ancak F1-optimal eşik, Precision ve Recall'u eşit ağırlıklandıran yalnızca **istatistiksel bir optimizasyon referansıdır**; nihai iş kararı olarak kabul edilmemelidir.",
            f"- **Top-K Kapasite Stratejileri (İş Kapasitesi Simülasyonu)**: Kapasite `%5`'ten `%20`'ye genişledikçe Recall tüm modellerde sistematik olarak artarken, Precision ve Lift değerleri model ve kapasite dilimine göre değişkenlik göstermektedir. `top_10_pct` diliminde en yüksek ortalama Precision `{best_top10_row['config_key']}` ile **{best_top10_row['precision_mean']:.4f}** (Lift: **{best_top10_row['precision_lift_mean']:.2f}x**), `top_20_pct` diliminde en yüksek ortalama Recall `{best_top20_row['config_key']}` ile **{best_top20_row['recall_mean']:.4f}** olarak gözlenmiştir.",
            "- **İki Yaklaşımın Ayrımı**: `f1_optimal` stratejisi olasılık eşiğine dayalı istatistiksel bir referans noktası sunarken, `top_k` stratejileri her değerlendirme grubunda sabit oranda müşteriyi sıralayarak seçen bir müdahale kapasitesi simülasyonudur. İki yaklaşım farklı operasyonel varsayımlara dayanır ve birbirinin yerine kullanılmamalıdır.",
            "",
            "---",
            "",
            "## 13. Metodolojik Sınırlılıklar",
            "",
            "1. **Gerçek İş Kapasitesi Verisinin Yokluğu**: Top-K stratejileri (`%5`, `%10`, `%15`, `%20`) gerçek bir şirketin müşteri başarı / elde tutma ekibi kapasite verisine değil, varsayımsal bir iş kapasitesi simülasyonuna dayanmaktadır.",
            "2. **Ekonomik ve Maliyet Verilerinin Eksikliği**: Gerçek müdahale maliyeti, elde tutma kampanyasının başarı oranı veya müşteri başına ekonomik değer (LTV / kurtarılabilir MRR) bilgisi bulunmadığından finansal açıdan optimal karar eşiği iddiasında bulunulamaz.",
            "3. **F1-Optimal Eşiğin Rolü**: `f1_optimal` stratejisi yalnızca istatistiksel bir referans olarak değerlendirilmelidir; yanlış pozitif ve yanlış negatif maliyetlerinin eşit olmadığı B2B SaaS ortamında nihai iş kararı yerine geçmez.",
            "4. **5-Fold Örneklem Büyüklüğü ve Varyans**: 1.242 gözlem (182 pozitif; fold başına ~36–37 pozitif) üzerinde 5 dış fold ile hesaplanan `Mean ± Std` değerleri güven aralığı veya istatistiksel anlamlılık kanıtı değildir. Fold'lar arasında seçilen F1 eşiklerinin değişkenlik göstermesi bu sınırlı örneklem yapısının doğal sonucudur.",
            "5. **Tek Kalibrasyon Yöntemi ve Sabit Model Parametreleri**: Bu deney yalnızca Sigmoid kalibrasyonu ve mevcut sabit model parametreleri üzerinde yürütülmüştür; hiperparametre optimizasyonu ve nihai model seçimi bu aşamanın kapsamı dışındadır.",
            "6. **Top-K Politikalarının Fold Bazlı Uygulanması**: Top-K politikaları her outer validation fold'unda bağımsız olarak uygulanmıştır. Birleştirilmiş OOF sonuçları, her fold'da ayrı kapasite kotası uygulanmasının toplamını temsil eder; tek bir nihai modelin tüm 1.242 müşteriyi tek seferde sıralayarak oluşturduğu global müdahale listesiyle birebir eşdeğer değildir. Üretim ortamındaki tek bir müşteri portföyünde kapasite politikası ayrıca değerlendirilmelidir.",
        ]
    )

    return "\n".join(lines) + "\n"


def run_threshold_optimization_experiment(
    dataset_path: Path = DEFAULT_DATASET_PATH,
    manifest_path: Path = DEFAULT_MANIFEST_PATH,
    output_dir: Path = DEFAULT_THRESHOLD_OPTIMIZATION_DIR,
    target: str = PRIMARY_TARGET,
    n_splits: int = DEFAULT_CV_SPLITS,
    shuffle: bool = True,
    random_state: int = RANDOM_STATE,
    registry: ModelRegistry | None = None,
    verify_expected_fingerprints: bool = True,
) -> dict[str, Any]:
    """
    Execute the nested Decision Threshold Optimization experiment across the four
    Sigmoid-calibrated model configurations and six decision strategies, writing
    all CSV, JSON, Markdown, and PNG outputs to `output_dir`.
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
    y_series = df[target]
    y_arr = validate_binary_target(y_series, name=target)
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

    # Cache scenario feature matrices using existing manifest/preprocessing utilities
    scenario_features_cache: dict[str, tuple[pd.DataFrame, list[str], list[str]]] = {}
    for cfg in CALIBRATION_MODEL_CONFIGS:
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

    all_oof_frames: list[pd.DataFrame] = []
    all_decision_frames: list[pd.DataFrame] = []
    all_threshold_records: list[dict[str, Any]] = []
    all_fold_rows: list[dict[str, Any]] = []
    all_summary_rows: list[dict[str, Any]] = []

    for cfg in CALIBRATION_MODEL_CONFIGS:
        X_scenario, categorical_features, numeric_features = scenario_features_cache[cfg.scenario]
        logger.info(
            "Threshold optimization nested CV | config=%s | calibration=%s",
            cfg.key,
            CALIBRATION_METHOD,
        )

        estimator = build_calibration_estimator(
            config=cfg,
            calibration_method=CALIBRATION_METHOD,
            categorical_features=categorical_features,
            numeric_features=numeric_features,
            n_splits=n_splits,
            shuffle=shuffle,
            random_state=random_state,
            registry=active_registry,
        )

        res = evaluate_config_nested_thresholds(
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

        all_oof_frames.append(res["oof_df"])
        all_decision_frames.append(res["decision_df"])
        all_threshold_records.extend(res["threshold_records"])
        all_fold_rows.extend(res["fold_metric_rows"])
        all_summary_rows.extend(res["summary_rows"])

    summary_df = pd.DataFrame(all_summary_rows)
    fold_df = pd.DataFrame(all_fold_rows)
    oof_all_df = pd.concat(all_oof_frames, ignore_index=True)
    decision_all_df = pd.concat(all_decision_frames, ignore_index=True)
    threshold_df = pd.DataFrame(all_threshold_records)

    out_dir = Path(output_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    summary_csv_path = out_dir / "summary_metrics.csv"
    fold_csv_path = out_dir / "fold_metrics.csv"
    oof_csv_path = out_dir / "oof_predictions.csv"
    decision_csv_path = out_dir / "decision_predictions.csv"
    threshold_csv_path = out_dir / "threshold_selection.csv"
    comparison_png_path = out_dir / "decision_strategy_comparison.png"
    report_md_path = out_dir / "experiment_report.md"
    summary_json_path = out_dir / "experiment_summary.json"

    summary_df.to_csv(summary_csv_path, index=False)
    fold_df.to_csv(fold_csv_path, index=False)
    oof_all_df.to_csv(oof_csv_path, index=False)
    decision_all_df.to_csv(decision_csv_path, index=False)
    threshold_df.to_csv(threshold_csv_path, index=False)

    plot_decision_strategy_comparison(
        summary_df=summary_df,
        positive_rate=float(class_dist["positive_rate"]),
        output_path=comparison_png_path,
    )

    model_params = {
        name: active_registry.create_estimator(name, random_state=random_state).get_params()
        for name in ("gradient_boosting", "logistic_regression")
    }

    payload: dict[str, Any] = {
        "experiment_name": "threshold_optimization",
        "manifest_version": schema.version,
        "observation_date": schema.observation_date,
        "dataset_cutoff_date": schema.dataset_cutoff_date,
        "dataset_path": to_relative_path(dataset_file),
        "manifest_path": to_relative_path(manifest_path),
        "dataset_row_count": int(len(df)),
        "dataset_fingerprint": dataset_fingerprint,
        "target": target,
        "class_distribution": class_dist,
        "calibration_method": CALIBRATION_METHOD,
        "cv_config": {
            "outer_strategy": "StratifiedKFold",
            "threshold_inner_strategy": "StratifiedKFold",
            "calibration_inner_strategy": "StratifiedKFold",
            "n_splits": n_splits,
            "threshold_inner_n_splits": n_splits,
            "calibration_inner_n_splits": n_splits,
            "shuffle": shuffle,
            "random_state": random_state,
            "calibrated_classifier_ensemble": False,
            "calibrated_classifier_n_jobs": 1,
            "cross_val_predict_n_jobs": 1,
            "splits_fingerprint": splits_fingerprint,
            "fold_distributions": fold_distributions,
        },
        "configurations": [
            {
                "key": cfg.key,
                "label": cfg.label,
                "model": cfg.model_name,
                "scenario": cfg.scenario,
                "imbalance_method": cfg.imbalance_method,
                "calibration_method": CALIBRATION_METHOD,
            }
            for cfg in CALIBRATION_MODEL_CONFIGS
        ],
        "strategies": [
            {
                "key": s.key,
                "label": s.label,
                "kind": s.kind,
                "threshold": s.threshold,
                "capacity_fraction": s.capacity_fraction,
                "description": s.description,
            }
            for s in DECISION_STRATEGIES
        ],
        "model_parameters": model_params,
        "configuration_count": len(CALIBRATION_MODEL_CONFIGS),
        "strategy_count": len(DECISION_STRATEGIES),
        "outer_model_evaluation_count": len(CALIBRATION_MODEL_CONFIGS) * n_splits,
        "summary_row_count": len(summary_rows := all_summary_rows),
        "fold_metric_row_count": len(all_fold_rows),
        "oof_prediction_row_count": int(len(oof_all_df)),
        "decision_prediction_row_count": int(len(decision_all_df)),
        "threshold_selection_row_count": int(len(threshold_df)),
        "summary_metrics": summary_rows,
        "threshold_selection": all_threshold_records,
        "output_files": {
            "summary_metrics_csv": to_relative_path(summary_csv_path),
            "fold_metrics_csv": to_relative_path(fold_csv_path),
            "oof_predictions_csv": to_relative_path(oof_csv_path),
            "decision_predictions_csv": to_relative_path(decision_csv_path),
            "threshold_selection_csv": to_relative_path(threshold_csv_path),
            "decision_strategy_comparison_png": to_relative_path(comparison_png_path),
            "experiment_report_md": to_relative_path(report_md_path),
        },
    }

    report_md = _render_experiment_markdown(
        payload=payload,
        summary_df=summary_df,
        fold_df=fold_df,
        threshold_df=threshold_df,
    )
    report_md_path.write_text(report_md, encoding="utf-8")

    with open(summary_json_path, "w", encoding="utf-8") as f:
        json.dump(payload, f, indent=2, ensure_ascii=False, default=str)

    logger.info(
        "Threshold optimization experiment complete (%d configs x %d strategies = %d summary rows, %d fold rows). Outputs in %s",
        len(CALIBRATION_MODEL_CONFIGS),
        len(DECISION_STRATEGIES),
        len(summary_rows),
        len(all_fold_rows),
        to_relative_path(out_dir),
    )
    return payload


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Run nested decision threshold optimization CV experiment on target_churn_365d."
    )
    parser.add_argument("--dataset-path", type=Path, default=DEFAULT_DATASET_PATH)
    parser.add_argument("--manifest-path", type=Path, default=DEFAULT_MANIFEST_PATH)
    parser.add_argument("--output-dir", type=Path, default=DEFAULT_THRESHOLD_OPTIMIZATION_DIR)
    parser.add_argument("--target", type=str, default=PRIMARY_TARGET)
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> None:
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s [%(levelname)s] %(message)s",
        datefmt="%Y-%m-%d %H:%M:%S",
    )
    args = parse_args(argv)
    run_threshold_optimization_experiment(
        dataset_path=args.dataset_path,
        manifest_path=args.manifest_path,
        output_dir=args.output_dir,
        target=args.target,
    )


if __name__ == "__main__":
    main()
