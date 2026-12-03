"""
Unit Tests for Probability Calibration Experiment (`probability_calibration_experiment.py`).

Verifies:
1. `BalancedSampleWeightClassifier` is cloneable via `sklearn.base.clone()`.
2. `BalancedSampleWeightClassifier` is recognized as a classifier via `is_classifier()`,
   exposes `classes_`, and delegates `predict_proba()` and `decision_function()`.
3. Sample weights are computed strictly from the `y` labels passed to each `fit(X, y)` call
   (including inside inner CV folds).
4. `BalancedSampleWeightClassifier` produces equivalent OOF predictions to the existing
   `balanced_sample_weight_fit_params` (`fit_params_factory`) approach.
5. `sigmoid` and `isotonic` `CalibratedClassifierCV` configurations use `ensemble=False`,
   `n_jobs=1`, and 5-fold `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)`.
6. Calibrated probabilities are finite and strictly within `[0, 1]`.
7. Outer validation samples never leak into inner fit or calibrator training.
8. End-to-end execution produces 12 conditions, 60 outer fold rows, 40 paired fold rows,
   and 8 paired summary rows with exact arithmetic and no accuracy metric.
9. OOF predictions have complete coverage and uniqueness per condition (`12 * N` rows).
10. All 9 expected output files (including `reliability_diagram.png` and `reliability_bins.csv`)
    are created, with no full-cohort `.joblib` model artifacts.
11. Source modeling dataset and `feature_manifest.json` remain byte-identical, and
    fingerprint mismatches raise an explicit `ValueError`.
"""

from __future__ import annotations

from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
import pytest
from sklearn.base import BaseEstimator, ClassifierMixin, clone, is_classifier
from sklearn.calibration import CalibratedClassifierCV
from sklearn.model_selection import StratifiedKFold
from sklearn.utils.class_weight import compute_sample_weight

from ml.src.models.class_imbalance_experiment import balanced_sample_weight_fit_params
from ml.src.models.cross_validation import generate_cv_splits, run_cross_validation
from ml.src.models.experiment_config import (
    DEFAULT_DATASET_PATH,
    DEFAULT_MANIFEST_PATH,
    PRIMARY_TARGET,
    SCENARIO_REGION_EXCLUDED,
    load_feature_schema,
    resolve_scenario_features,
)
from ml.src.models.model_registry import get_default_registry
from ml.src.models.preprocessing import prepare_feature_matrix
from ml.src.models.probability_calibration_experiment import (
    CALIBRATION_MODEL_CONFIGS,
    BalancedSampleWeightClassifier,
    build_calibration_estimator,
    run_probability_calibration_experiment,
)
from ml.tests.test_class_imbalance_experiment import make_imbalanced_synthetic_df


def test_balanced_wrapper_is_cloneable_and_recognized_as_classifier() -> None:
    """Checks requirements 1 & 2: cloneability, is_classifier, classes_, predict_proba, decision_function."""
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    _, cat, num = resolve_scenario_features(SCENARIO_REGION_EXCLUDED, schema)
    pipe = get_default_registry().create_pipeline("gradient_boosting", cat, num, random_state=42)

    wrapper = BalancedSampleWeightClassifier(estimator=pipe)
    assert is_classifier(wrapper)

    cloned = clone(wrapper)
    assert isinstance(cloned, BalancedSampleWeightClassifier)
    assert cloned is not wrapper
    assert cloned.estimator is not wrapper.estimator
    assert is_classifier(cloned)
    assert hasattr(cloned, "decision_function")
    assert hasattr(cloned, "predict_proba")


def test_balanced_wrapper_computes_weights_from_each_fit_call_labels_only() -> None:
    """Checks requirement 3: each fit(X, y) call computes weights strictly from its own y."""
    recorded_weights: list[tuple[np.ndarray, np.ndarray]] = []

    class RecordingClassifier(BaseEstimator, ClassifierMixin):
        def fit(self, X: Any, y: Any, classifier__sample_weight: Any = None) -> RecordingClassifier:
            y_arr = np.asarray(y)
            recorded_weights.append((y_arr.copy(), np.asarray(classifier__sample_weight).copy()))
            self.classes_ = np.array([0, 1])
            return self

        def predict(self, X: Any) -> np.ndarray:
            return np.zeros(len(X), dtype=int)

        def predict_proba(self, X: Any) -> np.ndarray:
            return np.tile([0.8, 0.2], (len(X), 1))

        def decision_function(self, X: Any) -> np.ndarray:
            return np.full(len(X), -1.0)

    wrapper = BalancedSampleWeightClassifier(estimator=RecordingClassifier())
    X_dummy = np.zeros((20, 2))
    y_first = np.array([0] * 16 + [1] * 4)
    y_second = np.array([0] * 10 + [1] * 10)

    wrapper.fit(X_dummy, y_first)
    wrapper.fit(X_dummy, y_second)

    assert len(recorded_weights) == 2
    np.testing.assert_allclose(
        recorded_weights[0][1],
        compute_sample_weight("balanced", y=y_first),
    )
    np.testing.assert_allclose(
        recorded_weights[1][1],
        compute_sample_weight("balanced", y=y_second),
    )
    assert hasattr(wrapper, "classes_")
    assert wrapper.predict_proba(X_dummy[:3]).shape == (3, 2)
    assert wrapper.decision_function(X_dummy[:3]).shape == (3,)


def test_balanced_wrapper_matches_fit_params_factory_oof_predictions() -> None:
    """Checks requirement 4: BalancedSampleWeightClassifier matches fit_params_factory OOF."""
    df = make_imbalanced_synthetic_df(n_rows=120, seed=42)
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    sel, cat, num = resolve_scenario_features(SCENARIO_REGION_EXCLUDED, schema)
    X = prepare_feature_matrix(
        df, sel, cat, schema.metadata_columns, schema.target_columns, schema.excluded_columns
    )
    y = df[PRIMARY_TARGET]
    splits = generate_cv_splits(y, n_splits=5, shuffle=True, random_state=42)
    pipe = get_default_registry().create_pipeline("gradient_boosting", cat, num, random_state=42)

    res_factory = run_cross_validation(
        pipeline=pipe,
        X=X,
        y=y,
        metadata_df=df[["subscription_id", "account_id"]],
        scenario=SCENARIO_REGION_EXCLUDED,
        target=PRIMARY_TARGET,
        model_name="gradient_boosting",
        splits=splits,
        fit_params_factory=balanced_sample_weight_fit_params,
    )

    wrapped_pipe = BalancedSampleWeightClassifier(estimator=pipe)
    res_wrapper = run_cross_validation(
        pipeline=wrapped_pipe,
        X=X,
        y=y,
        metadata_df=df[["subscription_id", "account_id"]],
        scenario=SCENARIO_REGION_EXCLUDED,
        target=PRIMARY_TARGET,
        model_name="gradient_boosting",
        splits=splits,
        fit_params_factory=None,
    )

    pd.testing.assert_frame_equal(res_factory.oof_predictions, res_wrapper.oof_predictions)
    assert res_factory.summary_metrics == res_wrapper.summary_metrics


def test_calibrated_classifier_cv_configurations_use_ensemble_false_and_valid_probs() -> None:
    """Checks requirements 5 & 6: ensemble=False, n_jobs=1, inner 5-fold StratifiedKFold, probs in [0, 1]."""
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    df = make_imbalanced_synthetic_df(n_rows=120, seed=42)
    y = df[PRIMARY_TARGET].to_numpy()
    splits = generate_cv_splits(y, n_splits=5, shuffle=True, random_state=42)
    train_idx, val_idx = splits[0]

    for cfg in CALIBRATION_MODEL_CONFIGS:
        sel, cat, num = resolve_scenario_features(cfg.scenario, schema)
        X = prepare_feature_matrix(
            df, sel, cat, schema.metadata_columns, schema.target_columns, schema.excluded_columns
        )
        for method in ("sigmoid", "isotonic"):
            est = build_calibration_estimator(
                config=cfg,
                calibration_method=method,
                categorical_features=cat,
                numeric_features=num,
            )
            assert isinstance(est, CalibratedClassifierCV)
            assert est.ensemble is False
            assert est.n_jobs == 1
            assert est.method == method
            assert isinstance(est.cv, StratifiedKFold)
            assert est.cv.n_splits == 5
            assert est.cv.shuffle is True
            assert est.cv.random_state == 42

            est.fit(X.iloc[train_idx], y[train_idx])
            probs = est.predict_proba(X.iloc[val_idx])[:, 1]
            assert np.all(np.isfinite(probs))
            assert np.all((probs >= 0.0) & (probs <= 1.0))


def test_outer_validation_samples_never_leak_into_inner_cv_or_calibrator() -> None:
    """Checks requirement 7: outer validation indices never appear in any inner fit call."""
    n_rows = 100
    rng = np.random.default_rng(42)
    X_df = pd.DataFrame(
        {
            "row_id_sentinel": np.arange(n_rows, dtype=float),
            "feature_x": rng.normal(size=n_rows),
        }
    )
    y = np.zeros(n_rows, dtype=int)
    y[:20] = 1
    outer_splits = generate_cv_splits(y, n_splits=5, shuffle=True, random_state=42)

    seen_row_sets_per_outer_fold: list[list[set[int]]] = []

    for train_idx, val_idx in outer_splits:
        fold_sink: list[set[int]] = []

        class SentinelClassifier(ClassifierMixin, BaseEstimator):
            def fit(self, X: pd.DataFrame, y: Any) -> SentinelClassifier:
                seen_ids = set(X["row_id_sentinel"].astype(int).tolist())
                fold_sink.append(seen_ids)
                self.classes_ = np.array([0, 1])
                return self

            def predict(self, X: pd.DataFrame) -> np.ndarray:
                return (self.predict_proba(X)[:, 1] >= 0.5).astype(int)

            def predict_proba(self, X: pd.DataFrame) -> np.ndarray:
                scores = 1.0 / (1.0 + np.exp(-X["feature_x"].to_numpy(dtype=float)))
                return np.column_stack([1.0 - scores, scores])

        inner_cv = StratifiedKFold(n_splits=5, shuffle=True, random_state=42)
        cal = CalibratedClassifierCV(
            estimator=SentinelClassifier(),
            method="sigmoid",
            cv=inner_cv,
            ensemble=False,
            n_jobs=1,
        )
        cal.fit(X_df.iloc[train_idx], y[train_idx])
        seen_row_sets_per_outer_fold.append(fold_sink)

        val_set = set(val_idx.tolist())
        train_set = set(train_idx.tolist())
        # 5 inner CV fits + 1 final refit on outer train fold = 6 fit calls
        assert len(fold_sink) == 6
        for seen_ids in fold_sink:
            assert seen_ids.isdisjoint(val_set)
            assert seen_ids.issubset(train_set)
        # Final fit uses exact outer training set
        assert fold_sink[-1] == train_set


def test_fingerprint_mismatch_raises_explicit_error(tmp_path: Path) -> None:
    """Checks requirement 11 (guard): mismatched dataset/split fingerprints fail loudly."""
    df = make_imbalanced_synthetic_df(n_rows=120, seed=42)
    dataset_path = tmp_path / "synthetic_imbalanced.csv"
    df.to_csv(dataset_path, index=False)

    with pytest.raises(ValueError, match="fingerprint|count"):
        run_probability_calibration_experiment(
            dataset_path=dataset_path,
            manifest_path=DEFAULT_MANIFEST_PATH,
            output_dir=tmp_path / "out",
            target=PRIMARY_TARGET,
            verify_expected_fingerprints=True,
        )


def test_run_probability_calibration_experiment_end_to_end_and_invariants(tmp_path: Path) -> None:
    """
    Checks requirements 8, 9, 10, 11:
    - 12 conditions, 60 outer fold evaluations, 40 paired fold rows, 8 paired summary rows
    - Exact paired arithmetic and win/loss/tie counts
    - OOF full coverage & uniqueness (`12 * 120` rows)
    - All 9 output files created, no .joblib files
    - Real dataset and manifest remain byte-identical
    """
    df = make_imbalanced_synthetic_df(n_rows=120, seed=42)
    dataset_path = tmp_path / "synthetic_imbalanced.csv"
    df.to_csv(dataset_path, index=False)

    manifest_bytes_before = DEFAULT_MANIFEST_PATH.read_bytes()
    real_dataset_bytes_before = DEFAULT_DATASET_PATH.read_bytes()

    out_dir = tmp_path / "prob_cal_out"
    payload = run_probability_calibration_experiment(
        dataset_path=dataset_path,
        manifest_path=DEFAULT_MANIFEST_PATH,
        output_dir=out_dir,
        target=PRIMARY_TARGET,
        verify_expected_fingerprints=False,
    )

    assert DEFAULT_MANIFEST_PATH.read_bytes() == manifest_bytes_before
    assert DEFAULT_DATASET_PATH.read_bytes() == real_dataset_bytes_before
    assert list(out_dir.glob("*.joblib")) == []

    assert payload["condition_count"] == 12
    assert payload["fold_evaluation_count"] == 60

    expected_files = [
        "experiment_summary.json",
        "experiment_report.md",
        "summary_metrics.csv",
        "fold_metrics.csv",
        "oof_predictions.csv",
        "paired_fold_comparisons.csv",
        "paired_summary.csv",
        "reliability_bins.csv",
        "reliability_diagram.png",
    ]
    for fname in expected_files:
        fpath = out_dir / fname
        assert fpath.exists(), f"Missing expected output file: {fname}"
        assert fpath.stat().st_size > 0, f"Empty output file: {fname}"

    summary_df = pd.read_csv(out_dir / "summary_metrics.csv")
    fold_df = pd.read_csv(out_dir / "fold_metrics.csv")
    oof_df = pd.read_csv(out_dir / "oof_predictions.csv")
    paired_df = pd.read_csv(out_dir / "paired_fold_comparisons.csv")
    paired_summary_df = pd.read_csv(out_dir / "paired_summary.csv")
    reliability_df = pd.read_csv(out_dir / "reliability_bins.csv")

    assert len(summary_df) == 12
    assert len(fold_df) == 60
    assert len(paired_df) == 40
    assert len(paired_summary_df) == 8
    assert len(oof_df) == 12 * 120
    assert not reliability_df.empty
    assert "accuracy" not in fold_df.columns
    assert "accuracy_mean" not in summary_df.columns
    assert "log_loss" in fold_df.columns
    assert "log_loss_oof" in summary_df.columns

    # Verify OOF coverage, uniqueness, finite [0, 1] probabilities, and shared folds
    ref_folds = None
    for (config_key, cal_method), grp in oof_df.groupby(
        ["config_key", "calibration_method"], sort=False
    ):
        assert len(grp) == 120, f"Unexpected OOF row count for {(config_key, cal_method)}"
        assert grp["subscription_id"].is_unique
        probs = grp["y_probability"].to_numpy(dtype=float)
        assert np.all(np.isfinite(probs))
        assert np.all((probs >= 0.0) & (probs <= 1.0))
        assert int(grp["y_true"].sum()) == 18

        fold_map = grp.set_index("subscription_id")["fold"].sort_index()
        if ref_folds is None:
            ref_folds = fold_map
        else:
            pd.testing.assert_series_equal(fold_map, ref_folds)

    # Verify paired fold arithmetic and improved/worsened/tied counts
    for _, row in paired_df.iterrows():
        for metric in ("average_precision", "brier_score", "log_loss", "roc_auc"):
            assert np.isclose(
                row[f"{metric}_diff"],
                row[f"{metric}_calibrated"] - row[f"{metric}_uncalibrated"],
                atol=1e-12,
            )

    for _, row in paired_summary_df.iterrows():
        for metric in ("average_precision", "brier_score", "log_loss", "roc_auc"):
            assert (
                row[f"{metric}_improved_folds"]
                + row[f"{metric}_worsened_folds"]
                + row[f"{metric}_tied_folds"]
                == row["n_folds"]
            )
