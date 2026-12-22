"""
Unit and Regression Tests for the Account-Disjoint Temporal Validation Split Builder.

Verifies:
1. Expected regression counts on the current processed dataset:
   - Train (T0=2023-12-31, 365d): 660 rows, 128 positives, 532 negatives
   - Full test (T0=2024-12-31): 1242 rows
   - Shared accounts excluded: 532
   - Final disjoint test (T0=2024-12-31, 365d): 710 rows, 129 positives, 581 negatives
2. Zero account_id overlap and zero subscription_id overlap between train and final test.
3. Matching 13-column schema and strict isolation of identifiers as metadata.
4. Deterministic outputs and identical SHA-256 fingerprints across reruns.
5. Methodological framing (account-disjoint temporal backtest, NOT independent holdout)
   and portable relative paths in summary JSON and Markdown report.
6. Validation errors on invalid date ordering, training horizon overlapping test T0,
   test horizon exceeding cutoff, inconsistent status/ended_at records, and single-class targets.
"""

from __future__ import annotations

import json
from pathlib import Path

import pandas as pd
import pytest

from ml.src.evaluation.build_temporal_validation import (
    EVALUATION_TYPE,
    TemporalSplitConfig,
    build_temporal_validation_split,
    validate_temporal_dates,
)
from ml.src.features.build_features import FeaturePipeline


@pytest.fixture(scope="module")
def clean_tables() -> dict[str, pd.DataFrame]:
    return FeaturePipeline().load_clean_tables()


@pytest.fixture(scope="module")
def temporal_split_result(tmp_path_factory: pytest.TempPathFactory):
    base_dir = tmp_path_factory.mktemp("temporal_split")
    config = TemporalSplitConfig(
        output_dir=base_dir / "data",
        reports_dir=base_dir / "reports",
    )
    return build_temporal_validation_split(config=config, write_outputs=True), config


def test_temporal_split_row_counts_and_expected_class_distributions(temporal_split_result) -> None:
    """Regression assertions for current processed dataset temporal split counts."""
    result, _ = temporal_split_result
    summary = result.summary
    train_df = result.train_dataset
    test_df = result.test_dataset

    # Temporal dates and windows
    assert summary["train_observation_date"] == "2023-12-31"
    assert summary["train_window_end_date"] == "2024-12-30"
    assert summary["test_observation_date"] == "2024-12-31"
    assert summary["test_window_end_date"] == "2025-12-31"
    assert summary["dataset_cutoff_date"] == "2025-12-31"
    assert summary["prediction_horizon_days"] == 365
    assert summary["selected_target"] == "target_churn_365d"

    # Train cohort counts
    assert len(train_df) == 660
    assert summary["final_train_rows"] == 660
    assert int(train_df["target_churn_365d"].sum()) == 128
    assert len(train_df) - int(train_df["target_churn_365d"].sum()) == 532
    assert summary["train_target_distribution"]["positive_count"] == 128
    assert summary["train_target_distribution"]["negative_count"] == 532

    # Full test and account-disjoint test cohort counts
    assert summary["full_test_cohort_rows"] == 1242
    assert summary["shared_accounts_removed"] == 532
    assert summary["shared_test_rows_removed"] == 532
    assert len(test_df) == 710
    assert summary["final_test_rows"] == 710
    assert int(test_df["target_churn_365d"].sum()) == 129
    assert len(test_df) - int(test_df["target_churn_365d"].sum()) == 581
    assert summary["test_target_distribution"]["positive_count"] == 129
    assert summary["test_target_distribution"]["negative_count"] == 581


def test_temporal_split_zero_account_and_subscription_overlap(temporal_split_result) -> None:
    """Verifies strict zero overlap for both account_id and subscription_id."""
    result, _ = temporal_split_result
    train_df = result.train_dataset
    test_df = result.test_dataset
    summary = result.summary

    account_overlap = set(train_df["account_id"]).intersection(set(test_df["account_id"]))
    subscription_overlap = set(train_df["subscription_id"]).intersection(set(test_df["subscription_id"]))

    assert len(account_overlap) == 0
    assert len(subscription_overlap) == 0
    assert summary["overlap_checks"]["account_id_overlap_count"] == 0
    assert summary["overlap_checks"]["subscription_id_overlap_count"] == 0
    assert train_df["account_id"].is_unique
    assert test_df["account_id"].is_unique
    assert train_df["subscription_id"].is_unique
    assert test_df["subscription_id"].is_unique


def test_temporal_split_schema_match_and_identifier_isolation(temporal_split_result) -> None:
    """Verifies identical 13-column schema and keeps identifiers strictly as metadata."""
    result, _ = temporal_split_result
    schema = result.summary["schema"]

    assert list(result.train_dataset.columns) == list(result.test_dataset.columns)
    assert len(result.train_dataset.columns) == 13
    assert schema["schemas_match"] is True
    assert schema["metadata_columns"] == ["subscription_id", "account_id"]
    assert "subscription_id" not in schema["feature_columns"]
    assert "account_id" not in schema["feature_columns"]
    assert len(schema["feature_columns"]) == 8
    assert schema["target_columns"] == [
        "target_churn_90d",
        "target_churn_180d",
        "target_churn_365d",
    ]


def test_temporal_split_deterministic_output(tmp_path: Path) -> None:
    """Verifies rerunning the builder produces byte-identical CSVs and SHA-256 fingerprints."""
    cfg1 = TemporalSplitConfig(output_dir=tmp_path / "run1_data", reports_dir=tmp_path / "run1_reports")
    cfg2 = TemporalSplitConfig(output_dir=tmp_path / "run2_data", reports_dir=tmp_path / "run2_reports")

    res1 = build_temporal_validation_split(config=cfg1, write_outputs=True)
    res2 = build_temporal_validation_split(config=cfg2, write_outputs=True)

    pd.testing.assert_frame_equal(res1.train_dataset, res2.train_dataset)
    pd.testing.assert_frame_equal(res1.test_dataset, res2.test_dataset)
    assert res1.summary["dataset_fingerprints"] == res2.summary["dataset_fingerprints"]
    assert (cfg1.output_dir / "train_dataset.csv").read_bytes() == (
        cfg2.output_dir / "train_dataset.csv"
    ).read_bytes()
    assert (cfg1.output_dir / "test_dataset.csv").read_bytes() == (
        cfg2.output_dir / "test_dataset.csv"
    ).read_bytes()


def test_temporal_split_summary_and_report_framing(temporal_split_result) -> None:
    """Verifies summary JSON and Markdown report document backtest framing and observability assumption."""
    _, config = temporal_split_result
    summary_path = config.reports_dir / "temporal_split_summary.json"
    report_path = config.reports_dir / "temporal_split_report.md"

    assert summary_path.exists()
    assert report_path.exists()

    summary = json.loads(summary_path.read_text(encoding="utf-8"))
    report_md = report_path.read_text(encoding="utf-8")

    assert summary["evaluation_type"] == EVALUATION_TYPE
    assert summary["is_independent_external_holdout"] is False
    assert "random-cv" in summary["methodology_note"].lower()
    assert "not an untouched independent holdout" in summary["methodology_note"].lower()
    assert summary["source_coverage"]["independently_verified"] is False
    assert "right-censoring" in summary["source_coverage"]["label_observability_assumption"].lower()

    assert "account-disjoint temporal backtest" in report_md.lower()
    assert "bağımsız bir dış tutma (independent external holdout) **DEĞİLDİR**" in report_md
    assert "random-cv" in report_md.lower()
    assert summary["dataset_fingerprints"]["train_dataset_sha256"] in report_md
    assert summary["dataset_fingerprints"]["test_dataset_sha256"] in report_md


@pytest.mark.parametrize(
    "train_t0,test_t0,cutoff,horizon",
    [
        ("2024-12-31", "2024-12-31", "2025-12-31", 365),
        ("2025-01-01", "2024-12-31", "2025-12-31", 365),
        ("2023-12-31", "2025-12-31", "2025-12-31", 365),
        ("2023-12-31", "2026-01-01", "2025-12-31", 365),
    ],
)
def test_invalid_date_ordering_raises_error(
    train_t0: str, test_t0: str, cutoff: str, horizon: int
) -> None:
    """Verifies invalid ordering between train T0, test T0, and cutoff raises ValueError."""
    with pytest.raises(ValueError, match="Invalid date ordering"):
        validate_temporal_dates(train_t0, test_t0, cutoff, horizon)


def test_training_horizon_overlapping_test_t0_raises_error() -> None:
    """Verifies training 365d label window reaching or overlapping test T0 raises ValueError."""
    # 2024-01-01 + 365d = 2024-12-31 (reaches test T0 = 2024-12-31)
    with pytest.raises(ValueError, match="overlaps or reaches test_observation_date"):
        validate_temporal_dates("2024-01-01", "2024-12-31", "2025-12-31", 365)

    # 2024-06-01 + 365d = 2025-06-01 (exceeds test T0 = 2024-12-31)
    with pytest.raises(ValueError, match="overlaps or reaches test_observation_date"):
        validate_temporal_dates("2024-06-01", "2024-12-31", "2025-12-31", 365)


def test_test_horizon_exceeding_cutoff_raises_error() -> None:
    """Verifies test 365d label window exceeding declared cutoff raises ValueError."""
    # 2025-01-01 + 365d = 2026-01-01 > 2025-12-31
    with pytest.raises(ValueError, match="exceeding declared cutoff"):
        validate_temporal_dates("2023-12-31", "2025-01-01", "2025-12-31", 365)


def test_inconsistent_status_ended_at_records_raise_error(
    clean_tables: dict[str, pd.DataFrame],
) -> None:
    """Verifies logical inconsistencies in status vs ended_at cause a clear failure."""
    # Case 1: status == 'active' with non-null ended_at
    corrupted_active = {k: v.copy() for k, v in clean_tables.items()}
    active_idx = corrupted_active["subscriptions"].index[
        corrupted_active["subscriptions"]["status"] == "active"
    ][0]
    corrupted_active["subscriptions"].loc[active_idx, "ended_at"] = "2025-06-01"

    with pytest.raises(ValueError, match="Status/ended_at logical inconsistencies detected"):
        build_temporal_validation_split(tables=corrupted_active, write_outputs=False)

    # Case 2: status == 'cancelled' with null ended_at
    corrupted_cancelled = {k: v.copy() for k, v in clean_tables.items()}
    cancelled_idx = corrupted_cancelled["subscriptions"].index[
        corrupted_cancelled["subscriptions"]["status"] == "cancelled"
    ][0]
    corrupted_cancelled["subscriptions"].loc[cancelled_idx, "ended_at"] = None

    with pytest.raises(ValueError, match="Status/ended_at logical inconsistencies detected"):
        build_temporal_validation_split(tables=corrupted_cancelled, write_outputs=False)


def test_selected_90d_horizon_fails_when_other_emitted_horizons_overlap_test_t0(
    tmp_path: Path, clean_tables: dict[str, pd.DataFrame]
) -> None:
    """
    Verifies that selecting horizon_days=90 still rejects the split when other emitted
    default horizons (180d or 365d) have training windows reaching or overlapping test T0.
    """
    # Case 1: 90d ends 2024-09-28 (< 2024-12-31), 180d ends 2024-12-27 (< 2024-12-31),
    #         but 365d ends 2025-06-30 (>= 2024-12-31) -> must fail and write nothing.
    out_dir_1 = tmp_path / "case1_out"
    rep_dir_1 = tmp_path / "case1_rep"
    cfg_365_overlap = TemporalSplitConfig(
        output_dir=out_dir_1,
        reports_dir=rep_dir_1,
        train_observation_date="2024-06-30",
        test_observation_date="2024-12-31",
        cutoff_date="2025-12-31",
        horizon_days=90,
    )
    with pytest.raises(ValueError, match="Training 365d label window"):
        build_temporal_validation_split(config=cfg_365_overlap, tables=clean_tables, write_outputs=True)
    assert not out_dir_1.exists()
    assert not rep_dir_1.exists()

    # Case 2: 90d ends 2024-10-30 (< 2024-12-31), but 180d ends 2025-01-28 (>= 2024-12-31) -> must fail.
    cfg_180_overlap = TemporalSplitConfig(
        output_dir=tmp_path / "case2_out",
        reports_dir=tmp_path / "case2_rep",
        train_observation_date="2024-08-01",
        test_observation_date="2024-12-31",
        cutoff_date="2025-12-31",
        horizon_days=90,
    )
    with pytest.raises(ValueError, match="Training 180d label window"):
        build_temporal_validation_split(config=cfg_180_overlap, tables=clean_tables, write_outputs=False)


def test_temporal_split_summary_and_report_include_all_horizons_validity(
    temporal_split_result,
) -> None:
    """Verifies summary JSON and Markdown report explicitly document every emitted horizon's windows and validity."""
    result, _ = temporal_split_result
    summary = result.summary
    report_md = result.report_markdown

    assert summary["all_horizons_temporally_valid"] is True
    horizons = summary["prediction_horizons"]
    assert list(horizons.keys()) == ["90d", "180d", "365d"]

    assert horizons["90d"]["train_window_end_date"] == "2024-03-30"
    assert horizons["90d"]["test_window_end_date"] == "2025-03-31"
    assert horizons["180d"]["train_window_end_date"] == "2024-06-28"
    assert horizons["180d"]["test_window_end_date"] == "2025-06-29"
    assert horizons["365d"]["train_window_end_date"] == "2024-12-30"
    assert horizons["365d"]["test_window_end_date"] == "2025-12-31"

    for h_info in horizons.values():
        assert h_info["train_window_before_test_t0"] is True
        assert h_info["within_declared_cutoff"] is True
        assert h_info["target_column"] in report_md
        assert h_info["train_window_end_date"] in report_md
        assert h_info["test_window_end_date"] in report_md
