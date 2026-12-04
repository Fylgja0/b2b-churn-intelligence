"""
Unit and Integration Tests for Nested Hyperparameter Optimization Experiment
(`hyperparameter_optimization_experiment.py`).

Verifies:
1. All four Gradient Boosting configurations are properly defined.
2. Search space produces 17 candidates and preserves the baseline combination.
3. Parameter prefixes resolve correctly for baseline (`classifier__*`) and
   balanced (`estimator__classifier__*`) estimators.
4. `BalancedSampleWeightClassifier` is cloneable and compatible with `GridSearchCV`.
5. Balanced sample weights are computed strictly from each `fit(X, y)` call's
   own training labels (including inside inner CV folds).
6. Outer validation rows never enter inner CV search or model fitting (sentinel).
7. Mutating outer validation labels (`y_val`) does not alter selected
   hyperparameters, inner CV best AP, or outer validation probabilities.
8. Every observation receives an OOF prediction exactly once per `(config_key, variant)`.
9. Metadata/ID columns (`subscription_id`, `account_id`) never enter model inputs.
10. Top-K selections are independent of `y_true` labels.
11. Results are deterministic and reproducible across repeated runs.
12. Corrupted data, missing columns, fingerprint mismatch, and invalid configs
    raise explicit errors.
13. End-to-end execution produces all 8 expected output files with required
    columns, no `.joblib` artifacts, and leaves dataset/manifest byte-identical.
"""

from __future__ import annotations

from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
import pytest
from sklearn.base import BaseEstimator, ClassifierMixin, clone
from sklearn.model_selection import GridSearchCV, ParameterGrid, StratifiedKFold
from sklearn.utils.class_weight import compute_sample_weight

from ml.src.models.cross_validation import generate_cv_splits
from ml.src.models.experiment_config import (
    DEFAULT_DATASET_PATH,
    DEFAULT_MANIFEST_PATH,
    PRIMARY_TARGET,
    SCENARIO_REGION_EXCLUDED,
    SCENARIO_REGION_INCLUDED,
    load_feature_schema,
    resolve_scenario_features,
)
from ml.src.models.hyperparameter_optimization_experiment import (
    ALTERNATIVE_GB_PARAM_GRID,
    BASELINE_GB_PARAMS,
    HYPERPARAM_MODEL_CONFIGS,
    _compute_top_k_metrics,
    build_gb_estimator,
    build_gb_param_grid,
    evaluate_config_nested_hyperparams,
    get_param_prefix,
    plot_hyperparameter_comparison,
    run_hyperparameter_optimization_experiment,
)
from ml.src.models.probability_calibration_experiment import (
    BalancedSampleWeightClassifier,
    CalibrationModelConfig,
)
from ml.src.models.threshold_optimization_experiment import select_top_k_predictions
from ml.tests.test_class_imbalance_experiment import make_imbalanced_synthetic_df


def test_four_configurations_defined_correctly() -> None:
    keys = [cfg.key for cfg in HYPERPARAM_MODEL_CONFIGS]
    assert keys == [
        "baseline_gb_region_included",
        "baseline_gb_region_excluded",
        "balanced_gb_region_included",
        "balanced_gb_region_excluded",
    ]
    for cfg in HYPERPARAM_MODEL_CONFIGS:
        assert cfg.model_name == "gradient_boosting"
        assert cfg.scenario in (SCENARIO_REGION_INCLUDED, SCENARIO_REGION_EXCLUDED)
        assert cfg.imbalance_method in ("baseline", "balanced_sample_weight")


def test_search_space_has_17_candidates_and_preserves_baseline() -> None:
    assert BASELINE_GB_PARAMS == {
        "n_estimators": 100,
        "learning_rate": 0.1,
        "max_depth": 3,
        "min_samples_leaf": 1,
    }
    assert ALTERNATIVE_GB_PARAM_GRID == {
        "n_estimators": [100, 150],
        "learning_rate": [0.05, 0.1],
        "max_depth": [1, 2],
        "min_samples_leaf": [5, 10],
    }

    for imb in ("baseline", "balanced_sample_weight"):
        prefix = get_param_prefix(imb)
        grid = build_gb_param_grid(imb)
        candidates = list(ParameterGrid(grid))
        assert len(candidates) == 17
        # All candidates unique
        as_tuples = {tuple(sorted(c.items())) for c in candidates}
        assert len(as_tuples) == 17
        # Baseline candidate is present verbatim
        expected_baseline = {f"{prefix}{k}": v for k, v in BASELINE_GB_PARAMS.items()}
        assert expected_baseline in candidates


def test_param_prefix_and_estimator_resolution() -> None:
    assert get_param_prefix("baseline") == "classifier__"
    assert get_param_prefix("balanced_sample_weight") == "estimator__classifier__"

    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    for cfg in HYPERPARAM_MODEL_CONFIGS:
        _, cat, num = resolve_scenario_features(cfg.scenario, schema)
        est = build_gb_estimator(cfg, categorical_features=cat, numeric_features=num)
        prefix = get_param_prefix(cfg.imbalance_method)
        params = est.get_params(deep=True)
        for param_name in BASELINE_GB_PARAMS:
            assert f"{prefix}{param_name}" in params


def test_balanced_wrapper_cloneable_and_gridsearch_computes_fold_local_weights() -> None:
    """Verify clone compatibility and that each GridSearchCV inner fit computes weights from its own y."""
    recorded_fits: list[tuple[np.ndarray, np.ndarray]] = []

    class RecordingGBStub(ClassifierMixin, BaseEstimator):
        def __init__(
            self,
            n_estimators: int = 100,
            learning_rate: float = 0.1,
            max_depth: int = 3,
            min_samples_leaf: int = 1,
        ) -> None:
            self.n_estimators = n_estimators
            self.learning_rate = learning_rate
            self.max_depth = max_depth
            self.min_samples_leaf = min_samples_leaf

        def fit(
            self, X: Any, y: Any, classifier__sample_weight: Any = None
        ) -> RecordingGBStub:
            y_arr = np.asarray(y)
            recorded_fits.append((y_arr.copy(), np.asarray(classifier__sample_weight).copy()))
            self.classes_ = np.array([0, 1])
            return self

        def predict(self, X: Any) -> np.ndarray:
            return np.zeros(len(X), dtype=int)

        def predict_proba(self, X: Any) -> np.ndarray:
            rng = np.random.default_rng(0)
            p = rng.uniform(0.1, 0.9, size=len(X))
            return np.column_stack([1.0 - p, p])

    wrapper = BalancedSampleWeightClassifier(estimator=RecordingGBStub())
    cloned = clone(wrapper)
    assert isinstance(cloned, BalancedSampleWeightClassifier)
    assert cloned is not wrapper

    X = np.zeros((30, 2))
    y = np.array([0] * 24 + [1] * 6)
    gs = GridSearchCV(
        estimator=wrapper,
        param_grid={"estimator__n_estimators": [100, 150]},
        scoring="average_precision",
        cv=StratifiedKFold(n_splits=3, shuffle=True, random_state=42),
        refit=True,
        n_jobs=1,
        pre_dispatch=1,
        error_score="raise",
    )
    gs.fit(X, y)

    # 2 candidates * 3 inner folds + 1 final refit = 7 fit calls
    assert len(recorded_fits) == 7
    for y_fit, weights_fit in recorded_fits:
        np.testing.assert_allclose(
            weights_fit, compute_sample_weight("balanced", y=y_fit)
        )


def test_outer_validation_never_leaks_and_label_mutation_invariant() -> None:
    """
    Sentinel + label-mutation test:
    - No outer validation index ever appears in any fit call (baseline, GridSearchCV inner, or refit).
    - Mutating outer validation labels (`y_val`) does not alter selected hyperparameters,
      inner CV best AP, or outer validation predicted probabilities.
    """
    n_rows = 75
    rng = np.random.default_rng(42)
    X_df = pd.DataFrame(
        {
            "row_id_sentinel": np.arange(n_rows, dtype=float),
            "feature_x": rng.normal(size=n_rows),
        }
    )
    y = np.zeros(n_rows, dtype=int)
    y[:15] = 1
    metadata_df = pd.DataFrame(
        {
            "subscription_id": [f"S{i:04d}" for i in range(n_rows)],
            "account_id": [f"A{i:04d}" for i in range(n_rows)],
        }
    )
    outer_splits = generate_cv_splits(y, n_splits=3, shuffle=True, random_state=42)
    recorded_row_sets: list[set[int]] = []

    class SentinelInnerClassifier(ClassifierMixin, BaseEstimator):
        def __init__(
            self,
            n_estimators: int = 100,
            learning_rate: float = 0.1,
            max_depth: int = 3,
            min_samples_leaf: int = 1,
        ) -> None:
            self.n_estimators = n_estimators
            self.learning_rate = learning_rate
            self.max_depth = max_depth
            self.min_samples_leaf = min_samples_leaf

        def fit(self, X: pd.DataFrame, y_fit: Any) -> SentinelInnerClassifier:
            recorded_row_sets.append(set(X["row_id_sentinel"].astype(int).tolist()))
            self.classes_ = np.array([0, 1])
            return self

        def predict(self, X: pd.DataFrame) -> np.ndarray:
            return (self.predict_proba(X)[:, 1] >= 0.5).astype(int)

        def predict_proba(self, X: pd.DataFrame) -> np.ndarray:
            z = X["feature_x"].to_numpy(dtype=float) * (0.5 + 0.01 * self.max_depth)
            p = 1.0 / (1.0 + np.exp(-z))
            return np.column_stack([1.0 - p, p])

    # Wrap in a dummy Pipeline-like object exposing `classifier__*`
    from sklearn.pipeline import Pipeline

    sentinel_pipe = Pipeline(steps=[("classifier", SentinelInnerClassifier())])
    cfg = HYPERPARAM_MODEL_CONFIGS[0]

    res_orig = evaluate_config_nested_hyperparams(
        config=cfg,
        estimator=sentinel_pipe,
        X=X_df,
        y=y,
        metadata_df=metadata_df,
        outer_splits=outer_splits,
        n_splits=3,
        shuffle=True,
        random_state=42,
    )

    # Per outer fold: 1 baseline fit + (17 candidates * 3 inner folds) + 1 refit = 53 fits
    fits_per_fold = 53
    assert len(recorded_row_sets) == 3 * fits_per_fold
    for fold_idx, (train_idx, val_idx) in enumerate(outer_splits):
        val_set = set(val_idx.tolist())
        train_set = set(train_idx.tolist())
        chunk = recorded_row_sets[fold_idx * fits_per_fold : (fold_idx + 1) * fits_per_fold]
        for seen in chunk:
            assert seen.isdisjoint(val_set)
            assert seen.issubset(train_set)
        assert chunk[0] == train_set
        assert chunk[-1] == train_set

    # Mutate fold 0 outer validation labels
    _, val_idx_0 = outer_splits[0]
    y_mutated = y.copy()
    y_mutated[val_idx_0] = 1 - y_mutated[val_idx_0]

    recorded_row_sets.clear()
    res_mutated = evaluate_config_nested_hyperparams(
        config=cfg,
        estimator=sentinel_pipe,
        X=X_df,
        y=y_mutated,
        metadata_df=metadata_df,
        outer_splits=outer_splits,
        n_splits=3,
        shuffle=True,
        random_state=42,
    )

    fold0_orig = res_orig["paired_rows"][0]
    fold0_mut = res_mutated["paired_rows"][0]
    for k in (
        "selected_n_estimators",
        "selected_learning_rate",
        "selected_max_depth",
        "selected_min_samples_leaf",
        "inner_cv_best_ap",
    ):
        assert fold0_orig[k] == fold0_mut[k]

    oof_orig_f0 = res_orig["oof_df"]
    oof_mut_f0 = res_mutated["oof_df"]
    for variant in ("baseline", "tuned"):
        p_orig = oof_orig_f0[oof_orig_f0["variant"] == variant].iloc[val_idx_0]["y_probability"]
        p_mut = oof_mut_f0[oof_mut_f0["variant"] == variant].iloc[val_idx_0]["y_probability"]
        np.testing.assert_allclose(p_orig.to_numpy(), p_mut.to_numpy(), atol=1e-12)


def test_topk_metrics_are_label_independent_for_selection() -> None:
    """Top-K selection uses only probabilities; selected indices do not depend on y_true."""
    y_prob = np.array([0.4, 0.9, 0.2, 0.8, 0.5, 0.1, 0.7, 0.3, 0.6, 0.05])
    y_true_a = np.array([0, 1, 0, 0, 0, 0, 0, 0, 0, 1])
    y_true_b = np.array([1, 0, 1, 1, 0, 0, 0, 0, 0, 0])

    for frac in (0.10, 0.20):
        pred_a, cutoff_a, k_a = select_top_k_predictions(y_prob, capacity_fraction=frac)
        pred_b, cutoff_b, k_b = select_top_k_predictions(y_prob, capacity_fraction=frac)
        assert k_a == k_b
        assert cutoff_a == cutoff_b
        np.testing.assert_array_equal(pred_a, pred_b)
        # Top-20% selects indices [1, 3] (probs 0.9, 0.8) regardless of labels
        if frac == 0.20:
            assert np.flatnonzero(pred_a).tolist() == [1, 3]

    m1 = _compute_top_k_metrics(y_true_a, y_prob)
    m2 = _compute_top_k_metrics(y_true_b, y_prob)
    assert m1["top_10_precision"] == 1.0
    assert m2["top_10_precision"] == 0.0


def test_invalid_configs_missing_columns_and_corrupted_data_raise(tmp_path: Path) -> None:
    with pytest.raises(ValueError, match="Unsupported imbalance_method"):
        get_param_prefix("smotenc")

    with pytest.raises(ValueError, match="gradient_boosting"):
        build_gb_estimator(
            CalibrationModelConfig(
                key="lr",
                label="LR",
                model_name="logistic_regression",
                scenario=SCENARIO_REGION_EXCLUDED,
                imbalance_method="baseline",
            ),
            categorical_features=["plan_name"],
            numeric_features=["mrr"],
        )

    with pytest.raises(FileNotFoundError):
        run_hyperparameter_optimization_experiment(
            dataset_path=tmp_path / "does_not_exist.csv",
            manifest_path=DEFAULT_MANIFEST_PATH,
            output_dir=tmp_path / "out",
            verify_expected_fingerprints=False,
        )

    # Missing required column
    df = make_imbalanced_synthetic_df(n_rows=60, seed=42).drop(columns=["plan_name"])
    bad_csv = tmp_path / "missing_col.csv"
    df.to_csv(bad_csv, index=False)
    with pytest.raises(ValueError, match="missing required columns"):
        run_hyperparameter_optimization_experiment(
            dataset_path=bad_csv,
            manifest_path=DEFAULT_MANIFEST_PATH,
            output_dir=tmp_path / "out2",
            verify_expected_fingerprints=False,
        )

    # Fingerprint mismatch
    df_full = make_imbalanced_synthetic_df(n_rows=60, seed=42)
    fp_csv = tmp_path / "wrong_fp.csv"
    df_full.to_csv(fp_csv, index=False)
    with pytest.raises(ValueError, match="fingerprint|count"):
        run_hyperparameter_optimization_experiment(
            dataset_path=fp_csv,
            manifest_path=DEFAULT_MANIFEST_PATH,
            output_dir=tmp_path / "out3",
            verify_expected_fingerprints=True,
        )


def test_end_to_end_reproducibility_oof_and_output_schemas(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    """
    End-to-end test on a small synthetic dataset (3-fold CV for speed):
    - Verifies determinism/reproducibility across two runs.
    - Verifies all 8 expected output files, no `.joblib` files, and required columns.
    - Verifies OOF coverage & uniqueness (`4 * 2 * n_rows`), metadata isolation,
      and byte-identical preservation of real dataset & feature manifest.
    """
    n_rows = 60
    df = make_imbalanced_synthetic_df(n_rows=n_rows, seed=42)
    dataset_path = tmp_path / "synthetic_imbalanced.csv"
    df.to_csv(dataset_path, index=False)

    manifest_bytes_before = DEFAULT_MANIFEST_PATH.read_bytes()
    real_dataset_bytes_before = DEFAULT_DATASET_PATH.read_bytes()

    out_dir_1 = tmp_path / "run_1"
    out_dir_2 = tmp_path / "run_2"

    payload_1 = run_hyperparameter_optimization_experiment(
        dataset_path=dataset_path,
        manifest_path=DEFAULT_MANIFEST_PATH,
        output_dir=out_dir_1,
        target=PRIMARY_TARGET,
        n_splits=3,
        verify_expected_fingerprints=False,
    )
    payload_2 = run_hyperparameter_optimization_experiment(
        dataset_path=dataset_path,
        manifest_path=DEFAULT_MANIFEST_PATH,
        output_dir=out_dir_2,
        target=PRIMARY_TARGET,
        n_splits=3,
        verify_expected_fingerprints=False,
    )

    assert DEFAULT_MANIFEST_PATH.read_bytes() == manifest_bytes_before
    assert DEFAULT_DATASET_PATH.read_bytes() == real_dataset_bytes_before
    assert list(out_dir_1.glob("*.joblib")) == []

    expected_files = [
        "experiment_summary.json",
        "experiment_report.md",
        "search_results.csv",
        "fold_metrics.csv",
        "oof_predictions.csv",
        "summary_metrics.csv",
        "paired_comparisons.csv",
        "hyperparameter_comparison.png",
    ]
    for fname in expected_files:
        fpath = out_dir_1 / fname
        assert fpath.exists(), f"Missing output file: {fname}"
        assert fpath.stat().st_size > 0, f"Empty output file: {fname}"

    assert payload_1["configuration_count"] == 4
    assert payload_1["candidate_count_per_config"] == 17
    assert payload_1["search_result_row_count"] == 4 * 3 * 17
    assert payload_1["fold_metric_row_count"] == 4 * 2 * 3
    assert payload_1["oof_prediction_row_count"] == 4 * 2 * n_rows
    assert payload_1["summary_row_count"] == 4 * 2
    assert payload_1["paired_comparison_row_count"] == 4 * 3

    search_df = pd.read_csv(out_dir_1 / "search_results.csv")
    fold_df = pd.read_csv(out_dir_1 / "fold_metrics.csv")
    oof_df = pd.read_csv(out_dir_1 / "oof_predictions.csv")
    summary_df = pd.read_csv(out_dir_1 / "summary_metrics.csv")
    paired_df = pd.read_csv(out_dir_1 / "paired_comparisons.csv")

    assert len(search_df) == 4 * 3 * 17
    assert len(fold_df) == 4 * 2 * 3
    assert len(oof_df) == 4 * 2 * n_rows
    assert len(summary_df) == 8
    assert len(paired_df) == 4 * 3

    # Reproducibility across runs (excluding timing columns in search_results.csv)
    pd.testing.assert_frame_equal(oof_df, pd.read_csv(out_dir_2 / "oof_predictions.csv"))
    pd.testing.assert_frame_equal(fold_df, pd.read_csv(out_dir_2 / "fold_metrics.csv"))
    pd.testing.assert_frame_equal(paired_df, pd.read_csv(out_dir_2 / "paired_comparisons.csv"))

    timing_cols = ["mean_fit_time_sec", "std_fit_time_sec", "mean_score_time_sec"]
    search_df_2 = pd.read_csv(out_dir_2 / "search_results.csv")
    pd.testing.assert_frame_equal(
        search_df.drop(columns=timing_cols),
        search_df_2.drop(columns=timing_cols),
    )
    assert payload_1["summary_metrics"] == payload_2["summary_metrics"]

    # Summary CSV: diagnostic OOF for probability metrics, outer-fold Mean/Std only for Top-K
    for metric in ("average_precision", "roc_auc", "brier_score", "log_loss"):
        assert f"{metric}_mean" in summary_df.columns
        assert f"{metric}_std" in summary_df.columns
        assert f"{metric}_oof_diagnostic" in summary_df.columns
    for topk_prefix in ("top_5", "top_10", "top_15", "top_20"):
        assert f"{topk_prefix}_precision_oof" not in summary_df.columns
        assert f"{topk_prefix}_lift_oof" not in summary_df.columns

    # OOF coverage & uniqueness
    for (cfg_key, variant), grp in oof_df.groupby(["config_key", "variant"], sort=False):
        assert len(grp) == n_rows
        assert grp["subscription_id"].is_unique
        probs = grp["y_probability"].to_numpy(dtype=float)
        assert np.all(np.isfinite(probs))
        assert np.all((probs >= 0.0) & (probs <= 1.0))

    # Required columns
    for col in (
        "config_key",
        "fold",
        "n_estimators",
        "learning_rate",
        "max_depth",
        "min_samples_leaf",
        "mean_test_ap",
        "rank_test_ap",
        "mean_fit_time_sec",
    ):
        assert col in search_df.columns

    for col in (
        "config_key",
        "variant",
        "fold",
        "inner_cv_best_ap",
        "average_precision",
        "roc_auc",
        "brier_score",
        "log_loss",
        "top_5_precision",
        "top_10_lift",
        "top_20_recall",
    ):
        assert col in fold_df.columns

    for col in (
        "config_key",
        "fold",
        "average_precision_baseline",
        "average_precision_tuned",
        "average_precision_diff",
    ):
        assert col in paired_df.columns

    # Dynamic dataset counts and methodological limitations in generated report
    n_pos = int(df[PRIMARY_TARGET].sum())
    n_neg = int(n_rows - n_pos)
    pos_rate_pct = payload_1["class_distribution"]["positive_rate_pct"]

    report_text = (out_dir_1 / "experiment_report.md").read_text(encoding="utf-8")
    assert "## 9. Metodolojik Sınırlılıklar" in report_text
    assert "kalibre edilmemiş olasılıklar" in report_text
    assert "Tanısal OOF" in report_text
    assert "üretim operasyonunu temsil etmez" in report_text
    assert "tarafsız biçimde ölçmez" in report_text
    assert f"toplam {n_rows:,} gözlem, {n_pos:,} pozitif (%{pos_rate_pct:.2f}) ve {n_neg:,} negatif örnek" in report_text
    assert "1.242" not in report_text

    # Dynamic 3-fold assertions in report
    assert "StratifiedKFold(n_splits=3," in report_text
    assert "`3` dış fold" in report_text
    assert "`3` iç fold" in report_text
    assert "3-fold iç `GridSearchCV`" in report_text
    assert "0..2" in report_text
    assert "3-fold outer CV düzeninde" in report_text
    for forbidden in ("5-fold", "5-Fold", "5 dış fold", "5 iç fold", "`5` dış fold", "`5` iç fold", "0..4"):
        assert forbidden not in report_text

    # Dynamic outer_n_splits=3 verification for plot_hyperparameter_comparison
    from matplotlib.axes import Axes

    captured_labels: dict[str, str] = {}
    orig_set_ylabel = Axes.set_ylabel
    orig_set_title = Axes.set_title

    def spy_set_ylabel(self: Axes, ylabel: str, *args: Any, **kwargs: Any) -> Any:
        captured_labels["ylabel"] = ylabel
        return orig_set_ylabel(self, ylabel, *args, **kwargs)

    def spy_set_title(self: Axes, label: str, *args: Any, **kwargs: Any) -> Any:
        captured_labels["title"] = label
        return orig_set_title(self, label, *args, **kwargs)

    monkeypatch.setattr(Axes, "set_ylabel", spy_set_ylabel)
    monkeypatch.setattr(Axes, "set_title", spy_set_title)

    plot_hyperparameter_comparison(
        summary_df=summary_df,
        positive_rate=float(pos_rate_pct / 100.0),
        output_path=tmp_path / "plot_3fold.png",
        outer_n_splits=3,
    )
    assert "3-Fold" in captured_labels["ylabel"]
    assert "3-Fold" in captured_labels["title"]
    assert "5-Fold" not in captured_labels["ylabel"]
    assert "5-Fold" not in captured_labels["title"]

    # Section 10 dynamic conclusion & recommendations assertions
    assert "## 10. Sonuç ve Öneriler" in report_text
    assert "Hiperparametre Optimizasyonu Bulgusu" in report_text
    assert "En Yüksek Gözlenen Baseline AP" in report_text
    best_base_cfg = (
        summary_df[summary_df["variant"] == "baseline"]
        .sort_values("average_precision_mean", ascending=False)
        .iloc[0]["config_key"]
    )
    assert f"`{best_base_cfg}`" in report_text.split("## 10. Sonuç ve Öneriler", 1)[1]
    assert "bağımsız bir hold-out test seti bulunmamaktadır" in report_text
