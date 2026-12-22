"""
ML Data Readiness & Point-in-Time Reliability Audit.

Performs a read-only readiness audit over cleaned source CSVs, the feature
manifest, and temporal cohort definitions without re-implementing the 39
structural validation checks in `ml.src.data.validation` or regenerating
production datasets/artifacts.

Produces explicit, separated readiness outputs:
  - `exploratory_research_status`: whether bounded exploratory/CV research is supported
  - `production_candidate_status`: whether a general (non-billing) production
    candidate is supported by independent label verification, holdout, and feature evidence
  - `billing_feature_eligibility`: whether billing (invoice/payment) features
    can be used in population-wide models
"""

from __future__ import annotations

import argparse
import json
import logging
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any, Mapping, Optional

import pandas as pd

from ml.src.evaluation.build_temporal_validation import (
    DEFAULT_CUTOFF_DATE,
    DEFAULT_HORIZON_DAYS,
    DEFAULT_TEMPORAL_REPORTS_DIR,
    DEFAULT_TEST_OBSERVATION_DATE,
    DEFAULT_TRAIN_OBSERVATION_DATE,
)
from ml.src.features.build_features import (
    DATASET_START_DATE,
    DEFAULT_PROCESSED_TABLES_DIR,
    ML_DIR,
    FeaturePipeline,
    to_relative_path,
)

logger = logging.getLogger(__name__)

DEFAULT_MANIFEST_PATH = ML_DIR / "reports" / "modeling" / "feature_manifest.json"
DEFAULT_DATA_READINESS_REPORTS_DIR = ML_DIR / "reports" / "modeling" / "data_readiness"
DEFAULT_TEMPORAL_SPLIT_SUMMARY_PATH = DEFAULT_TEMPORAL_REPORTS_DIR / "temporal_split_summary.json"

ID_CONCENTRATION_LEADING_BLOCK_THRESHOLD = 0.90
ID_CONCENTRATION_RANK_SPAN_RATIO_THRESHOLD = 0.50

REQUIRED_TABLE_COLUMNS: dict[str, tuple[str, ...]] = {
    "plans": ("plan_id", "plan_name", "monthly_price", "included_seats"),
    "accounts": ("account_id", "created_at", "region", "segment", "acquisition_channel"),
    "subscriptions": (
        "subscription_id",
        "account_id",
        "plan_id",
        "started_at",
        "ended_at",
        "status",
        "seats",
        "mrr",
    ),
    "invoices": ("invoice_id", "subscription_id", "invoice_date", "due_date", "amount_due", "invoice_status"),
    "payments": ("payment_id", "invoice_id", "attempted_at", "payment_status", "amount"),
}

ENTITY_HISTORY_SPECS: dict[str, dict[str, Any]] = {
    "accounts": {
        "entity_key": "account_id",
        "history_tables": ("account_history", "accounts_history"),
    },
    "subscriptions": {
        "entity_key": "subscription_id",
        "history_tables": ("subscription_history", "subscriptions_history"),
    },
    "plans": {
        "entity_key": "plan_id",
        "history_tables": ("plan_history", "plans_history"),
    },
}

VALIDITY_TIME_COLUMNS: tuple[str, ...] = (
    "effective_at",
    "valid_from",
    "changed_at",
    "recorded_at",
    "snapshot_date",
)

VALIDITY_END_TIME_COLUMNS: tuple[str, ...] = (
    "valid_to",
    "effective_to",
    "expires_at",
    "ended_at",
)


@dataclass(frozen=True)
class DataReadinessAuditConfig:
    """Configuration for the read-only ML data readiness audit."""

    tables_dir: Path = DEFAULT_PROCESSED_TABLES_DIR
    manifest_path: Path = DEFAULT_MANIFEST_PATH
    reports_dir: Path = DEFAULT_DATA_READINESS_REPORTS_DIR
    temporal_split_summary_path: Path = DEFAULT_TEMPORAL_SPLIT_SUMMARY_PATH
    train_observation_date: str = DEFAULT_TRAIN_OBSERVATION_DATE
    test_observation_date: str = DEFAULT_TEST_OBSERVATION_DATE
    cutoff_date: str = DEFAULT_CUTOFF_DATE
    horizon_days: int = DEFAULT_HORIZON_DAYS


def _validate_inputs(tables: Mapping[str, pd.DataFrame], manifest: Mapping[str, Any]) -> None:
    """Validate that required tables, columns, and manifest keys exist."""
    for table_name, required_cols in REQUIRED_TABLE_COLUMNS.items():
        if table_name not in tables:
            raise ValueError(f"Required source table '{table_name}' is missing from input tables.")
        df = tables[table_name]
        missing_cols = [col for col in required_cols if col not in df.columns]
        if missing_cols:
            raise ValueError(
                f"Source table '{table_name}' is missing required columns: {missing_cols}"
            )

    if "feature_columns" not in manifest or not isinstance(manifest["feature_columns"], list):
        raise ValueError("Feature manifest must contain a 'feature_columns' list.")


def _compute_id_concentration(
    all_subscription_ids: pd.Series,
    covered_ids: set[str],
) -> dict[str, Any]:
    """
    Compute descriptive sorted-ID rank statistics for `covered_ids` without
    assuming any specific ID prefix or that lexicographical order reflects
    true creation order.
    """
    ordered_ids = sorted(all_subscription_ids.dropna().astype(str).unique().tolist())
    total_count = len(ordered_ids)
    covered_in_universe = [sid for sid in ordered_ids if sid in covered_ids]
    covered_count = len(covered_in_universe)

    if total_count == 0 or covered_count == 0:
        return {
            "total_subscriptions": total_count,
            "covered_subscriptions": covered_count,
            "population_coverage_rate": 0.0,
            "min_sorted_rank": None,
            "max_sorted_rank": None,
            "rank_span": 0,
            "rank_span_ratio": 0.0,
            "span_density": 0.0,
            "in_leading_block_ratio": 0.0,
            "heuristic_id_order_concentrated": False,
        }

    rank_map = {sid: idx for idx, sid in enumerate(ordered_ids)}
    ranks = [rank_map[sid] for sid in covered_in_universe]
    min_rank = int(min(ranks))
    max_rank = int(max(ranks))
    rank_span = int(max_rank - min_rank + 1)
    in_leading_block = sum(1 for r in ranks if r < covered_count)

    population_rate = round(covered_count / total_count, 6)
    rank_span_ratio = round(rank_span / total_count, 6)
    span_density = round(covered_count / rank_span, 6)
    in_leading_block_ratio = round(in_leading_block / covered_count, 6)
    heuristic_concentrated = bool(
        covered_count < total_count
        and in_leading_block_ratio >= ID_CONCENTRATION_LEADING_BLOCK_THRESHOLD
        and rank_span_ratio <= ID_CONCENTRATION_RANK_SPAN_RATIO_THRESHOLD
    )

    return {
        "total_subscriptions": total_count,
        "covered_subscriptions": covered_count,
        "population_coverage_rate": population_rate,
        "min_sorted_rank": min_rank,
        "max_sorted_rank": max_rank,
        "rank_span": rank_span,
        "rank_span_ratio": rank_span_ratio,
        "span_density": span_density,
        "in_leading_block_ratio": in_leading_block_ratio,
        "heuristic_id_order_concentrated": heuristic_concentrated,
    }


def _descriptive_group_coverage(
    df: pd.DataFrame,
    group_col: str,
    indicator_col: str,
) -> list[dict[str, Any]]:
    """Compute descriptive coverage counts and rates by group without causal claims."""
    rows: list[dict[str, Any]] = []
    grouped = df.groupby(group_col, dropna=False, sort=True)[indicator_col]
    for group_val, series in grouped:
        total = int(len(series))
        covered = int(series.sum())
        rows.append(
            {
                group_col: "NULL" if pd.isna(group_val) else str(group_val),
                "total_subscriptions": total,
                "covered_subscriptions": covered,
                "coverage_rate": round(covered / total, 6) if total > 0 else 0.0,
            }
        )
    return rows


def audit_billing_coverage(
    tables: Mapping[str, pd.DataFrame],
    observation_dates: tuple[str, ...],
    cutoff_date: str,
    horizon_days: int,
) -> dict[str, Any]:
    """
    Audit population-wide and T0-cohort billing (invoice & payment) coverage.
    Payments are joined to subscriptions strictly via `invoices.invoice_id`.
    """
    subs = tables["subscriptions"]
    acc = tables["accounts"]
    inv = tables["invoices"]
    pay = tables["payments"]

    invoiced_subs = set(inv["subscription_id"].dropna().astype(str).unique())
    pay_with_sub = pay.merge(
        inv[["invoice_id", "subscription_id"]],
        on="invoice_id",
        how="left",
    )
    paid_subs = set(pay_with_sub["subscription_id"].dropna().astype(str).unique())

    invoice_concentration = _compute_id_concentration(subs["subscription_id"], invoiced_subs)
    payment_concentration = _compute_id_concentration(subs["subscription_id"], paid_subs)

    merged_desc = subs[["subscription_id", "account_id", "plan_id"]].merge(
        acc[["account_id", "segment"]],
        on="account_id",
        how="left",
    )
    merged_desc["has_any_invoice"] = merged_desc["subscription_id"].astype(str).isin(invoiced_subs)
    merged_desc["has_any_payment"] = merged_desc["subscription_id"].astype(str).isin(paid_subs)

    cohort_summaries: list[dict[str, Any]] = []
    for obs_date in observation_dates:
        pipeline = FeaturePipeline(
            observation_date=obs_date,
            cutoff_date=cutoff_date,
            horizons_days=[horizon_days],
        )
        horizon_end_dates, _ = pipeline.validate_dates_and_censoring(tables)
        cohort_df, cohort_stats = pipeline.create_modeling_cohort(subs)
        cohort_with_targets, _ = pipeline.compute_target_variables(cohort_df, horizon_end_dates)

        target_col = f"target_churn_{horizon_days}d"
        cohort_sub_ids = set(cohort_with_targets["subscription_id"].astype(str).unique())
        churn_sub_ids = set(
            cohort_with_targets.loc[cohort_with_targets[target_col] == 1, "subscription_id"]
            .astype(str)
            .unique()
        )
        billing_t0 = pipeline.compute_billing_coverage_at_t0(
            invoices_df=inv,
            payments_df=pay,
            cohort_subs=cohort_sub_ids,
            churn_ref_subs=churn_sub_ids,
            reference_horizon_days=horizon_days,
            reference_target_column=target_col,
        )

        elig_count = int(cohort_stats.included_in_cohort)
        inv_cov_count = int(billing_t0.cohort_subscriptions_with_invoices_at_t0)
        pay_cov_count = int(billing_t0.cohort_subscriptions_with_payments_at_t0)

        t0_inv_subs = set(
            inv.loc[inv["invoice_date"] <= obs_date, "subscription_id"].dropna().astype(str).unique()
        )
        has_inv_t0 = cohort_with_targets["subscription_id"].astype(str).isin(t0_inv_subs)
        churn_with_inv = (
            round(float(cohort_with_targets.loc[has_inv_t0, target_col].mean()), 6)
            if int(has_inv_t0.sum()) > 0
            else None
        )
        churn_without_inv = (
            round(float(cohort_with_targets.loc[~has_inv_t0, target_col].mean()), 6)
            if int((~has_inv_t0).sum()) > 0
            else None
        )

        cohort_summaries.append(
            {
                "observation_date": obs_date,
                "eligible_subscriptions": elig_count,
                "invoices_at_t0": int(billing_t0.invoices_at_t0),
                "payments_at_t0": int(billing_t0.payments_at_t0),
                "cohort_subscriptions_with_invoices_at_t0": inv_cov_count,
                "cohort_invoice_coverage_rate": round(inv_cov_count / elig_count, 6) if elig_count > 0 else 0.0,
                "cohort_subscriptions_with_payments_at_t0": pay_cov_count,
                "cohort_payment_coverage_rate": round(pay_cov_count / elig_count, 6) if elig_count > 0 else 0.0,
                "descriptive_churn_rate_with_invoices_at_t0": churn_with_inv,
                "descriptive_churn_rate_without_invoices_at_t0": churn_without_inv,
            }
        )

    return {
        "population_invoice_coverage": invoice_concentration,
        "population_payment_coverage": payment_concentration,
        "heuristic_metadata": {
            "classification_nature": "descriptive_heuristic_only",
            "leading_block_threshold": ID_CONCENTRATION_LEADING_BLOCK_THRESHOLD,
            "rank_span_ratio_threshold": ID_CONCENTRATION_RANK_SPAN_RATIO_THRESHOLD,
            "sorted_id_order_note": (
                "Lexicographical subscription_id ordering is not verified to represent actual "
                "source creation order; heuristic concentration is not proof of causality or selection bias."
            ),
        },
        "descriptive_coverage_by_plan": _descriptive_group_coverage(merged_desc, "plan_id", "has_any_invoice"),
        "descriptive_coverage_by_segment": _descriptive_group_coverage(merged_desc, "segment", "has_any_invoice"),
        "cohort_t0_coverage": cohort_summaries,
        "note": (
            "Descriptive coverage only; no causal or statistical significance claims are made. "
            "Billing records are evaluated strictly on or before T0."
        ),
    }


def audit_temporal_density(
    tables: Mapping[str, pd.DataFrame],
    declared_start_date: str,
    declared_end_date: str,
    independently_verified: bool,
) -> dict[str, Any]:
    """
    Inspect quarterly event density across the full declared coverage window
    [declared_start_date, declared_end_date].

    Distinguishes leading, interior, and trailing zero-event quarters without
    automatically declaring zero-event quarters as data outages.
    """
    date_specs = (
        ("accounts", "created_at"),
        ("subscriptions", "started_at"),
        ("subscriptions", "ended_at"),
        ("invoices", "invoice_date"),
        ("payments", "attempted_at"),
    )
    declared_start_dt = pd.to_datetime(declared_start_date).normalize()
    declared_end_dt = pd.to_datetime(declared_end_date).normalize()
    if declared_start_dt > declared_end_dt:
        raise ValueError(
            f"declared_start_date ({declared_start_date}) cannot exceed declared_end_date ({declared_end_date})."
        )

    all_quarters = pd.period_range(
        start=pd.Period(declared_start_dt, freq="Q"),
        end=pd.Period(declared_end_dt, freq="Q"),
        freq="Q",
    )
    results: dict[str, Any] = {}

    for table_name, col_name in date_specs:
        parsed = pd.to_datetime(tables[table_name][col_name], errors="coerce").dropna()
        key = f"{table_name}.{col_name}"
        if parsed.empty:
            quarter_entries = [
                {
                    "quarter": str(q),
                    "count": 0,
                    "is_partial_period": bool(
                        q.start_time.normalize() < declared_start_dt
                        or q.end_time.normalize() > declared_end_dt
                    ),
                    "zero_event_position": "no_observed_events",
                }
                for q in all_quarters
            ]
            results[key] = {
                "valid_count": 0,
                "missing_count": int(len(tables[table_name])),
                "declared_coverage_start_date": declared_start_date,
                "declared_coverage_end_date": declared_end_date,
                "observed_min_date": None,
                "observed_max_date": None,
                "days_between_observed_max_and_declared_end": None,
                "quarters": quarter_entries,
                "partial_quarters": [e["quarter"] for e in quarter_entries if e["is_partial_period"]],
                "leading_zero_quarters": [],
                "interior_zero_quarters": [],
                "trailing_zero_quarters": [],
                "zero_event_periods_not_auto_classified_as_outage": True,
                "completeness_claim": (
                    "unverified_source_capture" if not independently_verified else "verified"
                ),
            }
            continue

        obs_min = parsed.min().normalize()
        obs_max = parsed.max().normalize()
        obs_min_q = pd.Period(obs_min, freq="Q")
        obs_max_q = pd.Period(obs_max, freq="Q")
        q_counts = parsed.dt.to_period("Q").value_counts().sort_index()

        quarter_entries = []
        partial_quarters: list[str] = []
        leading_zero_quarters: list[str] = []
        interior_zero_quarters: list[str] = []
        trailing_zero_quarters: list[str] = []

        for q in all_quarters:
            q_start = q.start_time.normalize()
            q_end = q.end_time.normalize()
            count = int(q_counts.get(q, 0))
            is_partial = bool(q_start < declared_start_dt or q_end > declared_end_dt)
            if is_partial:
                partial_quarters.append(str(q))

            zero_pos: Optional[str] = None
            if count == 0:
                if q < obs_min_q:
                    zero_pos = "leading"
                    leading_zero_quarters.append(str(q))
                elif q > obs_max_q:
                    zero_pos = "trailing"
                    trailing_zero_quarters.append(str(q))
                else:
                    zero_pos = "interior"
                    interior_zero_quarters.append(str(q))

            quarter_entries.append(
                {
                    "quarter": str(q),
                    "count": count,
                    "is_partial_period": is_partial,
                    "zero_event_position": zero_pos,
                }
            )

        gap_days = int((declared_end_dt - obs_max).days)
        results[key] = {
            "valid_count": int(len(parsed)),
            "missing_count": int(tables[table_name][col_name].isna().sum()),
            "declared_coverage_start_date": declared_start_date,
            "declared_coverage_end_date": declared_end_date,
            "observed_min_date": obs_min.strftime("%Y-%m-%d"),
            "observed_max_date": obs_max.strftime("%Y-%m-%d"),
            "days_between_observed_max_and_declared_end": gap_days,
            "quarters": quarter_entries,
            "partial_quarters": partial_quarters,
            "leading_zero_quarters": leading_zero_quarters,
            "interior_zero_quarters": interior_zero_quarters,
            "trailing_zero_quarters": trailing_zero_quarters,
            "zero_event_periods_not_auto_classified_as_outage": True,
            "completeness_claim": (
                "unverified_source_capture" if not independently_verified else "verified"
            ),
        }

    return results


def _check_source_date_derivation_for_cohorts(
    tables: Mapping[str, pd.DataFrame],
    observation_dates: tuple[str, ...],
) -> dict[str, dict[str, Any]]:
    """
    Validate presence, parseability, and <= T0 bounds for `accounts.created_at`
    and `subscriptions.started_at` across eligible cohorts.
    """
    subs = tables["subscriptions"]
    acc = tables["accounts"]

    acc_dates_all = pd.to_datetime(acc["created_at"], errors="coerce")
    sub_dates_all = pd.to_datetime(subs["started_at"], errors="coerce")

    created_ok = True
    started_ok = True
    details: dict[str, dict[str, Any]] = {}

    for obs_date in observation_dates:
        pipeline = FeaturePipeline(observation_date=obs_date)
        cohort_df, _ = pipeline.create_modeling_cohort(subs)

        cohort_sub_dates = pd.to_datetime(cohort_df["started_at"], errors="coerce")
        sub_valid = bool(
            cohort_sub_dates.notna().all()
            and (cohort_sub_dates <= pd.to_datetime(obs_date)).all()
        )
        started_ok = started_ok and sub_valid

        merged_acc = cohort_df[["subscription_id", "account_id"]].merge(
            acc[["account_id", "created_at"]],
            on="account_id",
            how="left",
        )
        cohort_acc_dates = pd.to_datetime(merged_acc["created_at"], errors="coerce")
        acc_valid = bool(
            cohort_acc_dates.notna().all()
            and (cohort_acc_dates <= pd.to_datetime(obs_date)).all()
        )
        created_ok = created_ok and acc_valid

        details[obs_date] = {
            "cohort_size": int(len(cohort_df)),
            "subscriptions_started_at_valid_and_le_t0": sub_valid,
            "accounts_created_at_valid_and_le_t0": acc_valid,
        }

    return {
        "accounts.created_at": {
            "parseable_non_null_total": int(acc_dates_all.notna().sum()),
            "all_cohorts_valid_and_le_t0": created_ok,
            "cohorts": details,
        },
        "subscriptions.started_at": {
            "parseable_non_null_total": int(sub_dates_all.notna().sum()),
            "all_cohorts_valid_and_le_t0": started_ok,
            "cohorts": details,
        },
    }


def _evaluate_feature_historical_snapshot(
    tables: Mapping[str, pd.DataFrame],
    source_table: str,
    source_column: str,
    cohort_entities_by_t0: Mapping[str, dict[str, set[str]]],
) -> dict[str, Any]:
    """
    Evaluate whether a matching historical snapshot/audit table covers the
    exact entity key, source column, and T0 validity interval for the cohort.

    Returns one of:
      - `no_snapshot`
      - `partial_snapshot_coverage`
      - `full_cohort_snapshot_coverage`
    """
    spec = ENTITY_HISTORY_SPECS.get(source_table)
    if spec is None:
        return {
            "snapshot_coverage_status": "no_snapshot",
            "historical_snapshot_verified": False,
            "covered_entities": 0,
            "missing_entities": 0,
            "total_entities": 0,
            "snapshot_coverage_rate": 0.0,
            "cohorts": {},
            "note": f"No historical snapshot specification for source table '{source_table}'.",
        }

    entity_key = spec["entity_key"]
    matched_df: Optional[pd.DataFrame] = None
    matched_table_name: Optional[str] = None
    start_col: Optional[str] = None
    end_col: Optional[str] = None

    for hist_table in spec["history_tables"]:
        if hist_table not in tables:
            continue
        hist_df = tables[hist_table]
        if hist_df.empty:
            continue
        if entity_key not in hist_df.columns or source_column not in hist_df.columns:
            continue
        start_cols = [c for c in VALIDITY_TIME_COLUMNS if c in hist_df.columns]
        if not start_cols:
            continue
        matched_df = hist_df
        matched_table_name = hist_table
        start_col = start_cols[0]
        end_cols = [c for c in VALIDITY_END_TIME_COLUMNS if c in hist_df.columns]
        end_col = end_cols[0] if end_cols else None
        break

    if matched_df is None or start_col is None or matched_table_name is None:
        return {
            "snapshot_coverage_status": "no_snapshot",
            "historical_snapshot_verified": False,
            "covered_entities": 0,
            "missing_entities": 0,
            "total_entities": 0,
            "snapshot_coverage_rate": 0.0,
            "cohorts": {},
            "note": (
                f"No historical snapshot table covering entity '{entity_key}', column '{source_column}', "
                "and validity timestamp."
            ),
        }

    start_ts = pd.to_datetime(matched_df[start_col], errors="coerce")
    if end_col is not None:
        raw_end = matched_df[end_col]
        end_ts = pd.to_datetime(raw_end, errors="coerce")
        end_is_open = raw_end.isna()
    else:
        end_ts = None
        end_is_open = None

    cohort_details: dict[str, dict[str, Any]] = {}
    all_full = True
    total_sum = 0
    covered_sum = 0

    for obs_date, entity_sets in cohort_entities_by_t0.items():
        required_ids = entity_sets.get(source_table, set())
        total_n = len(required_ids)
        t0_dt = pd.to_datetime(obs_date)

        valid_mask = start_ts.notna() & (start_ts <= t0_dt)
        if end_ts is not None and end_is_open is not None:
            valid_mask = valid_mask & (end_is_open | (end_ts.notna() & (end_ts >= t0_dt)))

        valid_ids = set(
            matched_df.loc[valid_mask, entity_key].dropna().astype(str).unique()
        )
        covered_ids = required_ids.intersection(valid_ids)
        covered_n = len(covered_ids)
        missing_n = total_n - covered_n
        rate = round(covered_n / total_n, 6) if total_n > 0 else 0.0

        if total_n == 0 or covered_n < total_n:
            all_full = False

        total_sum += total_n
        covered_sum += covered_n
        cohort_details[obs_date] = {
            "total_entities": total_n,
            "covered_entities": covered_n,
            "missing_entities": missing_n,
            "snapshot_coverage_rate": rate,
        }

    overall_rate = round(covered_sum / total_sum, 6) if total_sum > 0 else 0.0
    if all_full and total_sum > 0:
        status = "full_cohort_snapshot_coverage"
        verified = True
    else:
        status = "partial_snapshot_coverage"
        verified = False

    return {
        "snapshot_coverage_status": status,
        "historical_snapshot_verified": verified,
        "covered_entities": covered_sum,
        "missing_entities": total_sum - covered_sum,
        "total_entities": total_sum,
        "snapshot_coverage_rate": overall_rate,
        "cohorts": cohort_details,
        "note": (
            f"Matched historical snapshot table '{matched_table_name}' ({entity_key}, {source_column}, "
            f"start={start_col}, end={end_col or 'none'}): {covered_sum}/{total_sum} "
            f"({overall_rate:.2%}) cohort entity-observations covered at T0."
        ),
    }


def audit_feature_temporal_reliability(
    manifest: Mapping[str, Any],
    tables: Mapping[str, pd.DataFrame],
    observation_dates: tuple[str, ...],
    feature_source_evidence: Optional[Mapping[str, bool]] = None,
) -> dict[str, Any]:
    """
    Compare feature manifest temporal reliability claims against source evidence,
    separating T0 derivation validity from explicit feature-level source capture
    reliability evidence.
    """
    date_checks = _check_source_date_derivation_for_cohorts(tables, observation_dates)

    subs = tables["subscriptions"]
    cohort_entities_by_t0: dict[str, dict[str, set[str]]] = {}
    for obs_date in observation_dates:
        cohort_df, _ = FeaturePipeline(observation_date=obs_date).create_modeling_cohort(subs)
        cohort_entities_by_t0[obs_date] = {
            "accounts": set(cohort_df["account_id"].dropna().astype(str).unique()),
            "subscriptions": set(cohort_df["subscription_id"].dropna().astype(str).unique()),
            "plans": set(cohort_df["plan_id"].dropna().astype(str).unique()),
        }

    feature_audits: list[dict[str, Any]] = []
    unverified_or_assumed_features: list[str] = []
    manifest_claims_discrepancies: list[str] = []
    evidence_map = feature_source_evidence or {}

    date_feature_source_map = {
        "account_age_days_at_t0": "accounts.created_at",
        "subscription_tenure_days_at_t0": "subscriptions.started_at",
        "subscription_start_month": "subscriptions.started_at",
    }

    for feat in manifest["feature_columns"]:
        name = str(feat["name"])
        declared = str(feat.get("temporal_reliability", "unknown"))
        source_table = str(feat.get("source_table", ""))
        source_col = str(feat.get("source_column", ""))
        feature_level_verified = bool(
            feat.get("source_capture_independently_verified", False)
            or evidence_map.get(name, False)
        )

        if name in date_feature_source_map:
            date_key = date_feature_source_map[name]
            date_ok = bool(date_checks[date_key]["all_cohorts_valid_and_le_t0"])
            derivation_status = (
                "verified_from_t0_bounded_source_date"
                if date_ok
                else "unverified_or_invalid_source_dates"
            )
            source_reliability_status = (
                "independently_verified"
                if feature_level_verified and date_ok
                else "unverified_source_capture"
            )
            if not date_ok or not feature_level_verified:
                unverified_or_assumed_features.append(name)
            rationale = (
                f"T0-bounded derivation from '{date_key}' valid={date_ok}; "
                f"explicit feature-level source capture evidence={feature_level_verified}."
            )
            snapshot_info: dict[str, Any] = {
                "snapshot_coverage_status": "not_applicable_date_anchored",
                "historical_snapshot_verified": False,
                "covered_entities": None,
                "missing_entities": None,
                "total_entities": None,
                "snapshot_coverage_rate": None,
            }
        else:
            snapshot_info = _evaluate_feature_historical_snapshot(
                tables=tables,
                source_table=source_table,
                source_column=source_col,
                cohort_entities_by_t0=cohort_entities_by_t0,
            )
            snap_status = snapshot_info["snapshot_coverage_status"]
            if snap_status == "full_cohort_snapshot_coverage":
                derivation_status = "verified_from_historical_snapshot"
                source_reliability_status = (
                    "independently_verified"
                    if feature_level_verified
                    else "unverified_source_capture"
                )
                if not feature_level_verified:
                    unverified_or_assumed_features.append(name)
            elif snap_status == "partial_snapshot_coverage":
                derivation_status = "partial_historical_snapshot_coverage"
                source_reliability_status = "unverified_source_capture"
                unverified_or_assumed_features.append(name)
                if declared == "verified":
                    manifest_claims_discrepancies.append(name)
            else:
                derivation_status = "not_date_anchored_static_attribute"
                source_reliability_status = "unverified_without_historical_snapshot"
                unverified_or_assumed_features.append(name)
                if declared == "verified":
                    manifest_claims_discrepancies.append(name)
            rationale = snapshot_info["note"]

        feature_audits.append(
            {
                "feature": name,
                "source_table": source_table,
                "source_column": source_col,
                "manifest_declared_reliability": declared,
                "feature_source_capture_verified": feature_level_verified,
                "point_in_time_derivation_status": derivation_status,
                "source_event_reliability_status": source_reliability_status,
                "snapshot_coverage_status": snapshot_info["snapshot_coverage_status"],
                "historical_snapshot_verified": snapshot_info["historical_snapshot_verified"],
                "snapshot_covered_entities": snapshot_info["covered_entities"],
                "snapshot_missing_entities": snapshot_info["missing_entities"],
                "snapshot_total_entities": snapshot_info["total_entities"],
                "snapshot_coverage_rate": snapshot_info["snapshot_coverage_rate"],
                "rationale": rationale,
            }
        )

    quarantined_temporal = [
        str(col["name"])
        for col in manifest.get("excluded_columns", [])
        if col.get("category") in {"unverified_temporal", "low_population_coverage"}
    ]

    return {
        "source_date_checks": date_checks,
        "features": feature_audits,
        "unverified_or_assumed_features": unverified_or_assumed_features,
        "manifest_verified_without_source_audit_log": manifest_claims_discrepancies,
        "quarantined_temporal_or_low_coverage_columns": quarantined_temporal,
    }


def build_readiness_decision(
    billing_audit: Mapping[str, Any],
    feature_audit: Mapping[str, Any],
    source_coverage_independently_verified: bool,
    has_independent_external_holdout: bool,
) -> dict[str, Any]:
    """
    Produce explicit exploratory vs general production-candidate vs billing-feature
    eligibility decisions.
    """
    blocking_reasons: list[str] = []
    exploratory_constraints: list[str] = []

    if not source_coverage_independently_verified:
        blocking_reasons.append(
            "source_coverage.independently_verified is false: label observability through cutoff "
            "is declared by source rather than independently verified."
        )
    if not has_independent_external_holdout:
        blocking_reasons.append(
            "No untouched independent external holdout exists; existing 2024 cohort was reused "
            "across prior experiments."
        )

    missing_snapshot_or_unverified = [
        f["feature"]
        for f in feature_audit["features"]
        if f["source_event_reliability_status"] != "independently_verified"
    ]
    if missing_snapshot_or_unverified:
        blocking_reasons.append(
            "Model features lack independent source reliability or historical snapshot verification: "
            + ", ".join(missing_snapshot_or_unverified)
        )

    pop_inv = billing_audit["population_invoice_coverage"]
    billing_concentrated = bool(pop_inv["heuristic_id_order_concentrated"])
    billing_eligibility = {
        "status": "restricted_to_subset_only" if billing_concentrated or pop_inv["population_coverage_rate"] < 1.0 else "eligible",
        "eligible_for_population_wide_models": not billing_concentrated and pop_inv["population_coverage_rate"] == 1.0,
        "population_invoice_coverage_rate": pop_inv["population_coverage_rate"],
        "heuristic_id_order_concentrated": billing_concentrated,
        "reason": (
            f"Billing records cover {pop_inv['covered_subscriptions']}/{pop_inv['total_subscriptions']} "
            f"({pop_inv['population_coverage_rate']:.2%}) subscriptions; they are restricted to a subset "
            "and do not support population-wide billing features, though non-billing models are not "
            "blocked by billing coverage alone."
        ),
    }

    exploratory_constraints.append(
        "Use training-only CV for feature/model exploration; do not treat 2024 cohort as an independent holdout."
    )
    exploratory_constraints.append(
        "Do not generalize billing features from the covered subset to the full population."
    )
    exploratory_constraints.append(
        "Distinguish T0-bounded date derivation from independent source event reliability in all reports."
    )

    production_status = "blocked" if blocking_reasons else "eligible_for_review"
    exploratory_status = "allowed_with_constraints"

    return {
        "exploratory_research_status": exploratory_status,
        "production_candidate_status": production_status,
        "billing_feature_eligibility": billing_eligibility,
        "blocking_reasons": blocking_reasons,
        "exploratory_constraints": exploratory_constraints,
    }


def _translate_blocking_reason_tr(reason: str) -> str:
    """Translate standard blocking reason strings for Markdown presentation."""
    if reason.startswith("source_coverage.independently_verified is false:"):
        return (
            "`source_coverage.independently_verified` değeri `false` durumundadır: "
            "kesim tarihine kadar etiket gözlemlenebilirliği bağımsız olarak doğrulanmamış, "
            "yalnızca kaynak beyanına dayanmaktadır."
        )
    if reason.startswith("No untouched independent external holdout exists"):
        return (
            "Dokunulmamış bağımsız bir dış tutma (external holdout) veri seti bulunmamaktadır; "
            "mevcut 2024 kohortu önceki deneylerde yeniden kullanılmıştır."
        )
    prefix = "Model features lack independent source reliability or historical snapshot verification: "
    if reason.startswith(prefix):
        feats = [f.strip() for f in reason[len(prefix):].split(",") if f.strip()]
        feats_formatted = ", ".join(f"`{f}`" for f in feats)
        return (
            "Model özellikleri bağımsız kaynak güvenilirliği veya tarihsel anlık görüntü "
            f"(historical snapshot) doğrulamasından yoksundur: {feats_formatted}"
        )
    return reason


def _translate_exploratory_constraint_tr(constraint: str) -> str:
    """Translate standard exploratory constraint strings for Markdown presentation."""
    mapping = {
        "Use training-only CV for feature/model exploration; do not treat 2024 cohort as an independent holdout.": (
            "Özellik ve model keşfi için yalnızca eğitim verisine dayalı çapraz doğrulama (training-only CV) "
            "kullanın; 2024 kohortunu bağımsız bir dış tutma (holdout) seti olarak değerlendirmeyin."
        ),
        "Do not generalize billing features from the covered subset to the full population.": (
            "Kapsanan alt kümeden türetilen faturalandırma özelliklerini tüm popülasyona genellemeyin."
        ),
        "Distinguish T0-bounded date derivation from independent source event reliability in all reports.": (
            "Tüm raporlarda `T0` sınırına bağlı tarih türetimi ile bağımsız kaynak olay güvenilirliğini "
            "açıkça birbirinden ayırın."
        ),
    }
    return mapping.get(constraint, constraint)


def _render_markdown_report(summary: Mapping[str, Any]) -> str:
    """Render deterministic Turkish Markdown audit report."""
    decision = summary["decision"]
    billing = summary["billing_coverage"]
    features = summary["feature_temporal_reliability"]
    source_cov = summary["source_coverage_and_holdout"]
    billing_elig = decision["billing_feature_eligibility"]
    pop_inv = billing["population_invoice_coverage"]
    pop_pay = billing["population_payment_coverage"]

    lines: list[str] = [
        "# ML Veri Hazırlık ve Zaman Noktası (Point-in-Time) Denetim Raporu",
        "",
        "## 1. Hazırlık Kararları",
        "",
        f"- **Keşifsel Araştırma Durumu:** `{decision['exploratory_research_status']}`",
        f"- **Üretim Adayı Durumu (Genel Modeller):** `{decision['production_candidate_status']}`",
        f"- **Faturalandırma Özelliği Uygunluğu:** `{billing_elig['status']}` "
        f"(tüm popülasyon için uygunluk: `{billing_elig['eligible_for_population_wide_models']}`)",
        f"- **Kaynak Kapsamı Bağımsız Doğrulandı mı?:** `{source_cov['independently_verified']}`",
        f"- **Bağımsız Dış Tutma (External Holdout) Mevcut mu?:** `{source_cov['has_independent_external_holdout']}`",
        "",
        "### Engelleyici Nedenler (Üretim Adayı)",
    ]
    for reason in decision["blocking_reasons"]:
        lines.append(f"- {_translate_blocking_reason_tr(reason)}")

    billing_note_tr = (
        f"Faturalandırma kayıtları `{pop_inv['covered_subscriptions']}/{pop_inv['total_subscriptions']}` "
        f"(%{pop_inv['population_coverage_rate'] * 100:.2f}) aboneliği kapsamaktadır; yalnızca belirli bir alt kümeyle "
        "sınırlı olduğundan tüm popülasyona yönelik faturalandırma özelliklerini desteklemez. Ancak faturalandırma "
        "dışındaki modeller yalnızca bu kapsam eksikliği nedeniyle engellenmemektedir."
    )

    lines.extend(
        [
            "",
            "### Faturalandırma Özelliği Uygunluk Notu",
            f"- {billing_note_tr}",
            "",
            "### Keşifsel Araştırma Kısıtları",
        ]
    )
    for constraint in decision["exploratory_constraints"]:
        lines.append(f"- {_translate_exploratory_constraint_tr(constraint)}")

    lines.extend(
        [
            "",
            "## 2. Faturalandırma Kapsamı ve Sıralı Kimlik (Sorted-ID) Özeti (Tanımlayıcı)",
            "",
            f"- **Faturalar (Invoices):** `{pop_inv['covered_subscriptions']}/{pop_inv['total_subscriptions']}` "
            f"(`%{pop_inv['population_coverage_rate'] * 100:.2f}`), sıra aralığı `{pop_inv['min_sorted_rank']}`–`{pop_inv['max_sorted_rank']}`, "
            f"öncü blok oranı `%{pop_inv['in_leading_block_ratio'] * 100:.2f}`, "
            f"sezgisel kimlik-sırası yoğunlaşması: `{pop_inv['heuristic_id_order_concentrated']}`",
            f"- **Ödemeler (faturalar üzerinden birleştirilmiş):** `{pop_pay['covered_subscriptions']}/{pop_pay['total_subscriptions']}` "
            f"(`%{pop_pay['population_coverage_rate'] * 100:.2f}`), sıra aralığı `{pop_pay['min_sorted_rank']}`–`{pop_pay['max_sorted_rank']}`, "
            f"öncü blok oranı `%{pop_pay['in_leading_block_ratio'] * 100:.2f}`, "
            f"sezgisel kimlik-sırası yoğunlaşması: `{pop_pay['heuristic_id_order_concentrated']}`",
            "- *Sözlüksel (lexicographical) `subscription_id` sıralamasının gerçek kaynak oluşturma sırasını temsil ettiği "
            "doğrulanmamıştır; sezgisel yoğunlaşma nedensellik veya seçim yanlılığı (selection bias) kanıtı değildir.*",
            "",
            "| Kohort $T_0$ | Uygun Abonelik | $T_0$ Öncesi/Anı Fatura | Abonelik Fatura Kapsamı | $T_0$ Öncesi/Anı Ödeme | Abonelik Ödeme Kapsamı |",
            "|---|---:|---:|---:|---:|---:|",
        ]
    )
    for row in billing["cohort_t0_coverage"]:
        lines.append(
            f"| {row['observation_date']} | {row['eligible_subscriptions']} | {row['invoices_at_t0']} | "
            f"{row['cohort_subscriptions_with_invoices_at_t0']}/{row['eligible_subscriptions']} "
            f"(%{row['cohort_invoice_coverage_rate'] * 100:.2f}) | {row['payments_at_t0']} | "
            f"{row['cohort_subscriptions_with_payments_at_t0']}/{row['eligible_subscriptions']} "
            f"(%{row['cohort_payment_coverage_rate'] * 100:.2f}) |"
        )

    lines.extend(
        [
            "",
            "## 3. Özelliklerin Zaman Noktası (Point-in-Time) Türetimi ve Kaynak Olay Güvenilirliği",
            "",
            "| Özellik | Manifest Beyanı | Zaman Noktası (Point-in-Time) Türetimi | Kaynak Olay Güvenilirliği |",
            "|---|---|---|---|",
        ]
    )
    for feat in features["features"]:
        lines.append(
            f"| `{feat['feature']}` | `{feat['manifest_declared_reliability']}` | "
            f"`{feat['point_in_time_derivation_status']}` | `{feat['source_event_reliability_status']}` |"
        )

    lines.extend(
        [
            "",
            "## 4. Beyan Edilen Kapsam Penceresi Boyunca Zamansal Yoğunluk",
            "",
            "| Tarih Sütunu | Geçerli | Eksik | En Erken Tarih | En Geç Tarih | Beyan Edilen Bitişten Önceki Gün | Sondaki Sıfır Çeyrekler | Ara Sıfır Çeyrekler |",
            "|---|---:|---:|---|---|---:|---|---|",
        ]
    )
    for col_key, td in summary["temporal_density"].items():
        trailing_str = ", ".join(td["trailing_zero_quarters"]) if td["trailing_zero_quarters"] else "Yok"
        interior_str = ", ".join(td["interior_zero_quarters"]) if td["interior_zero_quarters"] else "Yok"
        lines.append(
            f"| `{col_key}` | {td['valid_count']} | {td['missing_count']} | "
            f"{td['observed_min_date']} | {td['observed_max_date']} | "
            f"{td['days_between_observed_max_and_declared_end']} | {trailing_str} | {interior_str} |"
        )

    lines.append("")
    return "\n".join(lines)


def run_data_readiness_audit_from_tables(
    tables: Mapping[str, pd.DataFrame],
    manifest: Mapping[str, Any],
    config: DataReadinessAuditConfig,
    temporal_split_summary: Optional[Mapping[str, Any]] = None,
    feature_source_evidence: Optional[Mapping[str, bool]] = None,
) -> dict[str, Any]:
    """
    Execute the read-only data readiness audit on already-loaded DataFrames
    without mutating inputs or regenerating production datasets.
    """
    _validate_inputs(tables, manifest)

    observation_dates = (config.train_observation_date, config.test_observation_date)
    manifest_source_cov = manifest.get("source_coverage", {})
    declared_start_date = str(manifest_source_cov.get("coverage_start_date", DATASET_START_DATE))
    declared_end_date = str(manifest_source_cov.get("coverage_end_date", config.cutoff_date))

    pipeline = FeaturePipeline(
        observation_date=config.test_observation_date,
        cutoff_date=config.cutoff_date,
        horizons_days=[config.horizon_days],
    )
    _, source_cov_report = pipeline.validate_dates_and_censoring(tables)

    independently_verified = bool(manifest_source_cov.get("independently_verified", False))
    has_independent_holdout = bool(
        (temporal_split_summary or {}).get("is_independent_external_holdout", False)
    )

    billing_audit = audit_billing_coverage(
        tables=tables,
        observation_dates=observation_dates,
        cutoff_date=config.cutoff_date,
        horizon_days=config.horizon_days,
    )
    temporal_density = audit_temporal_density(
        tables=tables,
        declared_start_date=declared_start_date,
        declared_end_date=declared_end_date,
        independently_verified=independently_verified,
    )
    feature_audit = audit_feature_temporal_reliability(
        manifest=manifest,
        tables=tables,
        observation_dates=observation_dates,
        feature_source_evidence=feature_source_evidence,
    )

    decision = build_readiness_decision(
        billing_audit=billing_audit,
        feature_audit=feature_audit,
        source_coverage_independently_verified=independently_verified,
        has_independent_external_holdout=has_independent_holdout,
    )

    return {
        "audit_version": "1.1.0",
        "config": {
            "tables_dir": to_relative_path(config.tables_dir),
            "manifest_path": to_relative_path(config.manifest_path),
            "train_observation_date": config.train_observation_date,
            "test_observation_date": config.test_observation_date,
            "cutoff_date": config.cutoff_date,
            "horizon_days": config.horizon_days,
        },
        "source_coverage_and_holdout": {
            **asdict(source_cov_report),
            "has_independent_external_holdout": has_independent_holdout,
        },
        "billing_coverage": billing_audit,
        "temporal_density": temporal_density,
        "feature_temporal_reliability": feature_audit,
        "decision": decision,
    }


def run_data_readiness_audit(
    config: Optional[DataReadinessAuditConfig] = None,
    write_reports: bool = True,
) -> dict[str, Any]:
    """Load source CSVs and manifest from disk and run the read-only audit."""
    cfg = config or DataReadinessAuditConfig()

    pipeline = FeaturePipeline(
        tables_dir=cfg.tables_dir,
        observation_date=cfg.test_observation_date,
        cutoff_date=cfg.cutoff_date,
        horizons_days=[cfg.horizon_days],
    )
    tables = pipeline.load_clean_tables()

    if not cfg.manifest_path.exists():
        raise FileNotFoundError(f"Feature manifest not found at {cfg.manifest_path}")
    with open(cfg.manifest_path, "r", encoding="utf-8") as f:
        manifest = json.load(f)

    temporal_split_summary: Optional[dict[str, Any]] = None
    if cfg.temporal_split_summary_path.exists():
        with open(cfg.temporal_split_summary_path, "r", encoding="utf-8") as f:
            temporal_split_summary = json.load(f)

    summary = run_data_readiness_audit_from_tables(
        tables=tables,
        manifest=manifest,
        config=cfg,
        temporal_split_summary=temporal_split_summary,
    )

    if write_reports:
        cfg.reports_dir.mkdir(parents=True, exist_ok=True)
        json_path = cfg.reports_dir / "data_readiness_audit.json"
        md_path = cfg.reports_dir / "data_readiness_audit.md"
        with open(json_path, "w", encoding="utf-8") as f:
            json.dump(summary, f, indent=2)
            f.write("\n")
        with open(md_path, "w", encoding="utf-8") as f:
            f.write(_render_markdown_report(summary))
        logger.info("Data readiness audit reports written to %s", to_relative_path(cfg.reports_dir))

    return summary


def main() -> None:
    parser = argparse.ArgumentParser(description="Run read-only ML data readiness & point-in-time audit.")
    parser.add_argument("--tables-dir", type=Path, default=DEFAULT_PROCESSED_TABLES_DIR)
    parser.add_argument("--manifest-path", type=Path, default=DEFAULT_MANIFEST_PATH)
    parser.add_argument("--reports-dir", type=Path, default=DEFAULT_DATA_READINESS_REPORTS_DIR)
    args = parser.parse_args()

    cfg = DataReadinessAuditConfig(
        tables_dir=args.tables_dir,
        manifest_path=args.manifest_path,
        reports_dir=args.reports_dir,
    )
    run_data_readiness_audit(config=cfg, write_reports=True)


if __name__ == "__main__":
    main()
