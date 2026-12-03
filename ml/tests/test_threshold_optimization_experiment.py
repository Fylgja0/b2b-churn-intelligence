"""
Unit Tests for Decision Threshold Optimization Experiment (`threshold_optimization_experiment.py`).

Verifies:
1. Accuracy of `select_f1_optimal_threshold` (including boundary probabilities 0.0 and 1.0).
2. Deterministic threshold selection on identical inputs.
3. Higher-threshold tie-breaking when multiple thresholds achieve identical best F1.
4. Top-K selection produces exact `max(1, floor(n_samples * capacity_fraction))` count.
5. Deterministic Top-K tie-breaking on equal probabilities via stable row order.
6. Top-K customer selection is completely independent of `y_true` labels.
7. Decision metrics consistency with confusion matrix (class order `[0, 1]`),
   specificity, balanced accuracy, precision lift, and zero-division safety.
8. Sigmoid calibration estimator configuration (`method="sigmoid"`, `ensemble=False`,
   `n_jobs=1`, 5-fold `StratifiedKFold(shuffle=True, random_state=42)`).
9. Sentinel / leakage test proving outer validation rows and labels never enter
   threshold selection, inner CV, calibrator training, or outer model fitting.
10. Dataset and split fingerprint mismatch raises explicit `ValueError`.
11. End-to-end execution outputs, dynamic row counts, OOF coverage & uniqueness,
    probability metric invariance across strategies, finite `[0, 1]` probabilities,
    and absence of `.joblib` artifacts.
12. Source modeling dataset and `feature_manifest.json` remain byte-identical.
"""

from __future__ import annotations

import math
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
import pytest
from sklearn.base import BaseEstimator, ClassifierMixin
from sklearn.calibration import CalibratedClassifierCV
from sklearn.metrics import balanced_accuracy_score, confusion_matrix, f1_score, precision_score, recall_score
from sklearn.model_selection import StratifiedKFold

from ml.src.models.cross_validation import generate_cv_splits
from ml.src.models.experiment_config import (
    DEFAULT_DATASET_PATH,
    DEFAULT_MANIFEST_PATH,
    PRIMARY_TARGET,
    load_feature_schema,
    resolve_scenario_features,
)
from ml.src.models.probability_calibration_experiment import (
    CALIBRATION_MODEL_CONFIGS,
    build_calibration_estimator,
)
from ml.src.models.threshold_optimization_experiment import (
    CALIBRATION_METHOD,
    DECISION_STRATEGIES,
    apply_threshold_predictions,
    compute_decision_metrics,
    evaluate_config_nested_thresholds,
    run_threshold_optimization_experiment,
    select_f1_optimal_threshold,
    select_top_k_predictions,
)
from ml.tests.test_class_imbalance_experiment import make_imbalanced_synthetic_df


def test_select_f1_optimal_threshold_accuracy_and_boundaries() -> None:
    """Requirement 1: Exact F1 maximization including 0.0 and 1.0 boundary probabilities."""
    y_true = np.array([0, 0, 1, 0, 1, 1])
    y_prob = np.array([0.1, 0.2, 0.4, 0.5, 0.8, 0.9])

    # Candidate thresholds:
    # 0.9 -> pred [0,0,0,0,0,1] tp=1, fp=0, fn=2 -> F1=0.5
    # 0.8 -> pred [0,0,0,0,1,1] tp=2, fp=0, fn=1 -> F1=0.8
    # 0.5 -> pred [0,0,0,1,1,1] tp=2, fp=1, fn=1 -> F1=2/3
    # 0.4 -> pred [0,0,1,1,1,1] tp=3, fp=1, fn=0 -> F1=6/7 (~0.8571)
    threshold, best_f1 = select_f1_optimal_threshold(y_true, y_prob)
    assert np.isclose(threshold, 0.4)
    assert np.isclose(best_f1, 6.0 / 7.0)

    # Boundary 1.0
    t_one, f1_one = select_f1_optimal_threshold([0, 0, 1], [0.0, 0.0, 1.0])
    assert np.isclose(t_one, 1.0)
    assert np.isclose(f1_one, 1.0)
    assert apply_threshold_predictions([0.0, 0.0, 1.0], t_one).tolist() == [0, 0, 1]

    # Boundary 0.0
    t_zero, f1_zero = select_f1_optimal_threshold([1, 1], [0.0, 0.0])
    assert np.isclose(t_zero, 0.0)
    assert np.isclose(f1_zero, 1.0)
    assert apply_threshold_predictions([0.0, 0.0], t_zero).tolist() == [1, 1]


def test_select_f1_optimal_threshold_is_deterministic() -> None:
    """Requirement 2: Identical inputs always produce identical threshold and F1."""
    rng = np.random.default_rng(123)
    y_true = (rng.random(200) < 0.15).astype(int)
    y_prob = rng.uniform(0.0, 1.0, size=200)

    first = select_f1_optimal_threshold(y_true, y_prob)
    for _ in range(5):
        assert select_f1_optimal_threshold(y_true, y_prob) == first


def test_select_f1_optimal_threshold_tie_breaks_to_higher_threshold() -> None:
    """Requirement 3: On exact F1 ties, the higher threshold is chosen."""
    # At t=0.9: selected=1, tp=1, total_pos=2 -> F1 = 2/3
    # At t=0.6: selected=2, tp=1 -> F1 = 2/4 = 0.5
    # At t=0.4: selected=3, tp=1 -> F1 = 2/5 = 0.4
    # At t=0.1: selected=4, tp=2 -> F1 = 4/6 = 2/3
    y_true = np.array([1, 0, 0, 1])
    y_prob = np.array([0.1, 0.4, 0.6, 0.9])

    threshold, best_f1 = select_f1_optimal_threshold(y_true, y_prob)
    assert np.isclose(best_f1, 2.0 / 3.0)
    assert np.isclose(threshold, 0.9)


@pytest.mark.parametrize(
    ("n_samples", "fraction"),
    [(249, 0.05), (249, 0.10), (249, 0.15), (249, 0.20), (10, 0.05), (5, 0.10)],
)
def test_top_k_selects_exact_expected_count(n_samples: int, fraction: float) -> None:
    """Requirement 4: Top-K selects exactly max(1, floor(n_samples * capacity_fraction))."""
    rng = np.random.default_rng(42)
    probs = rng.uniform(0.0, 1.0, size=n_samples)
    y_pred, cutoff, k = select_top_k_predictions(probs, capacity_fraction=fraction)

    expected_k = max(1, int(math.floor(n_samples * fraction)))
    assert k == expected_k
    assert int(np.sum(y_pred == 1)) == expected_k
    assert int(np.sum(y_pred == 0)) == n_samples - expected_k
    assert np.isfinite(cutoff)
    assert 0.0 <= cutoff <= 1.0


def test_top_k_tie_break_is_deterministic_and_label_independent() -> None:
    """Requirements 5 & 6: Top-K equal-probability tie-break is deterministic and independent of y_true."""
    probs = np.array([0.5, 0.5, 0.5, 0.5, 0.5, 0.2, 0.2, 0.2, 0.2, 0.2])

    pred_1, cutoff_1, k_1 = select_top_k_predictions(probs, capacity_fraction=0.20)
    pred_2, cutoff_2, k_2 = select_top_k_predictions(probs, capacity_fraction=0.20)

    assert k_1 == k_2 == 2
    assert cutoff_1 == cutoff_2 == 0.5
    np.testing.assert_array_equal(pred_1, pred_2)
    # Stable descending sort keeps lowest indices [0, 1] among tied 0.5 entries
    assert pred_1.tolist() == [1, 1, 0, 0, 0, 0, 0, 0, 0, 0]

    # Verify select_top_k_predictions signature does not accept or depend on y_true
    y_true_a = np.array([0, 0, 1, 1, 1, 0, 0, 0, 0, 0])
    y_true_b = np.array([1, 1, 0, 0, 0, 1, 1, 1, 1, 1])
    pred_for_a, _, _ = select_top_k_predictions(probs, capacity_fraction=0.20)
    pred_for_b, _, _ = select_top_k_predictions(probs, capacity_fraction=0.20)
    np.testing.assert_array_equal(pred_for_a, pred_for_b)
    # Different y_true produces different metrics, but identical selected customer mask
    assert compute_decision_metrics(y_true_a, pred_for_a)["tp"] == 0
    assert compute_decision_metrics(y_true_b, pred_for_b)["tp"] == 2


def test_decision_metrics_consistent_with_confusion_matrix_and_zero_division() -> None:
    """Requirement 7: Decision metrics match confusion matrix [0, 1] and handle zero-division."""
    y_true = np.array([0, 0, 0, 0, 0, 0, 1, 1, 1, 1])
    y_pred = np.array([0, 0, 0, 0, 1, 1, 0, 1, 1, 1])

    metrics = compute_decision_metrics(y_true, y_pred)
    tn, fp, fn, tp = confusion_matrix(y_true, y_pred, labels=[0, 1]).ravel()

    assert (metrics["tn"], metrics["fp"], metrics["fn"], metrics["tp"]) == (
        int(tn),
        int(fp),
        int(fn),
        int(tp),
    )
    assert metrics["selected_count"] == int(tp + fp)
    assert np.isclose(metrics["selected_rate"], (tp + fp) / len(y_true))
    assert np.isclose(metrics["precision"], precision_score(y_true, y_pred, zero_division=0))
    assert np.isclose(metrics["recall"], recall_score(y_true, y_pred, zero_division=0))
    assert np.isclose(metrics["f1"], f1_score(y_true, y_pred, zero_division=0))
    assert np.isclose(metrics["specificity"], tn / (tn + fp))
    assert np.isclose(metrics["balanced_accuracy"], balanced_accuracy_score(y_true, y_pred))
    assert np.isclose(metrics["precision_lift"], metrics["precision"] / np.mean(y_true))

    # Zero predictions (all zeros)
    zero_metrics = compute_decision_metrics(y_true, np.zeros_like(y_true))
    assert zero_metrics["selected_count"] == 0
    assert zero_metrics["precision"] == 0.0
    assert zero_metrics["recall"] == 0.0
    assert zero_metrics["f1"] == 0.0
    assert zero_metrics["specificity"] == 1.0
    assert zero_metrics["precision_lift"] == 0.0

    # All-negative y_true (positive_rate == 0.0)
    all_neg_metrics = compute_decision_metrics(np.zeros(5, dtype=int), np.array([1, 0, 0, 0, 0]))
    assert all_neg_metrics["precision_lift"] == 0.0
    assert all_neg_metrics["recall"] == 0.0


def test_sigmoid_calibration_estimator_configuration() -> None:
    """Requirement 8: All four configs construct Sigmoid CalibratedClassifierCV properly."""
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    for cfg in CALIBRATION_MODEL_CONFIGS:
        _, cat, num = resolve_scenario_features(cfg.scenario, schema)
        est = build_calibration_estimator(
            config=cfg,
            calibration_method=CALIBRATION_METHOD,
            categorical_features=cat,
            numeric_features=num,
        )
        assert isinstance(est, CalibratedClassifierCV)
        assert est.method == "sigmoid"
        assert est.ensemble is False
        assert est.n_jobs == 1
        assert isinstance(est.cv, StratifiedKFold)
        assert est.cv.n_splits == 5
        assert est.cv.shuffle is True
        assert est.cv.random_state == 42


def test_outer_validation_labels_and_rows_never_leak_into_nested_threshold_or_fit() -> None:
    """
    Requirement 9: Sentinel + label-mutation leakage test verifying:
    - No outer validation row index ever appears in any inner CV fit, calibrator fit,
      or outer model fit.
    - Mutating outer validation labels (`y_val`) does not change the selected F1-optimal
      threshold, inner OOF F1, or outer validation predicted probabilities.
    """
    n_rows = 120
    rng = np.random.default_rng(42)
    X_df = pd.DataFrame(
        {
            "row_id_sentinel": np.arange(n_rows, dtype=float),
            "feature_x": rng.normal(size=n_rows),
        }
    )
    y = np.zeros(n_rows, dtype=int)
    y[:24] = 1
    metadata_df = pd.DataFrame(
        {
            "subscription_id": [f"S{i:04d}" for i in range(n_rows)],
            "account_id": [f"A{i:04d}" for i in range(n_rows)],
        }
    )
    outer_splits = generate_cv_splits(y, n_splits=5, shuffle=True, random_state=42)
    recorded_fits: list[set[int]] = []

    class SentinelClassifier(ClassifierMixin, BaseEstimator):
        def fit(self, X: pd.DataFrame, y_fit: Any) -> SentinelClassifier:
            recorded_fits.append(set(X["row_id_sentinel"].astype(int).tolist()))
            self.classes_ = np.array([0, 1])
            return self

        def predict(self, X: pd.DataFrame) -> np.ndarray:
            return (self.predict_proba(X)[:, 1] >= 0.5).astype(int)

        def predict_proba(self, X: pd.DataFrame) -> np.ndarray:
            scores = 1.0 / (1.0 + np.exp(-X["feature_x"].to_numpy(dtype=float)))
            return np.column_stack([1.0 - scores, scores])

    cal_estimator = CalibratedClassifierCV(
        estimator=SentinelClassifier(),
        method="sigmoid",
        cv=StratifiedKFold(n_splits=5, shuffle=True, random_state=42),
        ensemble=False,
        n_jobs=1,
    )

    cfg = CALIBRATION_MODEL_CONFIGS[0]
    res_orig = evaluate_config_nested_thresholds(
        config=cfg,
        estimator=cal_estimator,
        X=X_df,
        y=y,
        metadata_df=metadata_df,
        outer_splits=outer_splits,
        n_splits=5,
        shuffle=True,
        random_state=42,
    )

    # For each outer fold:
    # - cross_val_predict runs 5 threshold-inner folds, each fitting CalibratedClassifierCV (6 base fits) = 30 fits
    # - final outer model fit runs CalibratedClassifierCV (6 base fits) = 6 fits
    # Total = 36 base fits per outer fold -> 180 fits across 5 outer folds.
    fits_per_outer_fold = 36
    assert len(recorded_fits) == 5 * fits_per_outer_fold
    for fold_idx, (train_idx, val_idx) in enumerate(outer_splits):
        val_set = set(val_idx.tolist())
        train_set = set(train_idx.tolist())
        fold_fits = recorded_fits[
            fold_idx * fits_per_outer_fold : (fold_idx + 1) * fits_per_outer_fold
        ]
        for seen_ids in fold_fits:
            assert seen_ids.isdisjoint(val_set), f"Outer val leaked in fold {fold_idx}"
            assert seen_ids.issubset(train_set), f"Unexpected row seen in fold {fold_idx}"
        # Last fit of each outer fold is the final refit on exact outer training set
        assert fold_fits[-1] == train_set

    # Label-mutation invariance test on fold 0:
    # Flipping outer validation labels of fold 0 must NOT alter fold 0's learned threshold,
    # inner_oof_f1, or outer validation probabilities.
    _, val_idx_0 = outer_splits[0]
    y_mutated = y.copy()
    y_mutated[val_idx_0] = 1 - y_mutated[val_idx_0]

    recorded_fits.clear()
    res_mutated = evaluate_config_nested_thresholds(
        config=cfg,
        estimator=cal_estimator,
        X=X_df,
        y=y_mutated,
        metadata_df=metadata_df,
        outer_splits=outer_splits,
        n_splits=5,
        shuffle=True,
        random_state=42,
    )

    assert res_orig["threshold_records"][0]["selected_threshold"] == (
        res_mutated["threshold_records"][0]["selected_threshold"]
    )
    assert res_orig["threshold_records"][0]["inner_oof_f1"] == (
        res_mutated["threshold_records"][0]["inner_oof_f1"]
    )
    np.testing.assert_allclose(
        res_orig["oof_df"].iloc[val_idx_0]["y_probability"].to_numpy(dtype=float),
        res_mutated["oof_df"].iloc[val_idx_0]["y_probability"].to_numpy(dtype=float),
        atol=1e-12,
    )


def test_fingerprint_mismatch_raises_explicit_error(tmp_path: Path) -> None:
    """Requirement 10: Dataset/split fingerprint mismatch fails loudly."""
    df = make_imbalanced_synthetic_df(n_rows=120, seed=42)
    dataset_path = tmp_path / "synthetic_imbalanced.csv"
    df.to_csv(dataset_path, index=False)

    with pytest.raises(ValueError, match="fingerprint|count"):
        run_threshold_optimization_experiment(
            dataset_path=dataset_path,
            manifest_path=DEFAULT_MANIFEST_PATH,
            output_dir=tmp_path / "out",
            target=PRIMARY_TARGET,
            verify_expected_fingerprints=True,
        )


def test_run_threshold_optimization_experiment_end_to_end_and_invariants(tmp_path: Path) -> None:
    """
    Requirements 11 & 12:
    - All 8 expected output files created and non-empty, no `.joblib` files
    - Dynamic row counts: 24 summary, 120 fold, 4*N OOF, 4*6*N decision, 20 threshold selection
    - Full OOF coverage & uniqueness, finite `[0, 1]` probabilities, shared outer folds
    - Probability metrics invariant across all 6 strategies for the same `(config_key, fold)`
    - Source dataset and `feature_manifest.json` remain byte-identical
    """
    n_rows = 120
    df = make_imbalanced_synthetic_df(n_rows=n_rows, seed=42)
    dataset_path = tmp_path / "synthetic_imbalanced.csv"
    df.to_csv(dataset_path, index=False)

    manifest_bytes_before = DEFAULT_MANIFEST_PATH.read_bytes()
    real_dataset_bytes_before = DEFAULT_DATASET_PATH.read_bytes()

    out_dir = tmp_path / "threshold_opt_out"
    payload = run_threshold_optimization_experiment(
        dataset_path=dataset_path,
        manifest_path=DEFAULT_MANIFEST_PATH,
        output_dir=out_dir,
        target=PRIMARY_TARGET,
        verify_expected_fingerprints=False,
    )

    assert DEFAULT_MANIFEST_PATH.read_bytes() == manifest_bytes_before
    assert DEFAULT_DATASET_PATH.read_bytes() == real_dataset_bytes_before
    assert list(out_dir.glob("*.joblib")) == []

    expected_files = [
        "experiment_summary.json",
        "experiment_report.md",
        "summary_metrics.csv",
        "fold_metrics.csv",
        "oof_predictions.csv",
        "decision_predictions.csv",
        "threshold_selection.csv",
        "decision_strategy_comparison.png",
    ]
    for fname in expected_files:
        fpath = out_dir / fname
        assert fpath.exists(), f"Missing expected output file: {fname}"
        assert fpath.stat().st_size > 0, f"Empty output file: {fname}"

    n_configs = len(CALIBRATION_MODEL_CONFIGS)
    n_strategies = len(DECISION_STRATEGIES)
    n_folds = 5

    assert payload["outer_model_evaluation_count"] == n_configs * n_folds
    assert payload["summary_row_count"] == n_configs * n_strategies
    assert payload["fold_metric_row_count"] == n_configs * n_strategies * n_folds
    assert payload["oof_prediction_row_count"] == n_configs * n_rows
    assert payload["decision_prediction_row_count"] == n_configs * n_strategies * n_rows
    assert payload["threshold_selection_row_count"] == n_configs * n_folds

    summary_df = pd.read_csv(out_dir / "summary_metrics.csv")
    fold_df = pd.read_csv(out_dir / "fold_metrics.csv")
    oof_df = pd.read_csv(out_dir / "oof_predictions.csv")
    decision_df = pd.read_csv(out_dir / "decision_predictions.csv")
    threshold_df = pd.read_csv(out_dir / "threshold_selection.csv")

    assert len(summary_df) == 24
    assert len(fold_df) == 120
    assert len(oof_df) == 4 * n_rows
    assert len(decision_df) == 4 * 6 * n_rows
    assert len(threshold_df) == 20

    # Required threshold_selection columns
    for col in (
        "config_key",
        "fold",
        "selected_threshold",
        "inner_oof_f1",
        "inner_oof_sample_count",
        "inner_oof_positive_count",
    ):
        assert col in threshold_df.columns

    # Required decision_predictions columns
    for col in (
        "config_key",
        "strategy",
        "subscription_id",
        "account_id",
        "fold",
        "y_true",
        "y_probability",
        "y_pred",
        "cutoff_probability",
    ):
        assert col in decision_df.columns

    # OOF coverage, uniqueness, finite [0, 1] probabilities, shared outer folds
    ref_folds = None
    for config_key, grp in oof_df.groupby("config_key", sort=False):
        assert len(grp) == n_rows, f"Unexpected OOF row count for {config_key}"
        assert grp["subscription_id"].is_unique
        probs = grp["y_probability"].to_numpy(dtype=float)
        assert np.all(np.isfinite(probs))
        assert np.all((probs >= 0.0) & (probs <= 1.0))

        fold_map = grp.set_index("subscription_id")["fold"].sort_index()
        if ref_folds is None:
            ref_folds = fold_map
        else:
            pd.testing.assert_series_equal(fold_map, ref_folds)

    # Decision predictions coverage & uniqueness per (config_key, strategy)
    for (config_key, strategy), grp in decision_df.groupby(["config_key", "strategy"], sort=False):
        assert len(grp) == n_rows
        assert grp["subscription_id"].is_unique
        assert set(grp["y_pred"].unique()).issubset({0, 1})

    # Probability metrics must remain strictly identical across all 6 strategies for each (config_key, fold)
    for (config_key, fold_idx), grp in fold_df.groupby(["config_key", "fold"], sort=False):
        assert len(grp) == n_strategies
        for prob_metric in ("average_precision", "roc_auc", "brier_score", "log_loss"):
            vals = grp[prob_metric].to_numpy(dtype=float)
            assert np.allclose(vals, vals[0], atol=1e-12), (
                f"{prob_metric} changed across strategies for {(config_key, fold_idx)}"
            )

    report_text = (out_dir / "experiment_report.md").read_text(encoding="utf-8")
    assert "## 13. Metodolojik Sınırlılıklar" in report_text
    assert "Top-K Politikalarının Fold Bazlı Uygulanması" in report_text
    assert "her outer validation fold'unda bağımsız olarak uygulanmıştır" in report_text
