"""
Probability Calibration Experiment Runner (`target_churn_365d`).

Evaluates probability calibration methods (`none`, `sigmoid`, `isotonic`) across
four selected model configurations in a strict nested cross-validation setup
without data leakage:
  - `baseline_gb_region_included`: Gradient Boosting (`region_included`, baseline)
  - `baseline_gb_region_excluded`: Gradient Boosting (`region_excluded`, baseline)
  - `balanced_gb_region_excluded`: Gradient Boosting (`region_excluded`, balanced_sample_weight)
  - `baseline_lr_region_excluded`: Logistic Regression (`region_excluded`, baseline)

Total: 4 configurations x 3 calibration methods = 12 conditions x 5 outer folds = 60 evaluations.
Outer CV: `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` via `generate_cv_splits()`.
Inner CV: `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` inside `CalibratedClassifierCV`
with `ensemble=False` and `n_jobs=1`.

No hyperparameter optimization, decision threshold optimization, or final model selection
is performed in this experiment. No full-cohort `.joblib` model artifacts are saved.
"""

from __future__ import annotations

import argparse
import json
import logging
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Sequence

import matplotlib

matplotlib.use("Agg")

import matplotlib.pyplot as plt
import numpy as np
import pandas as pd
from sklearn.base import BaseEstimator, ClassifierMixin, clone
from sklearn.calibration import CalibratedClassifierCV, calibration_curve
from sklearn.metrics import log_loss
from sklearn.model_selection import StratifiedKFold
from sklearn.utils.class_weight import compute_sample_weight
from sklearn.utils.metaestimators import available_if
from sklearn.utils.validation import check_is_fitted

from ml.src.evaluation.metrics import compute_binary_metrics, compute_class_distribution
from ml.src.models.cross_validation import generate_cv_splits, run_cross_validation
from ml.src.models.experiment_config import (
    DECISION_THRESHOLD,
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
from ml.src.models.temporal_feature_ablation import compute_splits_fingerprint
from ml.src.models.train import compute_dataset_fingerprint

logger = logging.getLogger(__name__)

EXPECTED_DATASET_FINGERPRINT = "06834bedfca4671bee5b1bcc02562cacdccc544117f99da945db77c41b8e9537"
EXPECTED_SPLITS_FINGERPRINT = "54bcf2c87e11fc001de1d5a7b986909c200e67b10fbd3812677c284dc3bac321"
EXPECTED_N_SAMPLES = 1242
EXPECTED_N_POSITIVE = 182

DEFAULT_PROBABILITY_CALIBRATION_DIR = DEFAULT_EXPERIMENTS_REPORTS_DIR / "probability_calibration"
RELIABILITY_N_BINS = 10

CALIBRATION_METRIC_ORDER: tuple[str, ...] = (
    "average_precision",
    "brier_score",
    "log_loss",
    "roc_auc",
    "recall",
    "precision",
    "f1",
)

PAIRED_COMPARISON_METRICS: tuple[str, ...] = (
    "average_precision",
    "brier_score",
    "log_loss",
    "roc_auc",
)

# True = higher is better, False = lower is better
CALIBRATION_METRIC_HIGHER_IS_BETTER: dict[str, bool] = {
    "average_precision": True,
    "brier_score": False,
    "log_loss": False,
    "roc_auc": True,
    "recall": True,
    "precision": True,
    "f1": True,
}


@dataclass(frozen=True)
class CalibrationModelConfig:
    """Configuration for one of the four base model setups."""

    key: str
    label: str
    model_name: str
    scenario: str
    imbalance_method: str


@dataclass(frozen=True)
class CalibrationMethodSpec:
    """Configuration for a probability calibration method."""

    key: str
    label: str
    description: str


CALIBRATION_MODEL_CONFIGS: tuple[CalibrationModelConfig, ...] = (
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
        key="balanced_gb_region_excluded",
        label="Balanced GB (region_excluded)",
        model_name="gradient_boosting",
        scenario=SCENARIO_REGION_EXCLUDED,
        imbalance_method="balanced_sample_weight",
    ),
    CalibrationModelConfig(
        key="baseline_lr_region_excluded",
        label="Baseline LR (region_excluded)",
        model_name="logistic_regression",
        scenario=SCENARIO_REGION_EXCLUDED,
        imbalance_method="baseline",
    ),
)

CALIBRATION_METHODS: tuple[CalibrationMethodSpec, ...] = (
    CalibrationMethodSpec(
        key="none",
        label="None (Uncalibrated)",
        description="Kalibrasyonsuz referans olasılık tahminleri.",
    ),
    CalibrationMethodSpec(
        key="sigmoid",
        label="Sigmoid (Platt Scaling)",
        description=(
            "5-fold inner StratifiedKFold OOF tahminleri üzerinden parametrik "
            "lojistik (Platt) kalibrasyonu (`ensemble=False`)."
        ),
    ),
    CalibrationMethodSpec(
        key="isotonic",
        label="Isotonic Calibration",
        description=(
            "5-fold inner StratifiedKFold OOF tahminleri üzerinden non-parametrik "
            "izotonik regresyon kalibrasyonu (`ensemble=False`)."
        ),
    ),
)


def _estimator_has(attr: str):
    """Predicate for `available_if` delegating attribute checks to wrapped estimator."""

    def check(self: BalancedSampleWeightClassifier) -> bool:
        if hasattr(self, "estimator_"):
            return hasattr(self.estimator_, attr)
        return hasattr(self.estimator, attr)

    return check


class BalancedSampleWeightClassifier(ClassifierMixin, BaseEstimator):
    """
    Scikit-learn compatible classifier wrapper that computes balanced sample weights
    strictly from the `y` labels passed to each `fit(X, y)` call.

    Designed for nested cross-validation (`CalibratedClassifierCV`) so every inner
    and outer training fold computes `compute_sample_weight("balanced", y=y)`
    exclusively from its own training labels without leaking outer fold weights.
    """

    def __init__(self, estimator: BaseEstimator) -> None:
        self.estimator = estimator

    def fit(self, X: Any, y: Any) -> BalancedSampleWeightClassifier:
        """Clone base estimator and fit with fold-local balanced sample weights."""
        y_arr = np.asarray(y)
        sample_weight = compute_sample_weight(class_weight="balanced", y=y_arr)
        fitted = clone(self.estimator)
        fitted.fit(X, y_arr, classifier__sample_weight=sample_weight)
        self.estimator_ = fitted
        self.classes_ = fitted.classes_
        return self

    def predict(self, X: Any) -> np.ndarray:
        """Delegate class predictions to the fitted base estimator."""
        check_is_fitted(self, "estimator_")
        return self.estimator_.predict(X)

    def predict_proba(self, X: Any) -> np.ndarray:
        """Delegate class probability predictions to the fitted base estimator."""
        check_is_fitted(self, "estimator_")
        return self.estimator_.predict_proba(X)

    @available_if(_estimator_has("decision_function"))
    def decision_function(self, X: Any) -> np.ndarray:
        """Delegate decision function scores when supported by the base estimator."""
        check_is_fitted(self, "estimator_")
        return self.estimator_.decision_function(X)


def build_calibration_estimator(
    config: CalibrationModelConfig,
    calibration_method: str,
    categorical_features: Sequence[str],
    numeric_features: Sequence[str],
    n_splits: int = DEFAULT_CV_SPLITS,
    shuffle: bool = True,
    random_state: int = RANDOM_STATE,
    registry: ModelRegistry | None = None,
) -> Any:
    """
    Construct the outer-CV estimator for a `(config, calibration_method)` pair.

    - Wraps the preprocessing + classifier pipeline with `BalancedSampleWeightClassifier`
      when `config.imbalance_method == "balanced_sample_weight"`.
    - Wraps with `CalibratedClassifierCV(..., ensemble=False, n_jobs=1)` using an
      inner `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` when
      `calibration_method` is `"sigmoid"` or `"isotonic"`.
    """
    active_registry = registry or get_default_registry()
    base_pipeline = active_registry.create_pipeline(
        name=config.model_name,
        categorical_features=categorical_features,
        numeric_features=numeric_features,
        random_state=random_state,
    )

    if config.imbalance_method == "balanced_sample_weight":
        base_estimator: Any = BalancedSampleWeightClassifier(estimator=base_pipeline)
    elif config.imbalance_method == "baseline":
        base_estimator = base_pipeline
    else:
        raise ValueError(f"Unsupported imbalance_method: '{config.imbalance_method}'.")

    if calibration_method == "none":
        return base_estimator

    if calibration_method not in ("sigmoid", "isotonic"):
        raise ValueError(
            f"Unsupported calibration_method '{calibration_method}'. "
            "Expected 'none', 'sigmoid', or 'isotonic'."
        )

    inner_cv = StratifiedKFold(
        n_splits=n_splits,
        shuffle=shuffle,
        random_state=random_state if shuffle else None,
    )
    return CalibratedClassifierCV(
        estimator=base_estimator,
        method=calibration_method,
        cv=inner_cv,
        ensemble=False,
        n_jobs=1,
    )


def _compute_metrics_with_log_loss(
    y_true: Sequence[Any] | np.ndarray | pd.Series,
    y_prob: Sequence[float] | np.ndarray | pd.Series,
    threshold: float = DECISION_THRESHOLD,
) -> dict[str, float]:
    """Compute centralized binary metrics plus `sklearn.metrics.log_loss`."""
    metrics = compute_binary_metrics(y_true=y_true, y_prob=y_prob, threshold=threshold)
    metrics["log_loss"] = float(log_loss(np.asarray(y_true, dtype=int), np.asarray(y_prob, dtype=float), labels=[0, 1]))
    return metrics


def _summarize_calibration_fold_metrics(
    fold_metrics: Sequence[dict[str, Any]],
) -> dict[str, dict[str, float]]:
    """Compute Mean, Std (ddof=1), Min, Max across folds for all calibration metrics."""
    summary: dict[str, dict[str, float]] = {}
    for metric in CALIBRATION_METRIC_ORDER:
        values = np.array([float(fm[metric]) for fm in fold_metrics], dtype=float)
        valid = values[~np.isnan(values)]
        if len(valid) == 0:
            summary[metric] = {"mean": float("nan"), "std": float("nan"), "min": float("nan"), "max": float("nan")}
        else:
            ddof = 1 if len(valid) > 1 else 0
            summary[metric] = {
                "mean": float(np.mean(valid)),
                "std": float(np.std(valid, ddof=ddof)),
                "min": float(np.min(valid)),
                "max": float(np.max(valid)),
            }
    return summary


def build_paired_calibration_comparisons(
    fold_df: pd.DataFrame,
    baseline_calibration: str = "none",
) -> tuple[pd.DataFrame, pd.DataFrame]:
    """
    Compute exact per-fold paired differences (`method - none`) on matching
    `(config_key, fold)` for `sigmoid` and `isotonic`.
    """
    base = fold_df[fold_df["calibration_method"] == baseline_calibration].set_index(
        ["config_key", "fold"]
    )
    paired_rows: list[dict[str, Any]] = []

    for cal in CALIBRATION_METHODS:
        if cal.key == baseline_calibration:
            continue
        comp = fold_df[fold_df["calibration_method"] == cal.key].set_index(
            ["config_key", "fold"]
        )
        for idx, row in comp.iterrows():
            config_key, fold = idx
            base_row = base.loc[idx]
            paired_row: dict[str, Any] = {
                "config_key": config_key,
                "config_label": row["config_label"],
                "model": row["model"],
                "scenario": row["scenario"],
                "imbalance_method": row["imbalance_method"],
                "calibration_method": cal.key,
                "calibration_label": cal.label,
                "baseline_calibration": baseline_calibration,
                "fold": int(fold),
            }
            for metric in PAIRED_COMPARISON_METRICS:
                val = float(row[metric])
                b_val = float(base_row[metric])
                paired_row[f"{metric}_calibrated"] = val
                paired_row[f"{metric}_uncalibrated"] = b_val
                paired_row[f"{metric}_diff"] = val - b_val
            paired_rows.append(paired_row)

    paired_df = pd.DataFrame(paired_rows)
    summary_rows: list[dict[str, Any]] = []

    if not paired_df.empty:
        grouped = paired_df.groupby(
            [
                "config_key",
                "config_label",
                "model",
                "scenario",
                "imbalance_method",
                "calibration_method",
                "calibration_label",
            ],
            sort=False,
        )
        for (
            config_key,
            config_label,
            model,
            scenario,
            imbalance_method,
            cal_key,
            cal_label,
        ), grp in grouped:
            row_summary: dict[str, Any] = {
                "config_key": config_key,
                "config_label": config_label,
                "model": model,
                "scenario": scenario,
                "imbalance_method": imbalance_method,
                "calibration_method": cal_key,
                "calibration_label": cal_label,
                "n_folds": int(len(grp)),
            }
            for metric in PAIRED_COMPARISON_METRICS:
                diffs = grp[f"{metric}_diff"].to_numpy(dtype=float)
                higher_is_better = CALIBRATION_METRIC_HIGHER_IS_BETTER[metric]
                improved = int(np.sum(diffs > 0.0)) if higher_is_better else int(np.sum(diffs < 0.0))
                worsened = int(np.sum(diffs < 0.0)) if higher_is_better else int(np.sum(diffs > 0.0))
                tied = int(np.sum(diffs == 0.0))

                row_summary[f"{metric}_diff_mean"] = float(np.mean(diffs))
                row_summary[f"{metric}_diff_std"] = (
                    float(np.std(diffs, ddof=1)) if len(diffs) > 1 else 0.0
                )
                row_summary[f"{metric}_diff_min"] = float(np.min(diffs))
                row_summary[f"{metric}_diff_max"] = float(np.max(diffs))
                row_summary[f"{metric}_improved_folds"] = improved
                row_summary[f"{metric}_worsened_folds"] = worsened
                row_summary[f"{metric}_tied_folds"] = tied
            summary_rows.append(row_summary)

    paired_summary_df = pd.DataFrame(summary_rows)
    return paired_df, paired_summary_df


def build_reliability_bins(
    oof_all_df: pd.DataFrame,
    n_bins: int = RELIABILITY_N_BINS,
) -> pd.DataFrame:
    """
    Compute 10-quantile reliability curve bin statistics from outer CV OOF
    predictions (used strictly for evaluation and visualization).
    """
    rows: list[dict[str, Any]] = []
    for config in CALIBRATION_MODEL_CONFIGS:
        for cal in CALIBRATION_METHODS:
            sub = oof_all_df[
                (oof_all_df["config_key"] == config.key)
                & (oof_all_df["calibration_method"] == cal.key)
            ]
            if sub.empty:
                continue
            y_true = sub["y_true"].to_numpy(dtype=int)
            y_prob = sub["y_probability"].to_numpy(dtype=float)
            prob_true, prob_pred = calibration_curve(
                y_true,
                y_prob,
                n_bins=n_bins,
                strategy="quantile",
            )
            for bin_idx, (p_pred, p_true) in enumerate(zip(prob_pred, prob_true)):
                rows.append(
                    {
                        "config_key": config.key,
                        "config_label": config.label,
                        "model": config.model_name,
                        "scenario": config.scenario,
                        "imbalance_method": config.imbalance_method,
                        "calibration_method": cal.key,
                        "calibration_label": cal.label,
                        "bin_index": int(bin_idx),
                        "prob_pred": float(p_pred),
                        "prob_true": float(p_true),
                    }
                )
    return pd.DataFrame(rows)


def plot_reliability_diagrams(
    reliability_df: pd.DataFrame,
    summary_df: pd.DataFrame,
    output_path: Path,
) -> Path:
    """
    Render a 2x2 reliability diagram figure comparing `none`, `sigmoid`, and
    `isotonic` across the four model configurations using 10 quantile bins.
    """
    out_path = Path(output_path)
    out_path.parent.mkdir(parents=True, exist_ok=True)

    fig, axes = plt.subplots(2, 2, figsize=(13, 10), sharex=True, sharey=True)
    axes_flat = axes.ravel()

    style_map = {
        "none": {"color": "#4C566A", "linestyle": "-", "marker": "o", "label": "None"},
        "sigmoid": {"color": "#2E86AB", "linestyle": "--", "marker": "s", "label": "Sigmoid"},
        "isotonic": {"color": "#D95F02", "linestyle": "-.", "marker": "^", "label": "Isotonic"},
    }

    for ax, config in zip(axes_flat, CALIBRATION_MODEL_CONFIGS):
        ax.plot(
            [0.0, 1.0],
            [0.0, 1.0],
            linestyle=":",
            color="black",
            linewidth=1.2,
            label="Perfect calibration",
        )
        for cal in CALIBRATION_METHODS:
            sub = reliability_df[
                (reliability_df["config_key"] == config.key)
                & (reliability_df["calibration_method"] == cal.key)
            ].sort_values("bin_index")
            if sub.empty:
                continue
            metric_row = summary_df[
                (summary_df["config_key"] == config.key)
                & (summary_df["calibration_method"] == cal.key)
            ]
            brier_oof = float(metric_row["brier_score_oof"].iloc[0]) if not metric_row.empty else float("nan")
            st = style_map[cal.key]
            ax.plot(
                sub["prob_pred"].to_numpy(dtype=float),
                sub["prob_true"].to_numpy(dtype=float),
                color=st["color"],
                linestyle=st["linestyle"],
                marker=st["marker"],
                markersize=5,
                linewidth=1.8,
                label=f"{st['label']} (Brier={brier_oof:.4f})",
            )

        ax.set_title(config.label, fontsize=11, fontweight="bold")
        ax.set_xlim(0.0, 1.0)
        ax.set_ylim(0.0, 1.0)
        ax.grid(True, linestyle=":", alpha=0.5)
        ax.legend(loc="upper left", fontsize=8.5)

    for ax in axes[1, :]:
        ax.set_xlabel("Mean Predicted Probability (10 Quantile Bins)")
    for ax in axes[:, 0]:
        ax.set_ylabel("Fraction of Positives")

    fig.suptitle(
        "Reliability Diagrams (Outer 5-Fold OOF Predictions — 10 Quantile Bins)",
        fontsize=13,
        fontweight="bold",
        y=0.98,
    )
    fig.tight_layout(rect=[0.0, 0.0, 1.0, 0.96])
    fig.savefig(out_path, dpi=150)
    plt.close(fig)
    return out_path


def _render_experiment_markdown(
    payload: dict[str, Any],
    summary_df: pd.DataFrame,
    paired_summary_df: pd.DataFrame,
) -> str:
    """Render the Turkish Markdown report for the probability calibration experiment."""
    dist = payload["class_distribution"]
    cv_cfg = payload["cv_config"]
    lines: list[str] = [
        "# Olasılık Kalibrasyonu (Probability Calibration) Deney Raporu",
        "",
        "## 1. Deneyin Amacı ve Kapsamı",
        "",
        f"- **Hedef Değişken**: `{payload['target']}`",
        f"- **Veri Seti**: `{payload['dataset_path']}` (Manifest Sürümü: `{payload['manifest_version']}`)",
        f"- **Veri Seti Parmak İzi (SHA-256)**: `{payload['dataset_fingerprint']}`",
        f"- **Toplam Gözlem**: **{dist['n_samples']:,}** | **Pozitif (Churn = 1)**: **{dist['n_positive']:,}** (%{dist['positive_rate_pct']:.2f}) | **Negatif**: **{dist['n_negative']:,}**",
        f"- **Dış CV**: `StratifiedKFold(n_splits={cv_cfg['n_splits']}, shuffle={cv_cfg['shuffle']}, random_state={cv_cfg['random_state']})`",
        f"- **Dış CV Split Parmak İzi**: `{cv_cfg['splits_fingerprint']}`",
        f"- **İç CV (Kalibrasyon)**: `StratifiedKFold(n_splits={cv_cfg['inner_n_splits']}, shuffle={cv_cfg['shuffle']}, random_state={cv_cfg['random_state']})` (`CalibratedClassifierCV(..., ensemble=False, n_jobs=1)`)",
        f"- **Karar Eşiği**: `{cv_cfg['decision_threshold']}` (optimize edilmemiştir; Recall, Precision ve F1 için sabit eşik)",
        f"- **Deney Yapısı**: `4` temel model konfigürasyonu × `3` kalibrasyon yöntemi = **`{payload['condition_count']}` koşul** × `5` dış fold = **`{payload['fold_evaluation_count']}` dış fold değerlendirmesi**",
        "",
        "> [!NOTE]",
        "> **Metodolojik Not (`Mean ± Std`)**: Tablolardaki `Mean ± Std` ifadeleri 5 dış CV fold'u üzerindeki ortalama ve standart sapmayı göstermektedir. Bu değerler güven aralığı veya istatistiksel anlamlılık testi değildir. Tüm 12 koşul aynı dış fold bölünmeleri üzerinde çalıştırılmış ve karar eşiği `0.5` olarak sabit tutulmuştur.",
        "",
        "---",
        "",
        "## 2. Nested Kalibrasyon ve Sızıntı Koruması",
        "",
        "- Her dış CV fold'unda yalnızca outer training fold verisi (`X_train`, `y_train`) model ve kalibratör eğitimine girer; outer validation fold (`X_val`, `y_val`) hiçbir şekilde model eğitimi, kalibratör eğitimi, kalibrasyon parametresi seçimi veya ön işleme (`SimpleImputer`, `OneHotEncoder`, `StandardScaler`) fit işlemleri için kullanılmaz.",
        "- `CalibratedClassifierCV(..., cv=StratifiedKFold(5, shuffle=True, random_state=42), ensemble=False, n_jobs=1)` kullanılarak iç CV OOF tahminleri birleştirilip tek bir kalibratör eğitilir ve ardından temel estimator outer training fold'un tamamında fit edilir.",
        "- `balanced_gb_region_excluded` konfigürasyonunda `BalancedSampleWeightClassifier` wrapper'ı kullanılarak her iç ve dış `fit(X, y)` çağrısında örnek ağırlıkları (`compute_sample_weight('balanced', y=y)`) yalnızca o çağrıya verilen eğitim etiketlerinden hesaplanır.",
        "- `FrozenEstimator` kullanılmamıştır; kalibratör hiçbir zaman outer validation tahminleri üzerinden manuel olarak eğitilmemiştir.",
        "",
        "---",
        "",
        "## 3. Koşul Bazında Sonuçlar (5-Fold Mean ± Std ve Birleştirilmiş OOF)",
        "",
        "| Konfigürasyon | Kalibrasyon | AP (Mean ± Std) | Brier (Mean ± Std) | Log Loss (Mean ± Std) | ROC-AUC (Mean ± Std) | Recall (@0.5) | Precision (@0.5) | F1 (@0.5) | Brier (OOF) | Log Loss (OOF) |",
        "|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|",
    ]

    for _, r in summary_df.iterrows():
        lines.append(
            f"| `{r['config_key']}` | `{r['calibration_method']}` | "
            f"{r['average_precision_mean']:.4f} ± {r['average_precision_std']:.4f} | "
            f"{r['brier_score_mean']:.4f} ± {r['brier_score_std']:.4f} | "
            f"{r['log_loss_mean']:.4f} ± {r['log_loss_std']:.4f} | "
            f"{r['roc_auc_mean']:.4f} ± {r['roc_auc_std']:.4f} | "
            f"{r['recall_mean']:.4f} | {r['precision_mean']:.4f} | {r['f1_mean']:.4f} | "
            f"{r['brier_score_oof']:.4f} | {r['log_loss_oof']:.4f} |"
        )

    lines.extend(
        [
            "",
            "---",
            "",
            "## 4. Kalibrasyonsuz Referansa Göre Paired Fold Karşılaştırmaları (`Kalibre - None`)",
            "",
            "*(Not: Brier Score ve Log Loss için **negatif** fark iyileşmedir. AP ve ROC-AUC için **pozitif** fark iyileşmedir. Fold sayıları `iyileşen / kötüleşen / eşit` biçiminde raporlanmıştır.)*",
            "",
            "| Konfigürasyon | Kalibrasyon | AP Farkı (Mean ± Std) | AP (İ/K/E) | Brier Farkı (Mean ± Std) | Brier (İ/K/E) | Log Loss Farkı (Mean ± Std) | Log Loss (İ/K/E) | ROC-AUC Farkı (Mean ± Std) | ROC-AUC (İ/K/E) |",
            "|---|---|---:|:---:|---:|:---:|---:|:---:|---:|:---:|",
        ]
    )

    for _, r in paired_summary_df.iterrows():
        ap_ike = f"{int(r['average_precision_improved_folds'])}/{int(r['average_precision_worsened_folds'])}/{int(r['average_precision_tied_folds'])}"
        br_ike = f"{int(r['brier_score_improved_folds'])}/{int(r['brier_score_worsened_folds'])}/{int(r['brier_score_tied_folds'])}"
        ll_ike = f"{int(r['log_loss_improved_folds'])}/{int(r['log_loss_worsened_folds'])}/{int(r['log_loss_tied_folds'])}"
        auc_ike = f"{int(r['roc_auc_improved_folds'])}/{int(r['roc_auc_worsened_folds'])}/{int(r['roc_auc_tied_folds'])}"
        lines.append(
            f"| `{r['config_key']}` | `{r['calibration_method']}` | "
            f"{r['average_precision_diff_mean']:+.4f} ± {r['average_precision_diff_std']:.4f} | {ap_ike} | "
            f"{r['brier_score_diff_mean']:+.4f} ± {r['brier_score_diff_std']:.4f} | {br_ike} | "
            f"{r['log_loss_diff_mean']:+.4f} ± {r['log_loss_diff_std']:.4f} | {ll_ike} | "
            f"{r['roc_auc_diff_mean']:+.4f} ± {r['roc_auc_diff_std']:.4f} | {auc_ike} |"
        )

    lines.extend(
        [
            "",
            "---",
            "",
            "## 5. Reliability Diagram",
            "",
            "Dış CV OOF tahminlerinden 10 quantile bin kullanılarak oluşturulan 2x2 güvenilirlik diyagramı `reliability_diagram.png` dosyasına kaydedilmiştir; bin değerleri `reliability_bins.csv` içindedir.",
            "",
            "---",
            "",
            "## 6. Metodolojik Sınırlılıklar",
            "",
            "1. **Isotonic Calibration ve Overfit Riski**: Isotonic regression non-parametrik ve esnek bir kalibrasyon yöntemi olduğundan, 1.242 gözlemli (outer training fold başına ~993–994 gözlem, ~145–146 pozitif örnek) sınırlı veri üzerinde aşırı uyum (overfitting) eğilimi gösterebilir. Sonuçlar parametrik Sigmoid (Platt scaling) ile karşılaştırılırken bu husus dikkate alınmalıdır.",
            "2. **5-Fold Örneklem Büyüklüğü**: 5 fold üzerindeki `Mean ± Std` ve paired fold farkları güven aralığı veya istatistiksel anlamlılık (p-value) kanıtı sağlamaz.",
            "3. **Sabit Karar Eşiği ve Kapsam**: Karar eşiği `0.5` olarak sabit tutulmuştur; bu aşamada nihai model seçimi, hiperparametre optimizasyonu veya karar eşiği optimizasyonu yapılmamıştır.",
        ]
    )
    return "\n".join(lines)


def run_probability_calibration_experiment(
    dataset_path: Path = DEFAULT_DATASET_PATH,
    manifest_path: Path = DEFAULT_MANIFEST_PATH,
    output_dir: Path = DEFAULT_PROBABILITY_CALIBRATION_DIR,
    target: str = PRIMARY_TARGET,
    n_splits: int = DEFAULT_CV_SPLITS,
    shuffle: bool = True,
    random_state: int = RANDOM_STATE,
    decision_threshold: float = DECISION_THRESHOLD,
    registry: ModelRegistry | None = None,
    verify_expected_fingerprints: bool = True,
) -> dict[str, Any]:
    """
    Execute the 12-condition nested probability calibration CV experiment and write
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
    y = df[target]
    class_dist = compute_class_distribution(y)

    shared_splits = generate_cv_splits(
        y=y,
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
        if class_dist["n_samples"] != EXPECTED_N_SAMPLES or class_dist["n_positive"] != EXPECTED_N_POSITIVE:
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

    # Cache scenario feature matrices to keep feature preparation consistent and fast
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

    summary_rows: list[dict[str, Any]] = []
    fold_rows: list[dict[str, Any]] = []
    oof_frames: list[pd.DataFrame] = []
    fold_distributions: list[dict[str, Any]] | None = None

    for cfg in CALIBRATION_MODEL_CONFIGS:
        X, categorical_features, numeric_features = scenario_features_cache[cfg.scenario]

        for cal in CALIBRATION_METHODS:
            logger.info(
                "Probability calibration CV | config=%s | calibration=%s",
                cfg.key,
                cal.key,
            )

            estimator = build_calibration_estimator(
                config=cfg,
                calibration_method=cal.key,
                categorical_features=categorical_features,
                numeric_features=numeric_features,
                n_splits=n_splits,
                shuffle=shuffle,
                random_state=random_state,
                registry=active_registry,
            )

            cv_res = run_cross_validation(
                pipeline=estimator,
                X=X,
                y=y,
                metadata_df=metadata_df,
                scenario=cfg.scenario,
                target=target,
                model_name=cfg.model_name,
                splits=shared_splits,
                n_splits=n_splits,
                shuffle=shuffle,
                random_state=random_state,
                decision_threshold=decision_threshold,
                fit_params_factory=None,
            )

            if fold_distributions is None:
                fold_distributions = cv_res.fold_distributions

            oof_df = cv_res.oof_predictions.copy()
            # Augment fold_metrics and oof_metrics with sklearn.metrics.log_loss
            fold_metrics_full: list[dict[str, Any]] = []
            for fm in cv_res.fold_metrics:
                fold_idx = int(fm["fold"])
                fold_mask = oof_df["fold"] == fold_idx
                fold_ll = float(
                    log_loss(
                        oof_df.loc[fold_mask, "y_true"].to_numpy(dtype=int),
                        oof_df.loc[fold_mask, "y_probability"].to_numpy(dtype=float),
                        labels=[0, 1],
                    )
                )
                fm_full = {**fm, "log_loss": fold_ll}
                fold_metrics_full.append(fm_full)

                fold_row: dict[str, Any] = {
                    "config_key": cfg.key,
                    "config_label": cfg.label,
                    "model": cfg.model_name,
                    "scenario": cfg.scenario,
                    "imbalance_method": cfg.imbalance_method,
                    "calibration_method": cal.key,
                    "calibration_label": cal.label,
                    "fold": fold_idx,
                }
                for metric in CALIBRATION_METRIC_ORDER:
                    fold_row[metric] = float(fm_full[metric])
                fold_rows.append(fold_row)

            fold_summary = _summarize_calibration_fold_metrics(fold_metrics_full)
            oof_metrics_full = _compute_metrics_with_log_loss(
                y_true=oof_df["y_true"],
                y_prob=oof_df["y_probability"],
                threshold=decision_threshold,
            )

            summary_row: dict[str, Any] = {
                "config_key": cfg.key,
                "config_label": cfg.label,
                "model": cfg.model_name,
                "scenario": cfg.scenario,
                "imbalance_method": cfg.imbalance_method,
                "calibration_method": cal.key,
                "calibration_label": cal.label,
                "target": target,
                "n_samples": class_dist["n_samples"],
                "n_positive": class_dist["n_positive"],
                "positive_rate_pct": class_dist["positive_rate_pct"],
                "decision_threshold": decision_threshold,
                "threshold_optimized": False,
            }
            for metric in CALIBRATION_METRIC_ORDER:
                summary_row[f"{metric}_mean"] = fold_summary[metric]["mean"]
                summary_row[f"{metric}_std"] = fold_summary[metric]["std"]
                summary_row[f"{metric}_oof"] = oof_metrics_full[metric]
            summary_rows.append(summary_row)

            oof_df.insert(0, "calibration_method", cal.key)
            oof_df.insert(0, "imbalance_method", cfg.imbalance_method)
            oof_df.insert(0, "scenario", cfg.scenario)
            oof_df.insert(0, "config_key", cfg.key)
            oof_frames.append(oof_df)

    summary_df = pd.DataFrame(summary_rows)
    fold_df = pd.DataFrame(fold_rows)
    oof_all_df = pd.concat(oof_frames, ignore_index=True)
    paired_df, paired_summary_df = build_paired_calibration_comparisons(fold_df)
    reliability_df = build_reliability_bins(oof_all_df, n_bins=RELIABILITY_N_BINS)

    out_dir = Path(output_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    summary_csv_path = out_dir / "summary_metrics.csv"
    fold_csv_path = out_dir / "fold_metrics.csv"
    oof_csv_path = out_dir / "oof_predictions.csv"
    paired_csv_path = out_dir / "paired_fold_comparisons.csv"
    paired_summary_csv_path = out_dir / "paired_summary.csv"
    reliability_csv_path = out_dir / "reliability_bins.csv"
    reliability_png_path = out_dir / "reliability_diagram.png"
    report_md_path = out_dir / "experiment_report.md"
    summary_json_path = out_dir / "experiment_summary.json"

    summary_df.to_csv(summary_csv_path, index=False)
    fold_df.to_csv(fold_csv_path, index=False)
    oof_all_df.to_csv(oof_csv_path, index=False)
    paired_df.to_csv(paired_csv_path, index=False)
    paired_summary_df.to_csv(paired_summary_csv_path, index=False)
    reliability_df.to_csv(reliability_csv_path, index=False)
    plot_reliability_diagrams(
        reliability_df=reliability_df,
        summary_df=summary_df,
        output_path=reliability_png_path,
    )

    model_params = {
        name: active_registry.create_estimator(name, random_state=random_state).get_params()
        for name in ("gradient_boosting", "logistic_regression")
    }

    payload: dict[str, Any] = {
        "experiment_name": "probability_calibration",
        "manifest_version": schema.version,
        "observation_date": schema.observation_date,
        "dataset_cutoff_date": schema.dataset_cutoff_date,
        "dataset_path": to_relative_path(dataset_file),
        "manifest_path": to_relative_path(manifest_path),
        "dataset_row_count": int(len(df)),
        "dataset_fingerprint": dataset_fingerprint,
        "target": target,
        "class_distribution": class_dist,
        "cv_config": {
            "outer_strategy": "StratifiedKFold",
            "inner_strategy": "StratifiedKFold",
            "n_splits": n_splits,
            "inner_n_splits": n_splits,
            "shuffle": shuffle,
            "random_state": random_state,
            "calibrated_classifier_ensemble": False,
            "calibrated_classifier_n_jobs": 1,
            "decision_threshold": decision_threshold,
            "threshold_optimized": False,
            "splits_fingerprint": splits_fingerprint,
            "fold_distributions": fold_distributions or [],
        },
        "configurations": [
            {
                "key": cfg.key,
                "label": cfg.label,
                "model": cfg.model_name,
                "scenario": cfg.scenario,
                "imbalance_method": cfg.imbalance_method,
            }
            for cfg in CALIBRATION_MODEL_CONFIGS
        ],
        "calibration_methods": [
            {
                "key": cal.key,
                "label": cal.label,
                "description": cal.description,
            }
            for cal in CALIBRATION_METHODS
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
            "reliability_bins_csv": to_relative_path(reliability_csv_path),
            "reliability_diagram_png": to_relative_path(reliability_png_path),
            "experiment_report_md": to_relative_path(report_md_path),
        },
    }

    report_md = _render_experiment_markdown(payload, summary_df, paired_summary_df)
    report_md_path.write_text(report_md, encoding="utf-8")

    with open(summary_json_path, "w", encoding="utf-8") as f:
        json.dump(payload, f, indent=2, ensure_ascii=False, default=str)

    logger.info(
        "Probability calibration experiment complete (%d conditions, %d fold evaluations). Outputs in %s",
        len(summary_rows),
        len(fold_rows),
        to_relative_path(out_dir),
    )
    return payload


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Run nested probability calibration CV experiment on target_churn_365d."
    )
    parser.add_argument("--dataset-path", type=Path, default=DEFAULT_DATASET_PATH)
    parser.add_argument("--manifest-path", type=Path, default=DEFAULT_MANIFEST_PATH)
    parser.add_argument("--output-dir", type=Path, default=DEFAULT_PROBABILITY_CALIBRATION_DIR)
    parser.add_argument("--target", type=str, default=PRIMARY_TARGET)
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> None:
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s [%(levelname)s] %(message)s",
        datefmt="%Y-%m-%d %H:%M:%S",
    )
    args = parse_args(argv)
    run_probability_calibration_experiment(
        dataset_path=args.dataset_path,
        manifest_path=args.manifest_path,
        output_dir=args.output_dir,
        target=args.target,
    )


if __name__ == "__main__":
    main()
