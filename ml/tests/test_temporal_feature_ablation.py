"""
Unit Tests for Independent Temporal Feature Ablation (`temporal_feature_ablation.py`).

Verifies:
1. Variant feature resolution (`variant_a_both`, `variant_b_account_age_only`, `variant_c_subscription_tenure_only`).
2. Complete execution across 3 variants x 2 scenarios x 4 models = 24 combinations (120 fold rows).
3. Deterministic shared CV splits fingerprint across all runs.
4. Paired fold comparison calculations (`ap_diff`, `roc_auc_diff`, `brier_score_diff`, win/loss counts).
5. Byte-level immutability of `feature_manifest.json` and the input dataset, exclusion of metadata IDs (`subscription_id`, `account_id`) from selected features, and preservation of temporal feature distinctions across variants.
"""

from __future__ import annotations

from pathlib import Path

import numpy as np
import pandas as pd

from ml.src.models.experiment_config import (
    DEFAULT_MANIFEST_PATH,
    PRIMARY_TARGET,
    SCENARIO_REGION_EXCLUDED,
    SCENARIO_REGION_INCLUDED,
    load_feature_schema,
)
from ml.src.models.temporal_feature_ablation import (
    ACCOUNT_AGE_COL,
    SUBSCRIPTION_TENURE_COL,
    TEMPORAL_VARIANTS,
    compute_splits_fingerprint,
    resolve_variant_features,
    run_temporal_feature_ablation,
)
from ml.tests.test_models import make_synthetic_modeling_df


def test_resolve_variant_features_counts_and_exclusions() -> None:
    """Verifies exact feature counts and column exclusions for all 3 variants and 2 scenarios."""
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)

    expected_counts = {
        "variant_a_both": {SCENARIO_REGION_INCLUDED: (7, 4, 3), SCENARIO_REGION_EXCLUDED: (6, 3, 3)},
        "variant_b_account_age_only": {SCENARIO_REGION_INCLUDED: (6, 4, 2), SCENARIO_REGION_EXCLUDED: (5, 3, 2)},
        "variant_c_subscription_tenure_only": {SCENARIO_REGION_INCLUDED: (6, 4, 2), SCENARIO_REGION_EXCLUDED: (5, 3, 2)},
    }

    for variant in TEMPORAL_VARIANTS:
        for scenario, (exp_total, exp_cat, exp_num) in expected_counts[variant.key].items():
            sel, cat, num = resolve_variant_features(scenario, variant, schema)
            assert len(sel) == exp_total
            assert len(cat) == exp_cat
            assert len(num) == exp_num
            assert set(sel) == set(cat) | set(num)
            for dropped in variant.dropped_temporal_features:
                assert dropped not in sel
                assert dropped not in num

    # Explicit checks for B and C
    sel_b, _, _ = resolve_variant_features(SCENARIO_REGION_INCLUDED, TEMPORAL_VARIANTS[1], schema)
    assert ACCOUNT_AGE_COL in sel_b
    assert SUBSCRIPTION_TENURE_COL not in sel_b

    sel_c, _, _ = resolve_variant_features(SCENARIO_REGION_INCLUDED, TEMPORAL_VARIANTS[2], schema)
    assert SUBSCRIPTION_TENURE_COL in sel_c
    assert ACCOUNT_AGE_COL not in sel_c


def test_run_temporal_feature_ablation_end_to_end_synthetic(tmp_path: Path) -> None:
    """
    Verifies full 3x2x4 ablation run, paired fold math, deterministic CV splits,
    byte-level manifest/dataset immutability, metadata exclusion, and variant temporal feature distinction.
    """
    df = make_synthetic_modeling_df(n_rows=100, seed=42)
    dataset_path = tmp_path / "synthetic_modeling.csv"
    df.to_csv(dataset_path, index=False)

    manifest_bytes_before = DEFAULT_MANIFEST_PATH.read_bytes()
    dataset_bytes_before = dataset_path.read_bytes()

    out_dir = tmp_path / "ablation_out"
    payload = run_temporal_feature_ablation(
        dataset_path=dataset_path,
        manifest_path=DEFAULT_MANIFEST_PATH,
        output_dir=out_dir,
        target=PRIMARY_TARGET,
    )

    assert DEFAULT_MANIFEST_PATH.read_bytes() == manifest_bytes_before
    assert dataset_path.read_bytes() == dataset_bytes_before

    # Verify metadata IDs are excluded and each variant preserves expected temporal feature distinction
    variant_configs = payload["variant_configs"]
    assert len(variant_configs) == 6  # 3 variants x 2 scenarios
    for vc in variant_configs:
        selected = set(vc["selected_features"])
        assert "subscription_id" not in selected
        assert "account_id" not in selected
        if vc["variant"] == "variant_a_both":
            assert ACCOUNT_AGE_COL in selected
            assert SUBSCRIPTION_TENURE_COL in selected
        elif vc["variant"] == "variant_b_account_age_only":
            assert ACCOUNT_AGE_COL in selected
            assert SUBSCRIPTION_TENURE_COL not in selected
        elif vc["variant"] == "variant_c_subscription_tenure_only":
            assert SUBSCRIPTION_TENURE_COL in selected
            assert ACCOUNT_AGE_COL not in selected
        else:
            raise AssertionError(f"Unexpected variant key: {vc['variant']}")

    assert payload["dataset_row_count"] == 100
    assert payload["target"] == PRIMARY_TARGET
    assert len(payload["summary_metrics"]) == 24  # 3 variants x 2 scenarios x 4 models

    summary_df = pd.read_csv(out_dir / "summary_metrics.csv")
    fold_df = pd.read_csv(out_dir / "fold_metrics.csv")
    paired_df = pd.read_csv(out_dir / "paired_fold_comparisons.csv")
    paired_summary_df = pd.read_csv(out_dir / "paired_summary.csv")

    assert len(summary_df) == 24
    assert len(fold_df) == 120  # 24 combinations x 5 folds
    assert len(paired_df) == 80  # 2 comparisons (B vs A, C vs A) x 2 scenarios x 4 models x 5 folds
    assert len(paired_summary_df) == 16  # 2 comparisons x 2 scenarios x 4 models

    # Verify paired fold arithmetic
    for _, row in paired_df.iterrows():
        assert np.isclose(row["ap_diff"], row["ap_variant"] - row["ap_baseline"], atol=1e-12)
        assert np.isclose(row["roc_auc_diff"], row["roc_auc_variant"] - row["roc_auc_baseline"], atol=1e-12)
        assert np.isclose(
            row["brier_score_diff"], row["brier_score_variant"] - row["brier_score_baseline"], atol=1e-12
        )

    # Verify win/loss/tie counts sum to n_folds (5)
    for _, row in paired_summary_df.iterrows():
        assert (
            row["ap_positive_folds"] + row["ap_negative_folds"] + row["ap_zero_folds"]
            == row["n_folds"]
        )

    # Verify deterministic splits fingerprint across repeated call
    out_dir_2 = tmp_path / "ablation_out_2"
    payload_2 = run_temporal_feature_ablation(
        dataset_path=dataset_path,
        manifest_path=DEFAULT_MANIFEST_PATH,
        output_dir=out_dir_2,
        target=PRIMARY_TARGET,
    )
    assert payload["cv_config"]["splits_fingerprint"] == payload_2["cv_config"]["splits_fingerprint"]
    assert compute_splits_fingerprint([(np.array([0, 1]), np.array([2, 3]))]) != payload["cv_config"]["splits_fingerprint"]
