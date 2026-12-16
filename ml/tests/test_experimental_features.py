from __future__ import annotations

import math

import numpy as np
import pandas as pd
import pytest

from ml.src.features.experimental_features import (
    ACTIVATION_LAG_FEATURE,
    CANDIDATE_ACTIVATION_LAG,
    CANDIDATE_BASELINE,
    CANDIDATE_COMBINED_ALL,
    CANDIDATE_CYCLICAL_MONTH,
    CANDIDATE_LOG1P_TENURE,
    CANDIDATE_VARIANTS,
    CYCLICAL_MONTH_COS_FEATURE,
    CYCLICAL_MONTH_SIN_FEATURE,
    LOG1P_TENURE_FEATURE,
    build_experimental_candidate_dataset,
    compute_activation_lag,
    compute_cyclical_month,
    compute_log1p_tenure,
    resolve_candidate_feature_config,
)
from ml.src.models.experiment_config import SCENARIO_REGION_EXCLUDED, SCENARIO_REGION_INCLUDED


def _make_synthetic_frames() -> tuple[pd.DataFrame, pd.DataFrame, pd.DataFrame]:
    accounts = pd.DataFrame(
        {
            "account_id": ["A1", "A2", "A3", "A4"],
            "created_at": ["2023-01-01", "2023-03-10", "2023-06-01", "2023-12-31"],
            "region": ["EMEA", None, "APAC", "LATAM"],
            "segment": ["SMB", "Enterprise", "Mid-Market", "SMB"],
            "acquisition_channel": ["organic", "paid", "partner", "referral"],
        }
    )
    subscriptions = pd.DataFrame(
        {
            "subscription_id": ["S1", "S2", "S3", "S4"],
            "account_id": ["A1", "A2", "A3", "A4"],
            "plan_id": ["P1", "P2", "P1", "P3"],
            "started_at": ["2023-01-11", "2023-03-10", "2023-06-21", "2023-12-31"],
            "ended_at": [None, "2024-05-01", None, None],
            "status": ["active", "cancelled", "active", "active"],
            "seats": [5, 10, 5, 2],
            "mrr": [100.0, 200.0, 100.0, 50.0],
        }
    )
    base_df = pd.DataFrame(
        {
            "subscription_id": ["S1", "S2", "S3", "S4"],
            "account_id": ["A1", "A2", "A3", "A4"],
            "region": ["EMEA", None, "APAC", "LATAM"],
            "region_missing_flag": [0, 1, 0, 0],
            "segment": ["SMB", "Enterprise", "Mid-Market", "SMB"],
            "acquisition_channel": ["organic", "paid", "partner", "referral"],
            "account_age_days_at_t0": [364, 296, 213, 0],
            "subscription_tenure_days_at_t0": [354, 296, 193, 0],
            "subscription_start_month": [1, 3, 6, 12],
            "plan_name": ["Starter", "Growth", "Starter", "Scale"],
            "target_churn_365d": [0, 1, 0, 0],
        }
    )
    return base_df, accounts, subscriptions


def test_activation_lag_calculation_and_non_mutation() -> None:
    base_df, accounts, subs = _make_synthetic_frames()
    base_copy = base_df.copy(deep=True)
    acc_copy = accounts.copy(deep=True)
    sub_copy = subs.copy(deep=True)

    lag = compute_activation_lag(base_df, accounts, subs, "2023-12-31")
    assert lag.tolist() == [10, 0, 20, 0]
    pd.testing.assert_frame_equal(base_df, base_copy)
    pd.testing.assert_frame_equal(accounts, acc_copy)
    pd.testing.assert_frame_equal(subs, sub_copy)


def test_activation_lag_rejects_missing_negative_duplicate_mismatch_and_future_dates() -> None:
    base_df, accounts, subs = _make_synthetic_frames()

    # Missing created_at
    acc_missing = accounts.copy()
    acc_missing.loc[0, "created_at"] = None
    with pytest.raises(ValueError, match="missing"):
        compute_activation_lag(base_df, acc_missing, subs, "2023-12-31")

    # Negative lag (started_at < created_at)
    sub_neg = subs.copy()
    sub_neg.loc[0, "started_at"] = "2022-12-31"
    with pytest.raises(ValueError, match="Negative activation lag"):
        compute_activation_lag(base_df, accounts, sub_neg, "2023-12-31")

    # Duplicate account_id
    acc_dup = pd.concat([accounts, accounts.iloc[[0]]], ignore_index=True)
    with pytest.raises(ValueError, match="duplicate"):
        compute_activation_lag(base_df, acc_dup, subs, "2023-12-31")

    # Duplicate subscription_id
    sub_dup = pd.concat([subs, subs.iloc[[0]]], ignore_index=True)
    with pytest.raises(ValueError, match="duplicate"):
        compute_activation_lag(base_df, accounts, sub_dup, "2023-12-31")

    # Account mismatch between base_df and subscriptions_df
    sub_mismatch = subs.copy()
    sub_mismatch.loc[0, "account_id"] = "A2"
    with pytest.raises(ValueError, match="does not match"):
        compute_activation_lag(base_df, accounts, sub_mismatch, "2023-12-31")

    # Observation-date violation (started_at > T0)
    sub_future = subs.copy()
    sub_future.loc[0, "started_at"] = "2024-01-01"
    with pytest.raises(ValueError, match="Point-in-time violation"):
        compute_activation_lag(base_df, accounts, sub_future, "2023-12-31")


def test_cyclical_month_boundaries_and_validation() -> None:
    sin_s, cos_s = compute_cyclical_month(pd.Series([1, 4, 7, 10, 12]))
    assert math.isclose(sin_s.iloc[0], 0.0, abs_tol=1e-12)
    assert math.isclose(cos_s.iloc[0], 1.0, abs_tol=1e-12)
    assert math.isclose(sin_s.iloc[1], 1.0, abs_tol=1e-12)
    assert math.isclose(cos_s.iloc[1], 0.0, abs_tol=1e-12)
    assert math.isclose(sin_s.iloc[2], 0.0, abs_tol=1e-12)
    assert math.isclose(cos_s.iloc[2], -1.0, abs_tol=1e-12)
    assert math.isclose(sin_s.iloc[3], -1.0, abs_tol=1e-12)
    assert math.isclose(cos_s.iloc[3], 0.0, abs_tol=1e-12)

    for bad in ([0, 1], [1, 13], [1, None], [1.5, 2]):
        with pytest.raises(ValueError):
            compute_cyclical_month(pd.Series(bad))


def test_log1p_tenure_zero_positive_and_negative_rejection() -> None:
    res = compute_log1p_tenure(pd.Series([0, 9, 364]))
    assert math.isclose(res.iloc[0], 0.0, abs_tol=1e-12)
    assert math.isclose(res.iloc[1], math.log1p(9), abs_tol=1e-12)

    with pytest.raises(ValueError, match="non-negative"):
        compute_log1p_tenure(pd.Series([10, -1]))


def test_candidate_column_replacement_isolation_and_row_alignment() -> None:
    base_df, accounts, subs = _make_synthetic_frames()

    for scenario in (SCENARIO_REGION_INCLUDED, SCENARIO_REGION_EXCLUDED):
        for candidate in CANDIDATE_VARIANTS:
            df, cfg = build_experimental_candidate_dataset(
                base_df=base_df,
                accounts_df=accounts,
                subscriptions_df=subs,
                observation_date="2023-12-31",
                candidate_name=candidate,
                scenario=scenario,
            )
            assert len(df) == len(base_df)
            assert df["subscription_id"].tolist() == base_df["subscription_id"].tolist()
            assert df["target_churn_365d"].tolist() == base_df["target_churn_365d"].tolist()
            assert "account_id" not in cfg.all_features
            assert "subscription_id" not in cfg.all_features
            assert "target_churn_365d" not in cfg.all_features
            assert "region_missing_flag" not in cfg.all_features

            if scenario == SCENARIO_REGION_INCLUDED:
                assert "region" in cfg.categorical_features
            else:
                assert "region" not in cfg.categorical_features

            if candidate == CANDIDATE_BASELINE:
                assert "subscription_start_month" in cfg.numeric_features
                assert "subscription_tenure_days_at_t0" in cfg.numeric_features
                assert ACTIVATION_LAG_FEATURE not in cfg.numeric_features
            elif candidate == CANDIDATE_ACTIVATION_LAG:
                assert ACTIVATION_LAG_FEATURE in cfg.numeric_features
            elif candidate == CANDIDATE_CYCLICAL_MONTH:
                assert "subscription_start_month" not in df.columns
                assert "subscription_start_month" not in cfg.numeric_features
                assert CYCLICAL_MONTH_SIN_FEATURE in cfg.numeric_features
                assert CYCLICAL_MONTH_COS_FEATURE in cfg.numeric_features
            elif candidate == CANDIDATE_LOG1P_TENURE:
                assert "subscription_tenure_days_at_t0" not in df.columns
                assert "subscription_tenure_days_at_t0" not in cfg.numeric_features
                assert LOG1P_TENURE_FEATURE in cfg.numeric_features
                assert "account_age_days_at_t0" in cfg.numeric_features
            elif candidate == CANDIDATE_COMBINED_ALL:
                assert ACTIVATION_LAG_FEATURE in cfg.numeric_features
                assert CYCLICAL_MONTH_SIN_FEATURE in cfg.numeric_features
                assert CYCLICAL_MONTH_COS_FEATURE in cfg.numeric_features
                assert LOG1P_TENURE_FEATURE in cfg.numeric_features
                assert "subscription_start_month" not in cfg.numeric_features
                assert "subscription_tenure_days_at_t0" not in cfg.numeric_features
                assert "account_age_days_at_t0" in cfg.numeric_features

    with pytest.raises(ValueError, match="Unknown candidate"):
        resolve_candidate_feature_config("unknown_variant", SCENARIO_REGION_INCLUDED)
