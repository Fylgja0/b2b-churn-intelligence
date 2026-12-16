"""
Isolated Point-in-Time Safe Experimental Feature Engineering.

Implements controlled, deterministic feature transformations for the
T0 = 2023-12-31 training-only CV feature-engineering research experiment:
  - `baseline`
  - `activation_lag_added`
  - `cyclical_month_replacement`
  - `log1p_tenure_replacement`
  - `combined_all`

Does NOT modify `ml/reports/modeling/feature_manifest.json`, production
feature schemas, or existing `FeaturePipeline` / `ModelRegistry` outputs.
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import Any

import numpy as np
import pandas as pd

from ml.src.models.experiment_config import (
    SCENARIO_DROPPED_FEATURES,
    SCENARIO_REGION_EXCLUDED,
    SCENARIO_REGION_INCLUDED,
    VALID_SCENARIOS,
)

CANDIDATE_BASELINE = "baseline"
CANDIDATE_ACTIVATION_LAG = "activation_lag_added"
CANDIDATE_CYCLICAL_MONTH = "cyclical_month_replacement"
CANDIDATE_LOG1P_TENURE = "log1p_tenure_replacement"
CANDIDATE_COMBINED_ALL = "combined_all"

CANDIDATE_VARIANTS: tuple[str, ...] = (
    CANDIDATE_BASELINE,
    CANDIDATE_ACTIVATION_LAG,
    CANDIDATE_CYCLICAL_MONTH,
    CANDIDATE_LOG1P_TENURE,
    CANDIDATE_COMBINED_ALL,
)

BASELINE_CATEGORICAL_FEATURES: tuple[str, ...] = (
    "region",
    "segment",
    "acquisition_channel",
    "plan_name",
)

BASELINE_NUMERIC_FEATURES: tuple[str, ...] = (
    "account_age_days_at_t0",
    "subscription_tenure_days_at_t0",
    "subscription_start_month",
)

ACTIVATION_LAG_FEATURE = "account_subscription_activation_lag_days"
CYCLICAL_MONTH_SIN_FEATURE = "subscription_start_month_sin"
CYCLICAL_MONTH_COS_FEATURE = "subscription_start_month_cos"
LOG1P_TENURE_FEATURE = "subscription_tenure_log1p"

FORBIDDEN_FEATURE_COLUMNS: frozenset[str] = frozenset(
    {
        "account_id",
        "subscription_id",
        "target_churn_90d",
        "target_churn_180d",
        "target_churn_365d",
        "ended_at",
        "status",
        "tenure_days",
        "mrr",
        "seats",
        "additional_seats",
        "monthly_price",
        "included_seats",
        "total_invoices",
        "paid_invoices",
        "open_invoices",
        "overdue_invoices",
        "total_payments",
        "succeeded_payments",
        "failed_payments",
    }
)


@dataclass(frozen=True)
class ExperimentalFeatureConfig:
    """Resolved feature schema for one experimental (candidate, scenario)."""

    candidate_name: str
    scenario: str
    categorical_features: tuple[str, ...]
    numeric_features: tuple[str, ...]
    all_features: tuple[str, ...]

    def to_dict(self) -> dict[str, Any]:
        return {
            "candidate_name": self.candidate_name,
            "scenario": self.scenario,
            "categorical_features": list(self.categorical_features),
            "numeric_features": list(self.numeric_features),
            "all_features": list(self.all_features),
        }


def _validate_unique_key(df: pd.DataFrame, key_col: str, table_name: str) -> None:
    if key_col not in df.columns:
        raise ValueError(f"{table_name} is missing required key column '{key_col}'.")
    if df[key_col].isna().any():
        raise ValueError(f"{table_name}.{key_col} contains missing values.")
    if df[key_col].duplicated().any():
        raise ValueError(f"{table_name}.{key_col} contains duplicate keys.")


def _parse_strict_dates(series: pd.Series, col_name: str) -> pd.Series:
    if series.isna().any():
        raise ValueError(f"Date column '{col_name}' contains missing values.")
    parsed = pd.to_datetime(series, errors="coerce")
    if parsed.isna().any():
        raise ValueError(f"Date column '{col_name}' contains unparseable date values.")
    return parsed


def compute_activation_lag(
    cohort_df: pd.DataFrame,
    accounts_df: pd.DataFrame,
    subscriptions_df: pd.DataFrame,
    observation_date: str,
) -> pd.Series:
    """
    Compute `account_subscription_activation_lag_days = (started_at - created_at).days`
    with strict key-uniqueness, 1:1 cardinality, observation-date, and non-negativity checks.
    """
    _validate_unique_key(cohort_df, "subscription_id", "cohort_df")
    _validate_unique_key(cohort_df, "account_id", "cohort_df")
    _validate_unique_key(accounts_df, "account_id", "accounts_df")
    _validate_unique_key(subscriptions_df, "subscription_id", "subscriptions_df")

    if "created_at" not in accounts_df.columns:
        raise ValueError("accounts_df is missing required column 'created_at'.")
    if "started_at" not in subscriptions_df.columns or "account_id" not in subscriptions_df.columns:
        raise ValueError("subscriptions_df is missing required columns 'started_at' or 'account_id'.")

    obs_dt = pd.to_datetime(observation_date, errors="raise")

    sub_lookup = subscriptions_df[["subscription_id", "account_id", "started_at"]].rename(
        columns={"account_id": "_sub_account_id"}
    )
    acc_lookup = accounts_df[["account_id", "created_at"]]

    joined = cohort_df[["subscription_id", "account_id"]].merge(
        sub_lookup,
        on="subscription_id",
        how="left",
        validate="one_to_one",
    )
    if len(joined) != len(cohort_df):
        raise ValueError("Subscription join altered row count (unexpected fanout).")
    if joined["started_at"].isna().any():
        raise ValueError("Cohort contains subscriptions missing from subscriptions_df or missing started_at.")
    if (joined["_sub_account_id"] != joined["account_id"]).any():
        raise ValueError("Cohort account_id does not match subscriptions_df.account_id.")

    joined = joined.merge(
        acc_lookup,
        on="account_id",
        how="left",
        validate="many_to_one",
    )
    if len(joined) != len(cohort_df):
        raise ValueError("Account join altered row count (unexpected fanout).")
    if joined["created_at"].isna().any():
        raise ValueError("Cohort contains accounts missing from accounts_df or missing created_at.")

    started_dt = _parse_strict_dates(joined["started_at"], "started_at")
    created_dt = _parse_strict_dates(joined["created_at"], "created_at")

    if (started_dt > obs_dt).any():
        raise ValueError(
            f"Point-in-time violation: started_at exceeds observation_date ({observation_date})."
        )
    if (created_dt > obs_dt).any():
        raise ValueError(
            f"Point-in-time violation: created_at exceeds observation_date ({observation_date})."
        )

    lag_days = (started_dt - created_dt).dt.days
    if (lag_days < 0).any():
        raise ValueError("Negative activation lag detected (started_at precedes created_at).")

    return pd.Series(lag_days.to_numpy(dtype="int64"), index=cohort_df.index, name=ACTIVATION_LAG_FEATURE)


def compute_cyclical_month(month_series: pd.Series) -> tuple[pd.Series, pd.Series]:
    """
    Encode integer months in [1, 12] cyclically using:
      angle = 2 * pi * (month - 1) / 12
      sin(angle), cos(angle)
    """
    if month_series.isna().any():
        raise ValueError("subscription_start_month contains missing values.")

    numeric_months = pd.to_numeric(month_series, errors="coerce")
    if numeric_months.isna().any():
        raise ValueError("subscription_start_month contains non-numeric values.")

    if not np.all(np.equal(np.mod(numeric_months.to_numpy(dtype=float), 1.0), 0.0)):
        raise ValueError("subscription_start_month must contain integer values.")

    months_int = numeric_months.astype("int64")
    if ((months_int < 1) | (months_int > 12)).any():
        raise ValueError("subscription_start_month values must be in [1, 12].")

    angles = 2.0 * np.pi * (months_int.to_numpy(dtype="float64") - 1.0) / 12.0
    sin_series = pd.Series(np.sin(angles), index=month_series.index, name=CYCLICAL_MONTH_SIN_FEATURE)
    cos_series = pd.Series(np.cos(angles), index=month_series.index, name=CYCLICAL_MONTH_COS_FEATURE)
    return sin_series, cos_series


def compute_log1p_tenure(tenure_series: pd.Series) -> pd.Series:
    """Compute log1p(subscription_tenure_days_at_t0), rejecting negative or invalid values."""
    if tenure_series.isna().any():
        raise ValueError("subscription_tenure_days_at_t0 contains missing values.")

    numeric_tenure = pd.to_numeric(tenure_series, errors="coerce")
    if numeric_tenure.isna().any():
        raise ValueError("subscription_tenure_days_at_t0 contains non-numeric values.")

    arr = numeric_tenure.to_numpy(dtype="float64")
    if not np.all(np.isfinite(arr)):
        raise ValueError("subscription_tenure_days_at_t0 contains non-finite values.")
    if (arr < 0).any():
        raise ValueError("subscription_tenure_days_at_t0 must be non-negative.")

    return pd.Series(np.log1p(arr), index=tenure_series.index, name=LOG1P_TENURE_FEATURE)


def resolve_candidate_feature_config(
    candidate_name: str,
    scenario: str,
) -> ExperimentalFeatureConfig:
    """Resolve exact categorical and numeric feature lists for a (candidate, scenario)."""
    if candidate_name not in CANDIDATE_VARIANTS:
        raise ValueError(
            f"Unknown candidate '{candidate_name}'. Valid candidates: {CANDIDATE_VARIANTS}"
        )
    if scenario not in VALID_SCENARIOS:
        raise ValueError(f"Unknown scenario '{scenario}'. Valid scenarios: {VALID_SCENARIOS}")

    dropped_for_scenario = set(SCENARIO_DROPPED_FEATURES[scenario])
    categorical = tuple(c for c in BASELINE_CATEGORICAL_FEATURES if c not in dropped_for_scenario)
    numeric = list(BASELINE_NUMERIC_FEATURES)

    use_lag = candidate_name in (CANDIDATE_ACTIVATION_LAG, CANDIDATE_COMBINED_ALL)
    use_cyclical = candidate_name in (CANDIDATE_CYCLICAL_MONTH, CANDIDATE_COMBINED_ALL)
    use_log1p = candidate_name in (CANDIDATE_LOG1P_TENURE, CANDIDATE_COMBINED_ALL)

    if use_lag:
        numeric.append(ACTIVATION_LAG_FEATURE)

    if use_cyclical:
        idx = numeric.index("subscription_start_month")
        numeric[idx : idx + 1] = [CYCLICAL_MONTH_SIN_FEATURE, CYCLICAL_MONTH_COS_FEATURE]

    if use_log1p:
        idx = numeric.index("subscription_tenure_days_at_t0")
        numeric[idx : idx + 1] = [LOG1P_TENURE_FEATURE]

    all_features = tuple(categorical) + tuple(numeric)
    leaked = sorted(set(all_features) & FORBIDDEN_FEATURE_COLUMNS)
    if leaked:
        raise ValueError(f"Forbidden columns entered experimental feature schema: {leaked}")

    if scenario == SCENARIO_REGION_INCLUDED and "region_missing_flag" in all_features:
        raise ValueError("region_missing_flag must remain excluded in region_included.")
    if scenario == SCENARIO_REGION_EXCLUDED and (
        "region" in all_features or "region_missing_flag" in all_features
    ):
        raise ValueError("region and region_missing_flag must be excluded in region_excluded.")

    return ExperimentalFeatureConfig(
        candidate_name=candidate_name,
        scenario=scenario,
        categorical_features=categorical,
        numeric_features=tuple(numeric),
        all_features=all_features,
    )


def build_experimental_candidate_dataset(
    base_df: pd.DataFrame,
    accounts_df: pd.DataFrame,
    subscriptions_df: pd.DataFrame,
    observation_date: str,
    candidate_name: str,
    scenario: str,
) -> tuple[pd.DataFrame, ExperimentalFeatureConfig]:
    """
    Build a non-mutating, point-in-time-safe DataFrame and feature schema for one
    (candidate_name, scenario) pair.
    """
    config = resolve_candidate_feature_config(candidate_name, scenario)
    df = base_df.copy(deep=True)

    if candidate_name in (CANDIDATE_ACTIVATION_LAG, CANDIDATE_COMBINED_ALL):
        df[ACTIVATION_LAG_FEATURE] = compute_activation_lag(
            cohort_df=df,
            accounts_df=accounts_df,
            subscriptions_df=subscriptions_df,
            observation_date=observation_date,
        )

    if candidate_name in (CANDIDATE_CYCLICAL_MONTH, CANDIDATE_COMBINED_ALL):
        sin_s, cos_s = compute_cyclical_month(df["subscription_start_month"])
        df[CYCLICAL_MONTH_SIN_FEATURE] = sin_s
        df[CYCLICAL_MONTH_COS_FEATURE] = cos_s
        df = df.drop(columns=["subscription_start_month"])

    if candidate_name in (CANDIDATE_LOG1P_TENURE, CANDIDATE_COMBINED_ALL):
        df[LOG1P_TENURE_FEATURE] = compute_log1p_tenure(df["subscription_tenure_days_at_t0"])
        df = df.drop(columns=["subscription_tenure_days_at_t0"])

    if len(df) != len(base_df):
        raise ValueError("Candidate transformation altered row count.")
    if not (df["subscription_id"].to_numpy() == base_df["subscription_id"].to_numpy()).all():
        raise ValueError("Candidate transformation altered subscription_id ordering.")
    if not (df["account_id"].to_numpy() == base_df["account_id"].to_numpy()).all():
        raise ValueError("Candidate transformation altered account_id ordering.")

    missing_cols = sorted(set(config.all_features) - set(df.columns))
    if missing_cols:
        raise ValueError(f"Transformed DataFrame is missing expected features: {missing_cols}")

    return df, config
