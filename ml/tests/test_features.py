"""
Unit Tests for Point-in-Time Safe Feature Engineering & Modeling Dataset.

Verifies:
1. Cohort inclusion rules strictly produce 1,242 active subscriptions at T0 (2024-12-31).
2. Subscription ID and Account ID uniqueness and 1:1 mapping in cohort.
3. Pre-T0 churned and post-T0 started subscriptions are excluded.
4. Target distributions for 90d, 180d, and 365d match verified counts (56, 108, 182).
5. Monotonic hierarchy across churn targets (t90 <= t180 <= t365).
6. Synthetic boundary tests for exact window boundaries and right-censoring.
7. Strict exclusion of target leakage features (ended_at, status, churn, tenure_days).
8. Separation of metadata IDs from feature columns in manifest and dataset.
9. Region missing flag consistency with NULL region values.
10. Plan join integrity and proper renaming without row multiplication.
11. Accurate calculation and non-negativity of account age and subscription tenure.
12. Strict exclusion of unverified fields (seats, mrr) and billing aggregates.
13. Invariance to post-T0 invoice and payment mutations.
14. Deterministic sorting by subscription_id and pipeline reproducibility.
15. Validation errors triggered on invalid negative tenure or age.
"""

from pathlib import Path
import json
import pandas as pd
import pytest

from ml.src.features.build_features import (
    FeaturePipeline,
    OBSERVATION_DATE,
    DATASET_CUTOFF_DATE,
    DEFAULT_MODELING_OUTPUT_DIR,
    DEFAULT_REPORTS_DIR,
    DEFAULT_PROCESSED_TABLES_DIR,
)


@pytest.fixture(scope="module")
def feature_pipeline() -> FeaturePipeline:
    return FeaturePipeline()


@pytest.fixture(scope="module")
def pipeline_summary(feature_pipeline: FeaturePipeline) -> dict:
    return feature_pipeline.run()


@pytest.fixture(scope="module")
def modeling_dataset(pipeline_summary: dict) -> pd.DataFrame:
    csv_path = Path(pipeline_summary["output_csv_path"])
    assert csv_path.exists(), f"Modeling CSV not found at {csv_path}"
    return pd.read_csv(csv_path)


@pytest.fixture(scope="module")
def feature_manifest() -> dict:
    manifest_path = DEFAULT_REPORTS_DIR / "feature_manifest.json"
    assert manifest_path.exists(), f"Feature manifest not found at {manifest_path}"
    with open(manifest_path, "r", encoding="utf-8") as f:
        return json.load(f)


@pytest.fixture(scope="module")
def clean_tables(feature_pipeline: FeaturePipeline) -> dict[str, pd.DataFrame]:
    return feature_pipeline.load_clean_tables()


def test_cohort_row_count_and_partition_sum(
    modeling_dataset: pd.DataFrame, pipeline_summary: dict, clean_tables: dict[str, pd.DataFrame]
) -> None:
    """Verifies that cohort has exactly 1,242 rows and partition matches 2,000 subscriptions."""
    assert len(modeling_dataset) == 1242
    stats = pipeline_summary["cohort_statistics"]
    assert stats["included_in_cohort"] == 1242
    assert stats["excluded_ended_on_or_before_t0"] == 186
    assert stats["excluded_started_after_t0"] == 571
    assert stats["excluded_missing_started_at"] == 1
    assert stats["total_subscriptions"] == 2000

    subs_df = clean_tables["subscriptions"]
    assert len(subs_df) == 2000


def test_subscription_and_account_id_uniqueness(modeling_dataset: pd.DataFrame) -> None:
    """Verifies that subscription_id and account_id are strictly unique (1:1 grain)."""
    assert modeling_dataset["subscription_id"].nunique() == 1242
    assert modeling_dataset["account_id"].nunique() == 1242
    assert modeling_dataset["subscription_id"].is_unique
    assert modeling_dataset["account_id"].is_unique


def test_no_pre_t0_churned_or_post_t0_started_in_cohort(
    modeling_dataset: pd.DataFrame, clean_tables: dict[str, pd.DataFrame]
) -> None:
    """Verifies that no subscriptions ended <= T0 or started > T0 enter the cohort."""
    subs = clean_tables["subscriptions"].set_index("subscription_id")
    cohort_ids = modeling_dataset["subscription_id"].tolist()

    cohort_subs = subs.loc[cohort_ids]

    # started_at must not be null and must be <= T0
    assert cohort_subs["started_at"].notna().all(), "Cohort must not contain missing started_at"
    assert (cohort_subs["started_at"] <= OBSERVATION_DATE).all(), "Cohort contains subscriptions started after T0!"

    # ended_at must be either null or > T0
    ended = cohort_subs["ended_at"].dropna()
    assert (ended > OBSERVATION_DATE).all(), "Cohort contains subscriptions that ended on or before T0!"


def test_target_distributions_match_expected(modeling_dataset: pd.DataFrame) -> None:
    """Verifies target distributions against expected counts on verified dataset."""
    t90_pos = int(modeling_dataset["target_churn_90d"].sum())
    t90_neg = len(modeling_dataset) - t90_pos
    assert t90_pos == 56
    assert t90_neg == 1186

    t180_pos = int(modeling_dataset["target_churn_180d"].sum())
    t180_neg = len(modeling_dataset) - t180_pos
    assert t180_pos == 108
    assert t180_neg == 1134

    t365_pos = int(modeling_dataset["target_churn_365d"].sum())
    t365_neg = len(modeling_dataset) - t365_pos
    assert t365_pos == 182
    assert t365_neg == 1060


def test_target_hierarchy_and_monotonicity(modeling_dataset: pd.DataFrame) -> None:
    """Verifies logical hierarchy: target_churn_90d <= target_churn_180d <= target_churn_365d."""
    t90 = modeling_dataset["target_churn_90d"]
    t180 = modeling_dataset["target_churn_180d"]
    t365 = modeling_dataset["target_churn_365d"]

    assert (t90 <= t180).all(), "Hierarchy violation: 90d churn must be a subset of 180d churn"
    assert (t180 <= t365).all(), "Hierarchy violation: 180d churn must be a subset of 365d churn"


def test_synthetic_target_window_boundaries_and_inclusion(feature_pipeline: FeaturePipeline) -> None:
    """
    Tests synthetic boundary conditions:
    - Churn on exact window boundary dates must be positive.
    - Churn the day after boundary date must be 0.
    - Subscriptions ended on or before T0 are excluded.
    - NULL ended_at evaluates to 0 across all horizons.
    """
    synthetic_subs = pd.DataFrame([
        # S1: Ends on T0 (excluded from cohort)
        {"subscription_id": "S1", "account_id": "A1", "plan_id": "PLN_GROWTH", "started_at": "2024-01-01", "ended_at": "2024-12-31", "status": "cancelled", "seats": 10, "mrr": 199.0},
        # S2: Active, ends 2025-01-01 -> 90d=1, 180d=1, 365d=1
        {"subscription_id": "S2", "account_id": "A2", "plan_id": "PLN_GROWTH", "started_at": "2024-01-01", "ended_at": "2025-01-01", "status": "cancelled", "seats": 10, "mrr": 199.0},
        # S3: Ends on 90d boundary 2025-03-31 -> 90d=1, 180d=1, 365d=1
        {"subscription_id": "S3", "account_id": "A3", "plan_id": "PLN_GROWTH", "started_at": "2024-01-01", "ended_at": "2025-03-31", "status": "cancelled", "seats": 10, "mrr": 199.0},
        # S4: Ends on 2025-04-01 (day after 90d) -> 90d=0, 180d=1, 365d=1
        {"subscription_id": "S4", "account_id": "A4", "plan_id": "PLN_GROWTH", "started_at": "2024-01-01", "ended_at": "2025-04-01", "status": "cancelled", "seats": 10, "mrr": 199.0},
        # S5: Ends on 180d boundary 2025-06-29 -> 90d=0, 180d=1, 365d=1
        {"subscription_id": "S5", "account_id": "A5", "plan_id": "PLN_GROWTH", "started_at": "2024-01-01", "ended_at": "2025-06-29", "status": "cancelled", "seats": 10, "mrr": 199.0},
        # S6: Ends on 2025-06-30 (day after 180d) -> 90d=0, 180d=0, 365d=1
        {"subscription_id": "S6", "account_id": "A6", "plan_id": "PLN_GROWTH", "started_at": "2024-01-01", "ended_at": "2025-06-30", "status": "cancelled", "seats": 10, "mrr": 199.0},
        # S7: Ends on 365d boundary 2025-12-31 -> 90d=0, 180d=0, 365d=1
        {"subscription_id": "S7", "account_id": "A7", "plan_id": "PLN_GROWTH", "started_at": "2024-01-01", "ended_at": "2025-12-31", "status": "cancelled", "seats": 10, "mrr": 199.0},
        # S8: NULL ended_at (active through whole period) -> 90d=0, 180d=0, 365d=0
        {"subscription_id": "S8", "account_id": "A8", "plan_id": "PLN_GROWTH", "started_at": "2024-01-01", "ended_at": None, "status": "active", "seats": 10, "mrr": 199.0},
    ])

    cohort_df, stats = feature_pipeline.create_modeling_cohort(synthetic_subs)
    # S1 should be excluded
    assert len(cohort_df) == 7
    assert "S1" not in cohort_df["subscription_id"].values
    assert stats.excluded_ended_on_or_before_t0 == 1

    horizons = {"90d": "2025-03-31", "180d": "2025-06-29", "365d": "2025-12-31"}
    targets_df, _ = feature_pipeline.compute_target_variables(cohort_df, horizons)
    targets_df = targets_df.set_index("subscription_id")

    # S2: 2025-01-01
    assert targets_df.loc["S2", "target_churn_90d"] == 1
    assert targets_df.loc["S2", "target_churn_180d"] == 1
    assert targets_df.loc["S2", "target_churn_365d"] == 1

    # S3: 2025-03-31 (exact boundary for 90d)
    assert targets_df.loc["S3", "target_churn_90d"] == 1
    assert targets_df.loc["S3", "target_churn_180d"] == 1
    assert targets_df.loc["S3", "target_churn_365d"] == 1

    # S4: 2025-04-01 (1 day after 90d boundary)
    assert targets_df.loc["S4", "target_churn_90d"] == 0
    assert targets_df.loc["S4", "target_churn_180d"] == 1
    assert targets_df.loc["S4", "target_churn_365d"] == 1

    # S5: 2025-06-29 (exact boundary for 180d)
    assert targets_df.loc["S5", "target_churn_90d"] == 0
    assert targets_df.loc["S5", "target_churn_180d"] == 1
    assert targets_df.loc["S5", "target_churn_365d"] == 1

    # S6: 2025-06-30 (1 day after 180d boundary)
    assert targets_df.loc["S6", "target_churn_90d"] == 0
    assert targets_df.loc["S6", "target_churn_180d"] == 0
    assert targets_df.loc["S6", "target_churn_365d"] == 1

    # S7: 2025-12-31 (exact boundary for 365d)
    assert targets_df.loc["S7", "target_churn_90d"] == 0
    assert targets_df.loc["S7", "target_churn_180d"] == 0
    assert targets_df.loc["S7", "target_churn_365d"] == 1

    # S8: NULL ended_at
    assert targets_df.loc["S8", "target_churn_90d"] == 0
    assert targets_df.loc["S8", "target_churn_180d"] == 0
    assert targets_df.loc["S8", "target_churn_365d"] == 0


def test_target_leakage_columns_strictly_excluded(
    modeling_dataset: pd.DataFrame, feature_manifest: dict
) -> None:
    """Verifies that ended_at, status, churn, tenure_days are strictly excluded from dataset and feature space."""
    forbidden = ["ended_at", "status", "churn", "tenure_days"]
    for col in forbidden:
        assert col not in modeling_dataset.columns, f"Target leakage column '{col}' found in modeling dataset!"

    excluded_manifest = {item["name"]: item for item in feature_manifest["excluded_columns"]}
    for col in forbidden:
        assert col in excluded_manifest, f"Forbidden column '{col}' missing from manifest excluded_columns!"
        assert excluded_manifest[col]["category"] == "target_leakage"


def test_metadata_columns_separated_from_features(
    modeling_dataset: pd.DataFrame, feature_manifest: dict
) -> None:
    """Verifies account_id and subscription_id are treated strictly as metadata identifiers."""
    metadata_cols = [m["name"] for m in feature_manifest["metadata_columns"]]
    feature_cols = [f["name"] for f in feature_manifest["feature_columns"]]
    target_cols = [t["name"] for t in feature_manifest["target_columns"]]

    assert "subscription_id" in metadata_cols
    assert "account_id" in metadata_cols
    assert "subscription_id" not in feature_cols
    assert "account_id" not in feature_cols

    # Check complete partition of columns
    assert set(modeling_dataset.columns) == set(metadata_cols + feature_cols + target_cols)
    assert len(metadata_cols) == 2
    assert len(feature_cols) == 8
    assert len(target_cols) == 3
    assert len(modeling_dataset.columns) == 13


def test_region_missing_flag_consistency(modeling_dataset: pd.DataFrame) -> None:
    """Verifies region_missing_flag matches region NULL state across all rows."""
    expected_flag = modeling_dataset["region"].isna().astype(int)
    assert (modeling_dataset["region_missing_flag"] == expected_flag).all()
    # In the verified cohort, missing region count is 321
    assert modeling_dataset["region_missing_flag"].sum() == 321


def test_plan_join_integrity_and_values(
    modeling_dataset: pd.DataFrame, clean_tables: dict[str, pd.DataFrame]
) -> None:
    """Verifies plan_name is joined cleanly without row fanout and matches plans table."""
    assert len(modeling_dataset) == 1242
    assert "plan_name" in modeling_dataset.columns
    assert modeling_dataset["plan_name"].notna().all()

    # Raw and redundant plan columns must NOT be present
    for col in ["monthly_price", "included_seats", "plan_monthly_price", "plan_included_seats"]:
        assert col not in modeling_dataset.columns

    # Check values match plans table
    valid_plan_names = set(clean_tables["plans"]["plan_name"].dropna().unique())
    assert set(modeling_dataset["plan_name"].unique()).issubset(valid_plan_names)


def test_age_and_tenure_calculations_and_non_negativity(
    modeling_dataset: pd.DataFrame, clean_tables: dict[str, pd.DataFrame]
) -> None:
    """Verifies account_age_days_at_t0 and subscription_tenure_days_at_t0 accuracy and >= 0."""
    subs = clean_tables["subscriptions"].set_index("subscription_id")
    accs = clean_tables["accounts"].set_index("account_id")
    t0_dt = pd.to_datetime(OBSERVATION_DATE)

    for _, row in modeling_dataset.iterrows():
        sub_id = row["subscription_id"]
        acc_id = row["account_id"]

        started_dt = pd.to_datetime(subs.loc[sub_id, "started_at"])
        created_dt = pd.to_datetime(accs.loc[acc_id, "created_at"])

        expected_tenure = (t0_dt - started_dt).days
        expected_age = (t0_dt - created_dt).days

        assert row["subscription_tenure_days_at_t0"] == expected_tenure
        assert row["account_age_days_at_t0"] == expected_age

    assert (modeling_dataset["subscription_tenure_days_at_t0"] >= 0).all()
    assert (modeling_dataset["account_age_days_at_t0"] >= 0).all()


def test_unverified_and_billing_aggregates_excluded(modeling_dataset: pd.DataFrame) -> None:
    """Verifies that MRR, seats, and billing aggregate columns are strictly excluded."""
    excluded = [
        "mrr",
        "seats",
        "additional_seats",
        "total_invoices",
        "total_payment_attempts",
        "total_payment_failures",
        "payment_failure_rate",
        "total_amount_billed",
        "total_amount_paid",
        "has_billing_data",
        "has_payment_data",
    ]
    for col in excluded:
        assert col not in modeling_dataset.columns, f"Unverified or billing column '{col}' found in dataset!"


def test_post_t0_billing_mutations_do_not_affect_features(
    feature_pipeline: FeaturePipeline, clean_tables: dict[str, pd.DataFrame]
) -> None:
    """Verifies that modifying post-T0 invoices and payments has zero effect on the modeling dataset."""
    tables_copy = {k: v.copy() for k, v in clean_tables.items()}

    # Add artificial post-T0 invoices and payments
    extra_invoices = pd.DataFrame([{
        "invoice_id": "INV_POST_T0_999",
        "subscription_id": "S000001",
        "invoice_date": "2025-05-01",
        "due_date": "2025-05-15",
        "amount_due": 9999.0,
        "invoice_status": "paid",
    }])
    tables_copy["invoices"] = pd.concat([tables_copy["invoices"], extra_invoices], ignore_index=True)

    extra_payments = pd.DataFrame([{
        "payment_id": "PAY_POST_T0_999",
        "invoice_id": "INV_POST_T0_999",
        "attempted_at": "2025-05-02",
        "payment_status": "failed",
        "amount": 9999.0,
    }])
    tables_copy["payments"] = pd.concat([tables_copy["payments"], extra_payments], ignore_index=True)

    # Run cohort and feature extraction with modified tables
    cohort_df, _ = feature_pipeline.create_modeling_cohort(tables_copy["subscriptions"])
    horizons = {"90d": "2025-03-31", "180d": "2025-06-29", "365d": "2025-12-31"}
    cohort_targets, _ = feature_pipeline.compute_target_variables(cohort_df, horizons)
    dataset_mutated = feature_pipeline.engineer_features(
        cohort_targets, tables_copy["accounts"], tables_copy["plans"]
    )

    baseline_path = DEFAULT_MODELING_OUTPUT_DIR / "churn_modeling_dataset.csv"
    baseline_df = pd.read_csv(baseline_path)

    pd.testing.assert_frame_equal(dataset_mutated, baseline_df)


def test_deterministic_ordering_and_reproducibility(
    feature_pipeline: FeaturePipeline, modeling_dataset: pd.DataFrame
) -> None:
    """Verifies that dataset is deterministically sorted by subscription_id and pipeline is reproducible."""
    sub_ids = modeling_dataset["subscription_id"].tolist()
    assert sub_ids == sorted(sub_ids), "Dataset is not deterministically sorted by subscription_id!"

    # Re-run pipeline and compare
    clean_tables = feature_pipeline.load_clean_tables()
    cohort_df, _ = feature_pipeline.create_modeling_cohort(clean_tables["subscriptions"])
    horizons, _ = feature_pipeline.validate_dates_and_censoring(clean_tables)
    cohort_targets, _ = feature_pipeline.compute_target_variables(cohort_df, horizons)
    reproduced_df = feature_pipeline.engineer_features(
        cohort_targets, clean_tables["accounts"], clean_tables["plans"]
    )

    pd.testing.assert_frame_equal(reproduced_df, modeling_dataset)


def test_negative_tenure_or_age_raises_validation_error(feature_pipeline: FeaturePipeline) -> None:
    """Verifies that negative age or tenure triggers a loud ValueError validation failure."""
    invalid_subs = pd.DataFrame([{
        "subscription_id": "S_ERR",
        "account_id": "A_ERR",
        "plan_id": "PLN_GROWTH",
        "started_at": "2025-01-05",  # Started after T0, but forced into engineer_features
        "ended_at": None,
        "target_churn_90d": 0,
        "target_churn_180d": 0,
        "target_churn_365d": 0,
    }])
    accounts = pd.DataFrame([{
        "account_id": "A_ERR",
        "created_at": "2024-01-01",
        "region": "EMEA",
        "segment": "SMB",
        "acquisition_channel": "organic",
    }])
    plans = pd.DataFrame([{
        "plan_id": "PLN_GROWTH",
        "plan_name": "Growth",
        "monthly_price": 199.0,
        "included_seats": 20,
    }])

    with pytest.raises(ValueError, match="Negative subscription tenure detected"):
        feature_pipeline.engineer_features(invalid_subs, accounts, plans)


def test_plan_features_temporal_reliability_assumed(
    modeling_dataset: pd.DataFrame, feature_manifest: dict
) -> None:
    """
    Verifies that plan_name is classified as 'assumed' in the manifest, with explicit
    explanations of missing historical logs, while remaining present in the modeling feature matrix.
    """
    feature_dict = {f["name"]: f for f in feature_manifest["feature_columns"]}
    plan_cols = ["plan_name"]

    for col in plan_cols:
        assert col in modeling_dataset.columns, f"{col} must remain present in modeling dataset"
        assert col in feature_dict, f"{col} must be in manifest feature_columns"
        feat = feature_dict[col]
        assert feat["temporal_reliability"] == "assumed", (
            f"{col} temporal_reliability must be 'assumed' due to lack of historical plan change logs"
        )
        # Check that description documents the assumption
        assert "assumed" in feat["description"].lower() or "invariant" in feat["description"].lower()


def test_other_features_temporal_reliability_preserved(feature_manifest: dict) -> None:
    """Verifies that non-plan feature classifications remain appropriately classified."""
    feature_dict = {f["name"]: f for f in feature_manifest["feature_columns"]}

    # Verified features
    verified_cols = [
        "acquisition_channel",
        "account_age_days_at_t0",
        "subscription_tenure_days_at_t0",
        "subscription_start_month",
    ]
    for col in verified_cols:
        assert feature_dict[col]["temporal_reliability"] == "verified", f"{col} must remain 'verified'"

    # Assumed features
    assumed_cols = ["region", "region_missing_flag", "segment"]
    for col in assumed_cols:
        assert feature_dict[col]["temporal_reliability"] == "assumed", f"{col} must remain 'assumed'"


def test_v1_1_excluded_features_absent_and_documented(
    modeling_dataset: pd.DataFrame, feature_manifest: dict
) -> None:
    """
    Verifies that v1.0.0 dropped features and rejected lag feature are absent from the
    modeling dataset and feature_columns, and that the 4 dropped features are documented
    in manifest excluded_columns with version 1.1.0.
    """
    assert feature_manifest["version"] == "1.1.0"

    dropped_v1_cols = [
        "account_created_at_missing_flag",
        "subscription_start_quarter",
        "plan_monthly_price",
        "plan_included_seats",
    ]
    feature_names = {f["name"] for f in feature_manifest["feature_columns"]}
    excluded_manifest = {item["name"]: item for item in feature_manifest["excluded_columns"]}

    for col in dropped_v1_cols:
        assert col not in modeling_dataset.columns, f"Dropped feature '{col}' must not be in modeling dataset"
        assert col not in feature_names, f"Dropped feature '{col}' must not be in manifest feature_columns"
        assert col in excluded_manifest, f"Dropped feature '{col}' must be documented in manifest excluded_columns"
        assert excluded_manifest[col].get("category")
        assert excluded_manifest[col].get("reason")

    assert "account_to_subscription_lag_days" not in modeling_dataset.columns
    assert "account_to_subscription_lag_days" not in feature_names


def test_feature_metadata_target_counts_and_dataset_shape(
    modeling_dataset: pd.DataFrame, pipeline_summary: dict
) -> None:
    """Verifies that the modeling dataset retains exact counts: 2 metadata, 8 features, 3 targets (1,242 x 13)."""
    assert len(modeling_dataset) == 1242
    assert len(modeling_dataset.columns) == 13
    assert pipeline_summary["version"] == "1.1.0"
    assert pipeline_summary["feature_counts"]["metadata_columns"] == 2
    assert pipeline_summary["feature_counts"]["feature_columns"] == 8
    assert pipeline_summary["feature_counts"]["target_columns"] == 3
    assert pipeline_summary["feature_counts"]["total_columns"] == 13


def test_horizon_exceeding_declared_cutoff_raises_error(clean_tables: dict[str, pd.DataFrame]) -> None:
    """Verifies that configuring a horizon exceeding declared cutoff date raises ValueError."""
    # 400 days from 2024-12-31 is 2026-02-04, which exceeds 2025-12-31
    pipeline_invalid = FeaturePipeline(horizons_days=[90, 180, 400])
    with pytest.raises(ValueError, match="exceeds declared dataset coverage end date"):
        pipeline_invalid.validate_dates_and_censoring(clean_tables)


def test_observed_max_event_before_cutoff_does_not_raise_error(
    feature_pipeline: FeaturePipeline, clean_tables: dict[str, pd.DataFrame]
) -> None:
    """
    Verifies that observed max ended_at being 2025-12-30 (1 day before cutoff 2025-12-31)
    does NOT trigger a false failure, distinguishing observed events from declared coverage.
    """
    horizons, cov = feature_pipeline.validate_dates_and_censoring(clean_tables)
    assert cov.coverage_end_date == "2025-12-31"
    assert cov.observed_max_ended_at == "2025-12-30"
    assert cov.observed_max_ended_at != cov.coverage_end_date
    assert cov.coverage_basis == "declared_by_source"
    assert cov.independently_verified is False


def test_source_coverage_manifest_structure_and_assumptions(feature_manifest: dict) -> None:
    """Verifies that source_coverage in manifest separates declared coverage from observed event bounds."""
    assert "source_coverage" in feature_manifest
    cov = feature_manifest["source_coverage"]

    assert cov["coverage_start_date"] == "2023-01-01"
    assert cov["coverage_end_date"] == "2025-12-31"
    assert cov["coverage_basis"] == "declared_by_source"
    assert cov["independently_verified"] is False
    assert cov["observed_max_started_at"] == "2025-10-25"
    assert cov["observed_max_ended_at"] == "2025-12-30"
    assert "label_observability_assumption" in cov
    assert "right-censoring" in cov["label_observability_assumption"].lower()


def test_reports_and_manifests_contain_no_absolute_paths(pipeline_summary: dict) -> None:
    """Verifies that all generated reports, manifest, and summary files contain only portable relative paths."""
    summary_path = DEFAULT_REPORTS_DIR / "modeling_dataset_summary.json"
    manifest_path = DEFAULT_REPORTS_DIR / "feature_manifest.json"
    report_path = DEFAULT_REPORTS_DIR / "modeling_dataset_report.md"

    for p in [summary_path, manifest_path, report_path]:
        content = p.read_text(encoding="utf-8")
        assert "/home/" not in content, f"Absolute path found in {p.name}"
        assert "/Users/" not in content, f"macOS absolute path found in {p.name}"
        assert "C:\\" not in content, f"Windows absolute path found in {p.name}"

    # Verify summary relative path fields
    assert pipeline_summary["output_csv_path"] == "ml/data/processed/modeling/churn_modeling_dataset.csv"
    assert pipeline_summary["manifest_path"] == "ml/reports/modeling/feature_manifest.json"
    assert pipeline_summary["source_tables_dir"] == "ml/data/processed/tables"


def test_build_dataset_in_memory_does_not_write_files(tmp_path: Path) -> None:
    """Verifies FeaturePipeline.build_dataset() returns structured results without writing files."""
    out_dir = tmp_path / "out"
    rep_dir = tmp_path / "reports"
    pipeline = FeaturePipeline(
        output_dir=out_dir,
        reports_dir=rep_dir,
        observation_date="2023-12-31",
        cutoff_date="2025-12-31",
    )
    result = pipeline.build_dataset()

    assert not out_dir.exists()
    assert not rep_dir.exists()
    assert result.observation_date == "2023-12-31"
    assert result.cutoff_date == "2025-12-31"
    assert len(result.modeling_dataset) == 660
    assert result.cohort_statistics.included_in_cohort == 660
    assert result.status_ended_at_consistency.inconsistencies_found is False
    assert len(result.target_distributions) == 3
    assert result.source_coverage.coverage_end_date == "2025-12-31"


def test_dynamic_t0_feature_calculations(clean_tables: dict[str, pd.DataFrame]) -> None:
    """Verifies account age and subscription tenure shift accurately for T0=2023-12-31."""
    pipeline_2023 = FeaturePipeline(observation_date="2023-12-31", cutoff_date="2025-12-31")
    result_2023 = pipeline_2023.build_dataset(tables=clean_tables)
    df_2023 = result_2023.modeling_dataset

    subs = clean_tables["subscriptions"].set_index("subscription_id")
    accs = clean_tables["accounts"].set_index("account_id")
    t0_2023 = pd.to_datetime("2023-12-31")

    for _, row in df_2023.iterrows():
        expected_tenure = (t0_2023 - pd.to_datetime(subs.loc[row["subscription_id"], "started_at"])).days
        expected_age = (t0_2023 - pd.to_datetime(accs.loc[row["account_id"], "created_at"])).days
        assert row["subscription_tenure_days_at_t0"] == expected_tenure
        assert row["account_age_days_at_t0"] == expected_age

    assert (df_2023["subscription_tenure_days_at_t0"] >= 0).all()
    assert (df_2023["account_age_days_at_t0"] >= 0).all()

    # For subscriptions present in both 2023 and 2024 cohorts, tenure differs by 366 days (2024 leap year)
    pipeline_2024 = FeaturePipeline(observation_date="2024-12-31", cutoff_date="2025-12-31")
    df_2024 = pipeline_2024.build_dataset(tables=clean_tables).modeling_dataset
    merged = df_2023[["subscription_id", "subscription_tenure_days_at_t0", "account_age_days_at_t0"]].merge(
        df_2024[["subscription_id", "subscription_tenure_days_at_t0", "account_age_days_at_t0"]],
        on="subscription_id",
        suffixes=("_2023", "_2024"),
    )
    assert len(merged) == 532
    assert (merged["subscription_tenure_days_at_t0_2024"] - merged["subscription_tenure_days_at_t0_2023"] == 366).all()
    assert (merged["account_age_days_at_t0_2024"] - merged["account_age_days_at_t0_2023"] == 366).all()


def test_dynamic_target_window_boundaries() -> None:
    """Verifies dynamic target window boundaries for T0=2023-12-31 (2024 leap year)."""
    pipeline_2023 = FeaturePipeline(observation_date="2023-12-31", cutoff_date="2025-12-31")
    synthetic_subs = pd.DataFrame([
        # Ends on T0 -> excluded
        {"subscription_id": "S1", "account_id": "A1", "plan_id": "PLN_GROWTH", "started_at": "2023-01-01", "ended_at": "2023-12-31", "status": "cancelled"},
        # Exact 90d boundary (2023-12-31 + 90d = 2024-03-30 in leap year 2024)
        {"subscription_id": "S2", "account_id": "A2", "plan_id": "PLN_GROWTH", "started_at": "2023-01-01", "ended_at": "2024-03-30", "status": "cancelled"},
        # Day after 90d boundary -> 90d=0, 180d=1, 365d=1
        {"subscription_id": "S3", "account_id": "A3", "plan_id": "PLN_GROWTH", "started_at": "2023-01-01", "ended_at": "2024-03-31", "status": "cancelled"},
        # Exact 180d boundary (2024-06-28)
        {"subscription_id": "S4", "account_id": "A4", "plan_id": "PLN_GROWTH", "started_at": "2023-01-01", "ended_at": "2024-06-28", "status": "cancelled"},
        # Day after 180d boundary -> 180d=0, 365d=1
        {"subscription_id": "S5", "account_id": "A5", "plan_id": "PLN_GROWTH", "started_at": "2023-01-01", "ended_at": "2024-06-29", "status": "cancelled"},
        # Exact 365d boundary (2024-12-30) -> 365d=1
        {"subscription_id": "S6", "account_id": "A6", "plan_id": "PLN_GROWTH", "started_at": "2023-01-01", "ended_at": "2024-12-30", "status": "cancelled"},
        # Day after 365d boundary (2024-12-31) -> 365d=0
        {"subscription_id": "S7", "account_id": "A7", "plan_id": "PLN_GROWTH", "started_at": "2023-01-01", "ended_at": "2024-12-31", "status": "cancelled"},
        # NULL ended_at -> all 0
        {"subscription_id": "S8", "account_id": "A8", "plan_id": "PLN_GROWTH", "started_at": "2023-01-01", "ended_at": None, "status": "active"},
    ])

    horizons, _ = pipeline_2023.validate_dates_and_censoring({"subscriptions": synthetic_subs})
    assert horizons == {"90d": "2024-03-30", "180d": "2024-06-28", "365d": "2024-12-30"}

    cohort_df, _ = pipeline_2023.create_modeling_cohort(synthetic_subs)
    targets_df, _ = pipeline_2023.compute_target_variables(cohort_df, horizons)
    targets_df = targets_df.set_index("subscription_id")

    assert "S1" not in targets_df.index
    assert list(targets_df.loc["S2", ["target_churn_90d", "target_churn_180d", "target_churn_365d"]]) == [1, 1, 1]
    assert list(targets_df.loc["S3", ["target_churn_90d", "target_churn_180d", "target_churn_365d"]]) == [0, 1, 1]
    assert list(targets_df.loc["S4", ["target_churn_90d", "target_churn_180d", "target_churn_365d"]]) == [0, 1, 1]
    assert list(targets_df.loc["S5", ["target_churn_90d", "target_churn_180d", "target_churn_365d"]]) == [0, 0, 1]
    assert list(targets_df.loc["S6", ["target_churn_90d", "target_churn_180d", "target_churn_365d"]]) == [0, 0, 1]
    assert list(targets_df.loc["S7", ["target_churn_90d", "target_churn_180d", "target_churn_365d"]]) == [0, 0, 0]
    assert list(targets_df.loc["S8", ["target_churn_90d", "target_churn_180d", "target_churn_365d"]]) == [0, 0, 0]


def test_dynamic_manifest_dates_and_target_formulas(clean_tables: dict[str, pd.DataFrame]) -> None:
    """Verifies build_feature_manifest() derives all dates and formulas dynamically from configured T0."""
    pipeline_2023 = FeaturePipeline(observation_date="2023-12-31", cutoff_date="2025-12-31")
    result = pipeline_2023.build_dataset(tables=clean_tables)
    manifest = pipeline_2023.build_feature_manifest(
        coverage_report=result.source_coverage,
        horizon_end_dates=result.horizon_end_dates,
    )

    assert manifest["observation_date"] == "2023-12-31"
    assert manifest["dataset_cutoff_date"] == "2025-12-31"
    assert manifest["prediction_horizons"] == {
        "90d": {"days": 90, "window_end_date": "2024-03-30"},
        "180d": {"days": 180, "window_end_date": "2024-06-28"},
        "365d": {"days": 365, "window_end_date": "2024-12-30"},
    }
    assert "2023-12-31" in manifest["cohort_inclusion_rules"]["description"]
    assert "2024-12-31" not in manifest["cohort_inclusion_rules"]["description"]
    for excl in manifest["cohort_inclusion_rules"]["exclusions"]:
        assert "2024-12-31" not in excl

    feat_map = {f["name"]: f for f in manifest["feature_columns"]}
    assert "2023-12-31" in feat_map["account_age_days_at_t0"]["description"]
    assert "2024-12-31" not in feat_map["account_age_days_at_t0"]["description"]
    assert "2023-12-31" in feat_map["subscription_tenure_days_at_t0"]["description"]
    assert "2024-12-31" not in feat_map["subscription_tenure_days_at_t0"]["description"]

    target_map = {t["name"]: t for t in manifest["target_columns"]}
    assert target_map["target_churn_90d"]["formula"] == "1 if (2023-12-31 < ended_at <= 2024-03-30) else 0"
    assert target_map["target_churn_180d"]["formula"] == "1 if (2023-12-31 < ended_at <= 2024-06-28) else 0"
    assert target_map["target_churn_365d"]["formula"] == "1 if (2023-12-31 < ended_at <= 2024-12-30) else 0"


def test_dynamic_report_dates_and_cohort_values(clean_tables: dict[str, pd.DataFrame]) -> None:
    """Verifies generated Markdown report for T0=2023-12-31 contains 2023 dates/counts and no stale 2024 cohort text."""
    pipeline_2023 = FeaturePipeline(observation_date="2023-12-31", cutoff_date="2025-12-31")
    result = pipeline_2023.build_dataset(tables=clean_tables)
    manifest = pipeline_2023.build_feature_manifest(
        coverage_report=result.source_coverage,
        horizon_end_dates=result.horizon_end_dates,
    )
    report_md = pipeline_2023.generate_markdown_report(
        cohort_stats=result.cohort_statistics,
        consistency_report=result.status_ended_at_consistency,
        target_stats=result.target_distributions,
        billing_stats=result.billing_coverage_at_t0,
        coverage_report=result.source_coverage,
        manifest=manifest,
        output_csv_rel_path="ml/data/processed/temporal_validation/train_dataset.csv",
        region_missing_count=int(result.modeling_dataset["region_missing_flag"].sum()),
    )

    assert "2023-12-31" in report_md
    assert "2024-03-30" in report_md
    assert "2024-06-28" in report_md
    assert "2024-12-30" in report_md
    assert "660" in report_md
    assert "128" in report_md

    # Must not leak stale 2024-12-31 cohort dates or counts
    assert "2024-12-31" not in report_md
    assert "31 Aralık 2024" not in report_md
    assert "2025-03-31" not in report_md
    assert "2025-06-29" not in report_md
    assert "1.242" not in report_md
    assert "1,242" not in report_md


def test_billing_coverage_non_365_reference_horizon_metadata(
    clean_tables: dict[str, pd.DataFrame],
) -> None:
    """Verifies horizons_days=[90, 180] reports 180d as reference horizon and leaves 365d field None."""
    pipeline_180 = FeaturePipeline(horizons_days=[90, 180])
    result = pipeline_180.build_dataset(tables=clean_tables)
    billing = result.billing_coverage_at_t0

    assert billing.reference_horizon_days == 180
    assert billing.reference_target_column == "target_churn_180d"
    assert billing.churn_365d_subscriptions_with_invoices_at_t0 is None

    # Independently verify 180d churned subs with invoices <= T0
    inv_subs_t0 = set(
        clean_tables["invoices"][clean_tables["invoices"]["invoice_date"] <= pipeline_180.observation_date][
            "subscription_id"
        ].unique()
    )
    churn_180_subs = set(
        result.modeling_dataset[result.modeling_dataset["target_churn_180d"] == 1]["subscription_id"].unique()
    )
    assert billing.reference_churn_subscriptions_with_invoices_at_t0 == len(churn_180_subs & inv_subs_t0)

    manifest = pipeline_180.build_feature_manifest(
        coverage_report=result.source_coverage,
        horizon_end_dates=result.horizon_end_dates,
        account_age_missing_count=result.account_age_missing_count,
    )
    report_md = pipeline_180.generate_markdown_report(
        cohort_stats=result.cohort_statistics,
        consistency_report=result.status_ended_at_consistency,
        target_stats=result.target_distributions,
        billing_stats=billing,
        coverage_report=result.source_coverage,
        manifest=manifest,
        output_csv_rel_path="ml/data/processed/modeling/churn_modeling_dataset.csv",
        region_missing_count=result.region_missing_count,
        account_age_missing_count=result.account_age_missing_count,
    )
    assert "180 günlük churn hedefinde (`target_churn_180d`)" in report_md
    assert "365 günlük churn hedefinde" not in report_md


def test_billing_coverage_default_365_preserved(clean_tables: dict[str, pd.DataFrame]) -> None:
    """Verifies default 90/180/365 configuration preserves 365d billing coverage value (11)."""
    pipeline = FeaturePipeline()
    result = pipeline.build_dataset(tables=clean_tables)
    billing = result.billing_coverage_at_t0

    assert billing.reference_horizon_days == 365
    assert billing.reference_target_column == "target_churn_365d"
    assert billing.reference_churn_subscriptions_with_invoices_at_t0 == 11
    assert billing.churn_365d_subscriptions_with_invoices_at_t0 == 11


def test_missing_account_created_at_reflected_in_manifest_and_report(
    clean_tables: dict[str, pd.DataFrame],
) -> None:
    """
    Verifies that an active cohort account with created_at=None does not crash the pipeline,
    preserves nullable Int64 account_age_days_at_t0, and reports exact missing count in manifest and Markdown report.
    """
    tables_mut = {k: v.copy() for k, v in clean_tables.items()}
    pipeline = FeaturePipeline()

    # Pick an account known to be in the active T0 cohort
    baseline_result = pipeline.build_dataset(tables=clean_tables)
    target_acc_id = baseline_result.modeling_dataset.iloc[0]["account_id"]
    tables_mut["accounts"].loc[tables_mut["accounts"]["account_id"] == target_acc_id, "created_at"] = None

    result = pipeline.build_dataset(tables=tables_mut)
    assert result.account_age_missing_count == 1
    assert str(result.modeling_dataset["account_age_days_at_t0"].dtype) == "Int64"
    assert int(result.modeling_dataset["account_age_days_at_t0"].isna().sum()) == 1

    manifest = pipeline.build_feature_manifest(
        coverage_report=result.source_coverage,
        horizon_end_dates=result.horizon_end_dates,
        account_age_missing_count=result.account_age_missing_count,
    )
    feat_map = {f["name"]: f for f in manifest["feature_columns"]}
    assert "1 missing values" in feat_map["account_age_days_at_t0"]["missing_value_policy"]
    assert "0 missing values" not in feat_map["account_age_days_at_t0"]["missing_value_policy"]
    assert "1 missing" in manifest["missing_value_policy"]["created_at"]

    excluded_map = {e["name"]: e for e in manifest["excluded_columns"]}
    assert "not automatically assumed" in excluded_map["account_created_at_missing_flag"]["reason"].lower()

    report_md = pipeline.generate_markdown_report(
        cohort_stats=result.cohort_statistics,
        consistency_report=result.status_ended_at_consistency,
        target_stats=result.target_distributions,
        billing_stats=result.billing_coverage_at_t0,
        coverage_report=result.source_coverage,
        manifest=manifest,
        output_csv_rel_path="ml/data/processed/modeling/churn_modeling_dataset.csv",
        region_missing_count=result.region_missing_count,
        account_age_missing_count=result.account_age_missing_count,
    )
    assert "`created_at` / `account_age_days_at_t0` (1 eksik)" in report_md
    assert "1 kayıtta `created_at` eksiktir" in report_md
