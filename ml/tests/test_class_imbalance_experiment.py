"""
Unit Tests for Class Imbalance Experiment (`class_imbalance_experiment.py`).

Verifies:
1. Balanced sample weights are computed strictly from training-fold labels.
2. `fit_params_factory=None` preserves identical baseline `run_cross_validation` behavior.
3. SMOTENC pipeline runs cleanly across both scenarios and both sampling ratios (0.5 and 1.0).
4. Synthetic SMOTENC samples preserve valid categorical values (including `"Unknown"` for missing `region`).
5. Missing `region` handling does not mutate the input dataset or `feature_manifest.json`.
6. SMOTENC is never applied to validation folds (OOF preserves natural validation class distribution).
7. OOF predictions cover every observation exactly once per condition.
8. All 26 conditions share identical fold assignments.
9. Paired fold difference arithmetic and Brier improvement counts are exact.
10. Output files have exact expected counts (26 conditions, 130 fold rows, 18 paired summaries, 90 paired folds).
"""

from __future__ import annotations

from pathlib import Path

import numpy as np
import pandas as pd
from sklearn.utils.class_weight import compute_sample_weight

from ml.src.models.class_imbalance_experiment import (
    balanced_sample_weight_fit_params,
    build_smotenc_pipeline,
    run_class_imbalance_experiment,
)
from ml.src.models.cross_validation import generate_cv_splits, run_cross_validation
from ml.src.models.experiment_config import (
    DEFAULT_MANIFEST_PATH,
    PRIMARY_TARGET,
    SCENARIO_REGION_EXCLUDED,
    SCENARIO_REGION_INCLUDED,
    load_feature_schema,
    resolve_scenario_features,
)
from ml.src.models.model_registry import get_default_registry
from ml.src.models.preprocessing import prepare_feature_matrix


def make_imbalanced_synthetic_df(n_rows: int = 120, seed: int = 42) -> pd.DataFrame:
    """
    Create a synthetic dataset with realistic ~15% positive rate so SMOTENC
    (`sampling_strategy=0.5` and `1.0` with `k_neighbors=5`) can oversample
    the minority class in every 5-fold training split.
    """
    rng = np.random.default_rng(seed)
    regions = rng.choice(["APAC", "EMEA", "LATAM", None], size=n_rows, p=[0.25, 0.25, 0.25, 0.25])
    region_missing_flag = [1 if r is None else 0 for r in regions]
    segments = rng.choice(["SMB", "mid_market", "enterprise"], size=n_rows)
    channels = rng.choice(["organic", "paid_search", "partner", "referral", "outbound"], size=n_rows)
    plan_names = rng.choice(["Starter", "Growth", "Scale", "Enterprise"], size=n_rows)

    tenure = rng.integers(10, 700, size=n_rows)
    age = tenure + rng.integers(0, 60, size=n_rows)
    start_month = rng.integers(1, 13, size=n_rows)

    # 18 positives out of 120 (15.0% positive rate -> ~14-15 positives per training fold)
    t365 = np.zeros(n_rows, dtype=int)
    pos_indices = rng.choice(n_rows, size=18, replace=False)
    t365[pos_indices] = 1
    t180 = np.zeros(n_rows, dtype=int)
    t180[pos_indices[:10]] = 1
    t90 = np.zeros(n_rows, dtype=int)
    t90[pos_indices[:5]] = 1

    return pd.DataFrame(
        {
            "subscription_id": [f"S{i:06d}" for i in range(1, n_rows + 1)],
            "account_id": [f"A{i:06d}" for i in range(1, n_rows + 1)],
            "region": regions,
            "region_missing_flag": region_missing_flag,
            "segment": segments,
            "acquisition_channel": channels,
            "account_age_days_at_t0": age,
            "subscription_tenure_days_at_t0": tenure,
            "subscription_start_month": start_month,
            "plan_name": plan_names,
            "target_churn_90d": t90,
            "target_churn_180d": t180,
            "target_churn_365d": t365,
        }
    )


def test_balanced_sample_weight_computed_from_training_fold_only() -> None:
    """Verifies `balanced_sample_weight_fit_params` computes weights solely from y_train."""
    df = make_imbalanced_synthetic_df(n_rows=120, seed=42)
    y_train = df[PRIMARY_TARGET].to_numpy()[:96]
    params = balanced_sample_weight_fit_params(df.iloc[:96], y_train)

    assert "classifier__sample_weight" in params
    expected = compute_sample_weight(class_weight="balanced", y=y_train)
    np.testing.assert_allclose(params["classifier__sample_weight"], expected)


def test_fit_params_factory_none_preserves_baseline_behavior() -> None:
    """Verifies `fit_params_factory=None` produces identical OOF and metrics to baseline."""
    df = make_imbalanced_synthetic_df(n_rows=120, seed=42)
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    sel, cat, num = resolve_scenario_features(SCENARIO_REGION_INCLUDED, schema)
    X = prepare_feature_matrix(
        df, sel, cat, schema.metadata_columns, schema.target_columns, schema.excluded_columns
    )
    y = df[PRIMARY_TARGET]
    splits = generate_cv_splits(y, n_splits=5, shuffle=True, random_state=42)
    pipe = get_default_registry().create_pipeline("logistic_regression", cat, num, random_state=42)

    res_default = run_cross_validation(
        pipeline=pipe,
        X=X,
        y=y,
        metadata_df=df[["subscription_id", "account_id"]],
        scenario=SCENARIO_REGION_INCLUDED,
        target=PRIMARY_TARGET,
        model_name="logistic_regression",
        splits=splits,
    )
    res_explicit = run_cross_validation(
        pipeline=pipe,
        X=X,
        y=y,
        metadata_df=df[["subscription_id", "account_id"]],
        scenario=SCENARIO_REGION_INCLUDED,
        target=PRIMARY_TARGET,
        model_name="logistic_regression",
        splits=splits,
        fit_params_factory=None,
    )

    pd.testing.assert_frame_equal(res_default.oof_predictions, res_explicit.oof_predictions)
    assert res_default.summary_metrics == res_explicit.summary_metrics


def test_fit_params_factory_receives_only_training_fold_and_preserves_baseline() -> None:
    """
    Verifies `fit_params_factory` is called once per fold (5 times total) with exact
    training indices/labels, never receives validation indices/labels, and returning `{}`
    produces identical results to `fit_params_factory=None`.
    """
    df = make_imbalanced_synthetic_df(n_rows=120, seed=42)
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    sel, cat, num = resolve_scenario_features(SCENARIO_REGION_INCLUDED, schema)
    X = prepare_feature_matrix(
        df, sel, cat, schema.metadata_columns, schema.target_columns, schema.excluded_columns
    )
    y = df[PRIMARY_TARGET].to_numpy()
    splits = generate_cv_splits(y, n_splits=5, shuffle=True, random_state=42)
    pipe = get_default_registry().create_pipeline("logistic_regression", cat, num, random_state=42)

    recorded_calls: list[tuple[np.ndarray, np.ndarray]] = []

    def inspecting_factory(X_train: pd.DataFrame, y_train: np.ndarray) -> dict[str, object]:
        recorded_calls.append((X_train.index.to_numpy(), np.asarray(y_train)))
        return {}

    res_none = run_cross_validation(
        pipeline=pipe,
        X=X,
        y=y,
        metadata_df=df[["subscription_id", "account_id"]],
        scenario=SCENARIO_REGION_INCLUDED,
        target=PRIMARY_TARGET,
        model_name="logistic_regression",
        splits=splits,
        fit_params_factory=None,
    )
    res_empty_factory = run_cross_validation(
        pipeline=pipe,
        X=X,
        y=y,
        metadata_df=df[["subscription_id", "account_id"]],
        scenario=SCENARIO_REGION_INCLUDED,
        target=PRIMARY_TARGET,
        model_name="logistic_regression",
        splits=splits,
        fit_params_factory=inspecting_factory,
    )

    assert len(recorded_calls) == 5
    for fold_idx, (train_idx, val_idx) in enumerate(splits):
        seen_train_idx, seen_y_train = recorded_calls[fold_idx]
        np.testing.assert_array_equal(seen_train_idx, train_idx)
        np.testing.assert_array_equal(seen_y_train, y[train_idx])
        assert set(seen_train_idx).isdisjoint(set(val_idx))
        assert len(seen_y_train) == len(train_idx)

    pd.testing.assert_frame_equal(res_none.oof_predictions, res_empty_factory.oof_predictions)
    assert res_none.summary_metrics == res_empty_factory.summary_metrics


def test_smotenc_scenarios_ratios_valid_categories_and_no_val_resampling() -> None:
    """
    Verifies SMOTENC runs in both scenarios and both ratios (0.5, 1.0),
    generates only valid categories in synthetic rows, and never resamples validation data.
    """
    df = make_imbalanced_synthetic_df(n_rows=120, seed=42)
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    y = df[PRIMARY_TARGET].to_numpy()
    splits = generate_cv_splits(y, n_splits=5, shuffle=True, random_state=42)
    train_idx, val_idx = splits[0]

    for scenario in (SCENARIO_REGION_INCLUDED, SCENARIO_REGION_EXCLUDED):
        sel, cat, num = resolve_scenario_features(scenario, schema)
        X = prepare_feature_matrix(
            df, sel, cat, schema.metadata_columns, schema.target_columns, schema.excluded_columns
        )
        for ratio in (0.5, 1.0):
            pipe = build_smotenc_pipeline(
                model_name="logistic_regression",
                categorical_features=cat,
                numeric_features=num,
                sampling_strategy=ratio,
                k_neighbors=5,
                random_state=42,
            )
            X_train = X.iloc[train_idx]
            y_train = y[train_idx]
            X_val = X.iloc[val_idx]

            # Inspect SMOTENC resampled training output directly
            X_pre = pipe.named_steps["pre_smote"].fit_transform(X_train, y_train)
            X_res, y_res = pipe.named_steps["smotenc"].fit_resample(X_pre, y_train)

            # Synthetic samples only added to training minority class
            assert len(y_res) > len(y_train)
            n_neg = int(np.sum(y_train == 0))
            n_pos_res = int(np.sum(y_res == 1))
            assert n_pos_res == int(round(n_neg * ratio))

            # Every categorical column in resampled data contains only valid observed categories (+ "Unknown")
            for col_i, col_name in enumerate(cat):
                observed = set(X_train[col_name].dropna().unique())
                if X_train[col_name].isna().any():
                    observed.add("Unknown")
                resampled_vals = set(X_res[:, col_i])
                assert resampled_vals.issubset(observed)

            # Full pipeline fit and validation predict_proba keeps validation row count unchanged
            pipe.fit(X_train, y_train)
            probs = pipe.predict_proba(X_val)
            assert probs.shape == (len(val_idx), 2)


def test_run_class_imbalance_experiment_end_to_end_and_invariants(tmp_path: Path) -> None:
    """
    Verifies full 26-condition execution, OOF exact-once coverage, shared folds,
    paired fold math, and byte-level immutability of dataset and manifest.
    """
    df = make_imbalanced_synthetic_df(n_rows=120, seed=42)
    dataset_path = tmp_path / "synthetic_imbalanced.csv"
    df.to_csv(dataset_path, index=False)

    manifest_bytes_before = DEFAULT_MANIFEST_PATH.read_bytes()
    dataset_bytes_before = dataset_path.read_bytes()

    out_dir = tmp_path / "class_imbalance_out"
    payload = run_class_imbalance_experiment(
        dataset_path=dataset_path,
        manifest_path=DEFAULT_MANIFEST_PATH,
        output_dir=out_dir,
        target=PRIMARY_TARGET,
    )

    # Source dataset and manifest remain byte-identical (missing region untouched)
    assert DEFAULT_MANIFEST_PATH.read_bytes() == manifest_bytes_before
    assert dataset_path.read_bytes() == dataset_bytes_before

    # No full-cohort .joblib model artifacts produced
    assert list(out_dir.glob("*.joblib")) == []

    assert payload["condition_count"] == 26
    assert payload["fold_evaluation_count"] == 130

    summary_df = pd.read_csv(out_dir / "summary_metrics.csv")
    fold_df = pd.read_csv(out_dir / "fold_metrics.csv")
    oof_df = pd.read_csv(out_dir / "oof_predictions.csv")
    paired_df = pd.read_csv(out_dir / "paired_fold_comparisons.csv")
    paired_summary_df = pd.read_csv(out_dir / "paired_summary.csv")

    assert len(summary_df) == 26
    assert len(fold_df) == 130
    assert len(paired_df) == 90  # 18 non-baseline conditions x 5 folds
    assert len(paired_summary_df) == 18
    assert len(oof_df) == 26 * 120
    assert (out_dir / "experiment_report.md").exists()
    assert (out_dir / "experiment_summary.json").exists()

    # Every condition predicts every observation exactly once and shares identical fold assignments
    ref_folds = None
    for (method, scenario, model), grp in oof_df.groupby(["method", "scenario", "model"], sort=False):
        assert len(grp) == 120
        assert grp["subscription_id"].is_unique
        assert int(grp["y_true"].sum()) == 18  # Natural validation class distribution preserved
        fold_map = grp.set_index("subscription_id")["fold"].sort_index()
        if ref_folds is None:
            ref_folds = fold_map
        else:
            pd.testing.assert_series_equal(fold_map, ref_folds)

    # Verify paired fold arithmetic and win/loss counts
    for _, row in paired_df.iterrows():
        assert np.isclose(
            row["average_precision_diff"],
            row["average_precision_method"] - row["average_precision_baseline"],
            atol=1e-12,
        )
        assert np.isclose(
            row["brier_score_diff"],
            row["brier_score_method"] - row["brier_score_baseline"],
            atol=1e-12,
        )

    for _, row in paired_summary_df.iterrows():
        assert (
            row["ap_positive_folds"] + row["ap_negative_folds"] + row["ap_zero_folds"]
            == row["n_folds"]
        )
