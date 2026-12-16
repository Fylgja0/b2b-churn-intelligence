"""Unit and regression tests for the read-only ML Data Readiness & Point-in-Time Audit."""

from __future__ import annotations

import json
from pathlib import Path

import pandas as pd
import pytest

from ml.src.evaluation.audit_data_readiness import (
    DataReadinessAuditConfig,
    run_data_readiness_audit,
    run_data_readiness_audit_from_tables,
)


def _make_synthetic_tables(
    n_subs: int = 20,
    invoiced_count: int = 4,
    paid_count: int = 3,
    include_interior_gap: bool = False,
    accounts_end_at_q3: bool = False,
) -> dict[str, pd.DataFrame]:
    plans = pd.DataFrame(
        [
            {"plan_id": "P1", "plan_name": "Starter", "monthly_price": 49.0, "included_seats": 3},
            {"plan_id": "P2", "plan_name": "Growth", "monthly_price": 149.0, "included_seats": 10},
        ]
    )

    acc_rows = []
    sub_rows = []
    quarter_dates = [
        "2023-02-10",
        "2023-05-15",
        "2023-08-20",
        "2023-11-10",
        "2024-02-12",
        "2024-05-18",
        "2024-08-22",
        "2024-11-14",
        "2025-02-05",
        "2025-05-11",
        "2025-08-19",
        "2025-10-15",
    ]
    if include_interior_gap:
        quarter_dates = [d for d in quarter_dates if d != "2024-05-18"]

    acc_quarter_dates = (
        [d if d != "2025-10-15" else "2025-09-30" for d in quarter_dates]
        if accounts_end_at_q3
        else quarter_dates
    )

    for i in range(n_subs):
        idx = i + 1
        acc_id = f"acc_{idx:04d}"
        sub_id = f"sub_{idx:04d}"
        dt_sub = quarter_dates[i % len(quarter_dates)]
        dt_acc = acc_quarter_dates[i % len(acc_quarter_dates)]
        acc_rows.append(
            {
                "account_id": acc_id,
                "created_at": dt_acc,
                "region": "EMEA" if i % 4 != 0 else None,
                "segment": "SMB" if i % 2 == 0 else "mid_market",
                "acquisition_channel": "organic",
            }
        )
        ended_at = "2025-06-01" if i % 5 == 0 and dt_sub <= "2024-12-31" else None
        sub_rows.append(
            {
                "subscription_id": sub_id,
                "account_id": acc_id,
                "plan_id": "P1" if i % 2 == 0 else "P2",
                "started_at": dt_sub,
                "ended_at": ended_at,
                "status": "cancelled" if ended_at else "active",
                "seats": 5,
                "mrr": 49.0,
            }
        )

    inv_rows = []
    pay_rows = []
    for i in range(invoiced_count):
        sub_id = f"sub_{i + 1:04d}"
        inv_id = f"inv_{i + 1:04d}"
        inv_date = "2023-06-01" if i < 2 else "2024-06-01"
        inv_rows.append(
            {
                "invoice_id": inv_id,
                "subscription_id": sub_id,
                "invoice_date": inv_date,
                "due_date": "2023-06-15" if i < 2 else "2024-06-15",
                "amount_due": 49.0,
                "invoice_status": "paid",
            }
        )
        if i < paid_count:
            pay_rows.append(
                {
                    "payment_id": f"pay_{i + 1:04d}",
                    "invoice_id": inv_id,
                    "attempted_at": inv_date,
                    "payment_status": "succeeded",
                    "amount": 49.0,
                }
            )

    return {
        "plans": plans,
        "accounts": pd.DataFrame(acc_rows),
        "subscriptions": pd.DataFrame(sub_rows),
        "invoices": pd.DataFrame(inv_rows),
        "payments": pd.DataFrame(pay_rows),
    }


def _make_manifest(independently_verified: bool = False) -> dict:
    return {
        "version": "1.1.0",
        "source_coverage": {
            "coverage_start_date": "2023-01-01",
            "coverage_end_date": "2025-12-31",
            "coverage_basis": "declared_by_source",
            "independently_verified": independently_verified,
        },
        "feature_columns": [
            {"name": "region", "temporal_reliability": "assumed", "source_table": "accounts", "source_column": "region"},
            {"name": "region_missing_flag", "temporal_reliability": "assumed", "source_table": "accounts", "source_column": "region"},
            {"name": "segment", "temporal_reliability": "assumed", "source_table": "accounts", "source_column": "segment"},
            {"name": "acquisition_channel", "temporal_reliability": "verified", "source_table": "accounts", "source_column": "acquisition_channel"},
            {"name": "account_age_days_at_t0", "temporal_reliability": "verified", "source_table": "accounts", "source_column": "created_at"},
            {"name": "subscription_tenure_days_at_t0", "temporal_reliability": "verified", "source_table": "subscriptions", "source_column": "started_at"},
            {"name": "subscription_start_month", "temporal_reliability": "verified", "source_table": "subscriptions", "source_column": "started_at"},
            {"name": "plan_name", "temporal_reliability": "assumed", "source_table": "plans", "source_column": "plan_name"},
        ],
        "excluded_columns": [
            {"name": "mrr", "category": "unverified_temporal"},
            {"name": "seats", "category": "unverified_temporal"},
            {"name": "total_invoices", "category": "low_population_coverage"},
        ],
    }


def test_id_concentration_reported_with_descriptive_heuristic_metadata() -> None:
    tables = _make_synthetic_tables(n_subs=20, invoiced_count=4, paid_count=3)
    manifest = _make_manifest()
    cfg = DataReadinessAuditConfig()

    result = run_data_readiness_audit_from_tables(tables, manifest, cfg)
    billing = result["billing_coverage"]
    pop_inv = billing["population_invoice_coverage"]
    pop_pay = billing["population_payment_coverage"]

    assert pop_inv["covered_subscriptions"] == 4
    assert pop_inv["total_subscriptions"] == 20
    assert pop_inv["population_coverage_rate"] == pytest.approx(0.20)
    assert pop_inv["min_sorted_rank"] == 0
    assert pop_inv["max_sorted_rank"] == 3
    assert pop_inv["in_leading_block_ratio"] == pytest.approx(1.0)
    assert pop_inv["heuristic_id_order_concentrated"] is True

    assert pop_pay["covered_subscriptions"] == 3
    assert pop_pay["population_coverage_rate"] == pytest.approx(0.15)
    assert pop_pay["heuristic_id_order_concentrated"] is True

    meta = billing["heuristic_metadata"]
    assert meta["classification_nature"] == "descriptive_heuristic_only"
    assert "not verified to represent actual source creation order" in meta["sorted_id_order_note"]


def test_declared_coverage_window_keeps_trailing_quarter_after_q3_end_visible() -> None:
    tables = _make_synthetic_tables(accounts_end_at_q3=True)
    manifest = _make_manifest()
    cfg = DataReadinessAuditConfig()

    result = run_data_readiness_audit_from_tables(tables, manifest, cfg)
    acc_density = result["temporal_density"]["accounts.created_at"]

    quarter_names = [q["quarter"] for q in acc_density["quarters"]]
    assert "2025Q4" in quarter_names
    assert acc_density["observed_max_date"] == "2025-09-30"
    assert acc_density["declared_coverage_end_date"] == "2025-12-31"
    assert acc_density["days_between_observed_max_and_declared_end"] == 92
    assert acc_density["trailing_zero_quarters"] == ["2025Q4"]
    assert acc_density["interior_zero_quarters"] == []
    assert acc_density["zero_event_periods_not_auto_classified_as_outage"] is True


def test_partial_boundary_quarters_and_interior_zero_quarter_not_auto_outage() -> None:
    tables_no_gap = _make_synthetic_tables(include_interior_gap=False)
    manifest = _make_manifest()
    cfg = DataReadinessAuditConfig()

    res_no_gap = run_data_readiness_audit_from_tables(tables_no_gap, manifest, cfg)
    sub_density = res_no_gap["temporal_density"]["subscriptions.started_at"]
    assert sub_density["interior_zero_quarters"] == []
    assert sub_density["zero_event_periods_not_auto_classified_as_outage"] is True

    tables_gap = _make_synthetic_tables(include_interior_gap=True)
    res_gap = run_data_readiness_audit_from_tables(tables_gap, manifest, cfg)
    sub_gap = res_gap["temporal_density"]["subscriptions.started_at"]
    assert "2024Q2" in sub_gap["interior_zero_quarters"]
    assert sub_gap["zero_event_periods_not_auto_classified_as_outage"] is True
    assert res_gap["decision"]["exploratory_research_status"] == "allowed_with_constraints"


def test_t0_derivation_is_separated_from_source_event_reliability() -> None:
    tables = _make_synthetic_tables()
    manifest = _make_manifest(independently_verified=False)
    cfg = DataReadinessAuditConfig()

    result = run_data_readiness_audit_from_tables(tables, manifest, cfg)
    feat_audit = result["feature_temporal_reliability"]
    by_name = {item["feature"]: item for item in feat_audit["features"]}

    assert by_name["account_age_days_at_t0"]["point_in_time_derivation_status"] == "verified_from_t0_bounded_source_date"
    assert by_name["account_age_days_at_t0"]["source_event_reliability_status"] == "unverified_source_capture"

    assert by_name["subscription_tenure_days_at_t0"]["point_in_time_derivation_status"] == "verified_from_t0_bounded_source_date"
    assert by_name["subscription_tenure_days_at_t0"]["source_event_reliability_status"] == "unverified_source_capture"

    assert "acquisition_channel" in feat_audit["manifest_verified_without_source_audit_log"]
    assert by_name["acquisition_channel"]["source_event_reliability_status"] == "unverified_without_historical_snapshot"
    assert by_name["region_missing_flag"]["source_event_reliability_status"] == "unverified_without_historical_snapshot"


def test_account_history_alone_does_not_verify_plan_or_missing_column() -> None:
    tables = _make_synthetic_tables()
    tables["account_history"] = pd.DataFrame(
        [
            {"account_id": "acc_0001", "segment": "SMB", "effective_at": "2023-01-01"},
        ]
    )
    manifest = _make_manifest(independently_verified=True)
    cfg = DataReadinessAuditConfig()

    result = run_data_readiness_audit_from_tables(tables, manifest, cfg)
    by_name = {item["feature"]: item for item in result["feature_temporal_reliability"]["features"]}

    # Single account out of 20-account cohort -> partial_snapshot_coverage, NOT verified
    assert by_name["segment"]["snapshot_coverage_status"] == "partial_snapshot_coverage"
    assert by_name["segment"]["historical_snapshot_verified"] is False
    assert by_name["segment"]["point_in_time_derivation_status"] == "partial_historical_snapshot_coverage"
    assert by_name["segment"]["snapshot_covered_entities"] < by_name["segment"]["snapshot_total_entities"]
    assert by_name["segment"]["snapshot_missing_entities"] > 0

    # region is NOT in account_history -> no_snapshot
    assert by_name["region"]["snapshot_coverage_status"] == "no_snapshot"
    assert by_name["region"]["historical_snapshot_verified"] is False
    assert by_name["region"]["source_event_reliability_status"] == "unverified_without_historical_snapshot"

    # plan_name belongs to plans/plan_history -> account_history does NOT verify it
    assert by_name["plan_name"]["snapshot_coverage_status"] == "no_snapshot"
    assert by_name["plan_name"]["historical_snapshot_verified"] is False
    assert by_name["plan_name"]["source_event_reliability_status"] == "unverified_without_historical_snapshot"


def test_full_cohort_snapshot_coverage_and_unverified_source_reliability() -> None:
    tables = _make_synthetic_tables(n_subs=20)
    tables["account_history"] = pd.DataFrame(
        [
            {
                "account_id": f"acc_{i + 1:04d}",
                "segment": "SMB",
                "valid_from": "2023-01-01",
                "valid_to": None,
            }
            for i in range(20)
        ]
    )
    # independently_verified=False must keep source_event_reliability_status unverified
    manifest = _make_manifest(independently_verified=False)
    result = run_data_readiness_audit_from_tables(tables, manifest, DataReadinessAuditConfig())
    by_name = {item["feature"]: item for item in result["feature_temporal_reliability"]["features"]}

    assert by_name["segment"]["snapshot_coverage_status"] == "full_cohort_snapshot_coverage"
    assert by_name["segment"]["historical_snapshot_verified"] is True
    assert by_name["segment"]["snapshot_missing_entities"] == 0
    assert by_name["segment"]["snapshot_coverage_rate"] == pytest.approx(1.0)
    assert by_name["segment"]["point_in_time_derivation_status"] == "verified_from_historical_snapshot"
    assert by_name["segment"]["source_event_reliability_status"] == "unverified_source_capture"


def test_snapshot_rejects_future_valid_from_and_expired_valid_to() -> None:
    tables = _make_synthetic_tables(n_subs=20)
    rows = []
    for i in range(20):
        acc_id = f"acc_{i + 1:04d}"
        if i == 0:
            # Starts after T0 (2023-12-31) -> invalid for 2023-12-31 cohort
            rows.append({"account_id": acc_id, "segment": "SMB", "valid_from": "2024-06-01", "valid_to": None})
        elif i == 1:
            # Ended before T0 (2023-12-31) -> invalid for both cohorts
            rows.append({"account_id": acc_id, "segment": "SMB", "valid_from": "2023-01-01", "valid_to": "2023-06-01"})
        else:
            rows.append({"account_id": acc_id, "segment": "SMB", "valid_from": "2023-01-01", "valid_to": "2025-12-31"})
    tables["account_history"] = pd.DataFrame(rows)

    manifest = _make_manifest(independently_verified=True)
    result = run_data_readiness_audit_from_tables(tables, manifest, DataReadinessAuditConfig())
    by_name = {item["feature"]: item for item in result["feature_temporal_reliability"]["features"]}

    assert by_name["segment"]["snapshot_coverage_status"] == "partial_snapshot_coverage"
    assert by_name["segment"]["historical_snapshot_verified"] is False
    assert by_name["segment"]["snapshot_missing_entities"] > 0


def test_plan_history_matches_cohort_plan_ids_and_ignores_subscription_history() -> None:
    tables = _make_synthetic_tables(n_subs=20)
    tables["subscription_history"] = pd.DataFrame(
        [
            {"subscription_id": f"sub_{i + 1:04d}", "plan_name": "Starter", "effective_at": "2023-01-01"}
            for i in range(20)
        ]
    )
    # Only P1 is in plan_history, while cohort has P1 and P2 -> partial_snapshot_coverage
    tables["plan_history"] = pd.DataFrame(
        [{"plan_id": "P1", "plan_name": "Starter", "effective_at": "2023-01-01"}]
    )

    manifest = _make_manifest(independently_verified=True)
    result_partial = run_data_readiness_audit_from_tables(tables, manifest, DataReadinessAuditConfig())
    by_name_partial = {item["feature"]: item for item in result_partial["feature_temporal_reliability"]["features"]}

    assert by_name_partial["plan_name"]["snapshot_coverage_status"] == "partial_snapshot_coverage"
    assert by_name_partial["plan_name"]["historical_snapshot_verified"] is False
    assert by_name_partial["plan_name"]["snapshot_covered_entities"] == 2
    assert by_name_partial["plan_name"]["snapshot_total_entities"] == 4

    # Adding P2 completes full cohort plan_id coverage
    tables["plan_history"] = pd.DataFrame(
        [
            {"plan_id": "P1", "plan_name": "Starter", "effective_at": "2023-01-01"},
            {"plan_id": "P2", "plan_name": "Growth", "effective_at": "2023-01-01"},
        ]
    )
    result_full = run_data_readiness_audit_from_tables(tables, manifest, DataReadinessAuditConfig())
    by_name_full = {item["feature"]: item for item in result_full["feature_temporal_reliability"]["features"]}
    assert by_name_full["plan_name"]["snapshot_coverage_status"] == "full_cohort_snapshot_coverage"
    assert by_name_full["plan_name"]["historical_snapshot_verified"] is True


def test_global_source_coverage_does_not_verify_feature_source_reliability() -> None:
    tables = _make_synthetic_tables(n_subs=20)
    tables["account_history"] = pd.DataFrame(
        [
            {"account_id": f"acc_{i + 1:04d}", "segment": "SMB", "effective_at": "2023-01-01"}
            for i in range(20)
        ]
    )
    # Global source_coverage.independently_verified=True, but NO feature-level evidence
    manifest = _make_manifest(independently_verified=True)
    result = run_data_readiness_audit_from_tables(
        tables,
        manifest,
        DataReadinessAuditConfig(),
        temporal_split_summary={"is_independent_external_holdout": True},
    )
    by_name = {item["feature"]: item for item in result["feature_temporal_reliability"]["features"]}

    # T0-bounded derivation and full snapshot coverage are PIT derivation proofs, NOT source reliability proofs
    assert by_name["account_age_days_at_t0"]["point_in_time_derivation_status"] == "verified_from_t0_bounded_source_date"
    assert by_name["account_age_days_at_t0"]["source_event_reliability_status"] == "unverified_source_capture"

    assert by_name["segment"]["snapshot_coverage_status"] == "full_cohort_snapshot_coverage"
    assert by_name["segment"]["point_in_time_derivation_status"] == "verified_from_historical_snapshot"
    assert by_name["segment"]["source_event_reliability_status"] == "unverified_source_capture"

    assert result["decision"]["production_candidate_status"] == "blocked"


def test_explicit_feature_level_evidence_verifies_only_backed_features() -> None:
    tables = _make_synthetic_tables(n_subs=20)
    tables["account_history"] = pd.DataFrame(
        [
            {"account_id": f"acc_{i + 1:04d}", "segment": "SMB", "effective_at": "2023-01-01"}
            for i in range(20)
        ]
    )
    manifest = _make_manifest(independently_verified=False)
    # Provide explicit feature-level evidence for segment (via manifest) and account_age_days_at_t0 (via argument)
    for feat in manifest["feature_columns"]:
        if feat["name"] == "segment":
            feat["source_capture_independently_verified"] = True

    result = run_data_readiness_audit_from_tables(
        tables,
        manifest,
        DataReadinessAuditConfig(),
        feature_source_evidence={"account_age_days_at_t0": True},
    )
    by_name = {item["feature"]: item for item in result["feature_temporal_reliability"]["features"]}

    assert by_name["segment"]["source_event_reliability_status"] == "independently_verified"
    assert by_name["account_age_days_at_t0"]["source_event_reliability_status"] == "independently_verified"
    # acquisition_channel has temporal_reliability="verified" in manifest, but NO explicit evidence -> unverified
    assert by_name["acquisition_channel"]["source_event_reliability_status"] == "unverified_without_historical_snapshot"
    assert by_name["subscription_tenure_days_at_t0"]["source_event_reliability_status"] == "unverified_source_capture"


def test_billing_eligibility_is_separated_from_general_production_decision() -> None:
    tables = _make_synthetic_tables(n_subs=20, invoiced_count=4, paid_count=3)
    tables["account_history"] = pd.DataFrame(
        [
            {
                "account_id": f"acc_{i + 1:04d}",
                "region": "EMEA",
                "segment": "SMB",
                "acquisition_channel": "organic",
                "effective_at": "2023-01-01",
            }
            for i in range(20)
        ]
    )
    tables["plan_history"] = pd.DataFrame(
        [
            {"plan_id": "P1", "plan_name": "Starter", "effective_at": "2023-01-01"},
            {"plan_id": "P2", "plan_name": "Growth", "effective_at": "2023-01-01"},
        ]
    )
    manifest = _make_manifest(independently_verified=True)
    all_feature_evidence = {feat["name"]: True for feat in manifest["feature_columns"]}
    cfg = DataReadinessAuditConfig()

    result = run_data_readiness_audit_from_tables(
        tables,
        manifest,
        cfg,
        temporal_split_summary={"is_independent_external_holdout": True},
        feature_source_evidence=all_feature_evidence,
    )
    decision = result["decision"]

    assert decision["production_candidate_status"] == "eligible_for_review"
    assert decision["blocking_reasons"] == []
    assert decision["billing_feature_eligibility"]["status"] == "restricted_to_subset_only"
    assert decision["billing_feature_eligibility"]["eligible_for_population_wide_models"] is False


def test_unverified_source_coverage_blocks_production_but_allows_exploratory() -> None:
    tables = _make_synthetic_tables()
    manifest = _make_manifest(independently_verified=False)
    cfg = DataReadinessAuditConfig()

    result = run_data_readiness_audit_from_tables(
        tables,
        manifest,
        cfg,
        temporal_split_summary={"is_independent_external_holdout": False},
    )
    decision = result["decision"]

    assert decision["exploratory_research_status"] == "allowed_with_constraints"
    assert decision["production_candidate_status"] == "blocked"
    assert any("independently_verified" in r for r in decision["blocking_reasons"])
    assert any("holdout" in r.lower() for r in decision["blocking_reasons"])
    assert not any("billing" in r.lower() for r in decision["blocking_reasons"])


def test_cohort_billing_denominators_match_eligible_subscriptions() -> None:
    tables = _make_synthetic_tables(n_subs=20, invoiced_count=4, paid_count=3)
    manifest = _make_manifest()
    cfg = DataReadinessAuditConfig()

    result = run_data_readiness_audit_from_tables(tables, manifest, cfg)
    cohorts = {c["observation_date"]: c for c in result["billing_coverage"]["cohort_t0_coverage"]}

    train_c = cohorts["2023-12-31"]
    test_c = cohorts["2024-12-31"]

    assert train_c["eligible_subscriptions"] > 0
    assert train_c["cohort_invoice_coverage_rate"] == pytest.approx(
        round(train_c["cohort_subscriptions_with_invoices_at_t0"] / train_c["eligible_subscriptions"], 6)
    )
    assert test_c["eligible_subscriptions"] >= train_c["eligible_subscriptions"]
    assert test_c["cohort_payment_coverage_rate"] == pytest.approx(
        round(test_c["cohort_subscriptions_with_payments_at_t0"] / test_c["eligible_subscriptions"], 6)
    )


def test_missing_files_and_missing_columns_raise_explicit_errors(tmp_path: Path) -> None:
    cfg_missing_dir = DataReadinessAuditConfig(
        tables_dir=tmp_path / "nonexistent_tables",
        manifest_path=tmp_path / "manifest.json",
        reports_dir=tmp_path / "reports",
    )
    with pytest.raises(FileNotFoundError):
        run_data_readiness_audit(config=cfg_missing_dir, write_reports=False)

    tables = _make_synthetic_tables()
    tables["invoices"] = tables["invoices"].drop(columns=["invoice_date"])
    with pytest.raises(ValueError, match="missing required columns"):
        run_data_readiness_audit_from_tables(tables, _make_manifest(), DataReadinessAuditConfig())


def test_deterministic_reports_and_no_input_mutation(tmp_path: Path) -> None:
    tables = _make_synthetic_tables()
    snapshots = {name: df.copy(deep=True) for name, df in tables.items()}
    manifest = _make_manifest()

    tables_dir = tmp_path / "tables"
    tables_dir.mkdir()
    for name, df in tables.items():
        df.to_csv(tables_dir / f"{name}.csv", index=False)

    manifest_path = tmp_path / "feature_manifest.json"
    manifest_path.write_text(json.dumps(manifest), encoding="utf-8")

    reports_a = tmp_path / "reports_a"
    reports_b = tmp_path / "reports_b"

    run_data_readiness_audit(
        DataReadinessAuditConfig(tables_dir=tables_dir, manifest_path=manifest_path, reports_dir=reports_a),
        write_reports=True,
    )
    run_data_readiness_audit(
        DataReadinessAuditConfig(tables_dir=tables_dir, manifest_path=manifest_path, reports_dir=reports_b),
        write_reports=True,
    )

    assert (reports_a / "data_readiness_audit.json").read_text(encoding="utf-8") == (
        reports_b / "data_readiness_audit.json"
    ).read_text(encoding="utf-8")
    assert (reports_a / "data_readiness_audit.md").read_text(encoding="utf-8") == (
        reports_b / "data_readiness_audit.md"
    ).read_text(encoding="utf-8")

    run_data_readiness_audit_from_tables(tables, manifest, DataReadinessAuditConfig())
    for name, orig_df in snapshots.items():
        pd.testing.assert_frame_equal(tables[name], orig_df)
