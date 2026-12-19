"""
Unit Tests for Exploratory Data Analysis (EDA) module and Chi-Square statistical validations.

Tests verify:
1. Chi-square independence tests return valid statistics, dof, and p-values in [0, 1].
2. Cochran's expected cell frequency assumptions (E_ij >= 5) are evaluated accurately.
3. Degenerate, zero-variance, or empty tables are handled gracefully without runtime exceptions.
4. Core EDA metrics and cohorts match verified dataset dimensions.
"""

from pathlib import Path
import pandas as pd
import pytest

from ml.src.eda.eda import SaasChurnEDA


@pytest.fixture(scope="module")
def eda_analyzer() -> SaasChurnEDA:
    return SaasChurnEDA()


@pytest.fixture(scope="module")
def eda_data(eda_analyzer: SaasChurnEDA) -> tuple[pd.DataFrame, dict[str, pd.DataFrame]]:
    return eda_analyzer.load_data()


@pytest.fixture(scope="module")
def eda_dataset(eda_data: tuple[pd.DataFrame, dict[str, pd.DataFrame]]) -> pd.DataFrame:
    return eda_data[0]


@pytest.fixture(scope="module")
def clean_tables(eda_data: tuple[pd.DataFrame, dict[str, pd.DataFrame]]) -> dict[str, pd.DataFrame]:
    return eda_data[1]


@pytest.fixture(scope="module")
def eda_metrics(
    eda_analyzer: SaasChurnEDA, eda_dataset: pd.DataFrame, clean_tables: dict[str, pd.DataFrame]
) -> dict:
    return eda_analyzer.compute_metrics(eda_dataset, clean_tables)


def test_chi2_statistics_and_pvalues_valid(eda_metrics: dict) -> None:
    """Verifies that chi2 statistics, degrees of freedom, and p-values are mathematically valid."""
    assert "region_independence_tests" in eda_metrics
    tests = eda_metrics["region_independence_tests"]

    tested_columns = ["churn", "segment", "acquisition_channel", "plan_name"]
    for col in tested_columns:
        assert col in tests, f"Missing chi-square test result for column: {col}"
        res = tests[col]
        assert res["status"] == "success", f"Chi-square test failed for {col}: {res.get('error')}"
        assert isinstance(res["chi2_statistic"], float)
        assert res["chi2_statistic"] >= 0.0, f"Chi2 statistic cannot be negative: {res['chi2_statistic']}"
        assert isinstance(res["degrees_of_freedom"], int)
        assert res["degrees_of_freedom"] >= 1
        assert isinstance(res["p_value"], float)
        assert 0.0 <= res["p_value"] <= 1.0, f"P-value must be bounded in [0, 1]: {res['p_value']}"


def test_cochran_expected_frequency_assumptions(eda_metrics: dict) -> None:
    """Verifies Cochran's rule that expected cell frequencies are >= 5."""
    tests = eda_metrics["region_independence_tests"]

    for col, res in tests.items():
        assert "min_expected_frequency" in res
        assert "cells_expected_lt_5" in res
        assert "assumptions_met" in res

        # On the 2,000-row B2B dataset, min expected cell frequency is well above 5 (min is ~24.9 for Enterprise plan)
        assert res["min_expected_frequency"] >= 5.0, f"Expected cell frequency < 5 for {col}: {res['min_expected_frequency']}"
        assert res["cells_expected_lt_5"] == 0, f"Found cells with expected count < 5 in {col}"
        assert res["assumptions_met"] is True, f"Assumptions should be satisfied for {col}"


def test_chi2_error_handling_degenerate_table(eda_analyzer: SaasChurnEDA) -> None:
    """Verifies that degenerate contingency tables (e.g. constant value, empty) handle gracefully without crash."""
    # Create degenerate dataset where a feature has only 1 unique constant value
    degenerate_df = pd.DataFrame({
        "account_id": ["A1", "A2", "A3"],
        "region": [None, None, None],
        "churn": [False, False, False],
        "segment": ["Mid-Market", "Mid-Market", "Mid-Market"],
        "acquisition_channel": ["Outbound", "Outbound", "Outbound"],
        "plan_name": ["Growth", "Growth", "Growth"],
        "status": ["active", "active", "active"],
        "mrr": [100.0, 100.0, 100.0],
        "tenure_days": [30, 30, 30],
        "has_billing_data": [False, False, False],
        "total_payment_failures": [0, 0, 0],
    })

    metrics = eda_analyzer.compute_metrics(degenerate_df, tables={})
    assert "region_independence_tests" in metrics
    tests = metrics["region_independence_tests"]

    for col in ["churn", "segment", "acquisition_channel", "plan_name"]:
        assert col in tests
        res = tests[col]
        # Should not raise exception, status must be cannot_compute or error
        assert res["status"] in ("cannot_compute", "error")
        assert res["assumptions_met"] is False
        assert res["p_value"] is None


def test_eda_metrics_consistency(eda_metrics: dict, eda_dataset: pd.DataFrame) -> None:
    """Verifies mathematical consistency of summary metrics."""
    assert eda_metrics["total_accounts"] == 2000
    assert eda_metrics["active_subscriptions"] == 1590
    assert eda_metrics["churned_subscriptions"] == 410
    assert eda_metrics["active_subscriptions"] + eda_metrics["churned_subscriptions"] == 2000
    assert eda_metrics["overall_churn_rate_pct"] == 20.5


def test_chi2_cochran_assumption_violation_scenario(eda_analyzer: SaasChurnEDA) -> None:
    """
    Verifies that when expected cell frequencies fall below 5 (E_ij < 5),
    the Chi-Square test computes successfully (status == 'success')
    but accurately reports assumptions_met == False, min_expected_frequency < 5,
    and cells_expected_lt_5 > 0 with valid SciPy p-value.
    """
    n_rows = 100
    regions = [None] * 50 + ["APAC"] * 50
    # Segment marginal for 'Micro' is 4. Expected count = (50 * 4) / 100 = 2.0 < 5.0
    segments = ["Enterprise"] * 48 + ["SMB"] * 48 + ["Micro"] * 4
    channels = ["Organic"] * 50 + ["Paid"] * 50
    plans = ["Starter"] * 50 + ["Scale"] * 50
    churn_flags = [False] * 80 + [True] * 20

    synthetic_df = pd.DataFrame({
        "account_id": [f"ACC_{i}" for i in range(n_rows)],
        "region": regions,
        "churn": churn_flags,
        "segment": segments,
        "acquisition_channel": channels,
        "plan_name": plans,
        "status": ["active"] * 80 + ["cancelled"] * 20,
        "mrr": [100.0] * n_rows,
        "tenure_days": [30] * n_rows,
        "has_billing_data": [False] * n_rows,
        "total_payment_failures": [0] * n_rows,
    })

    metrics = eda_analyzer.compute_metrics(synthetic_df, tables={})
    tests = metrics["region_independence_tests"]

    assert "segment" in tests
    seg_res = tests["segment"]

    assert seg_res["status"] == "success", f"Calculation should succeed: {seg_res.get('error')}"
    assert seg_res["assumptions_met"] is False, "Cochran assumption must be flagged as violated (False)"
    assert seg_res["min_expected_frequency"] < 5.0, f"Min expected frequency should be < 5: {seg_res['min_expected_frequency']}"
    assert seg_res["min_expected_frequency"] == 2.0
    assert seg_res["cells_expected_lt_5"] > 0, f"Expected cells < 5 count should be > 0: {seg_res['cells_expected_lt_5']}"
    assert isinstance(seg_res["p_value"], float)
    assert 0.0 <= seg_res["p_value"] <= 1.0
    assert seg_res["degrees_of_freedom"] >= 1


def test_cochran_violation_reporting_excludes_uncomputed_tests(tmp_path: Path) -> None:
    """
    Verifies that write_reports only lists variables with status == 'success' and
    assumptions_met == False under Cochran assumption violation,
    excluding uncomputed or errored tests.
    """
    analyzer = SaasChurnEDA(reports_dir=tmp_path)
    sample_metrics = {
        "total_accounts": 100,
        "active_subscriptions": 80,
        "churned_subscriptions": 20,
        "overall_churn_rate_pct": 20.0,
        "plan_metrics": {},
        "segment_metrics": {},
        "region_metrics": {},
        "channel_metrics": {},
        "billing_cohort_metrics": {
            "total_invoiced_subs": 120,
            "subs_with_payment_failures": 30,
            "churn_rate_with_failure": 33.3,
            "churn_rate_without_failure": 10.0,
        },
        "region_independence_tests": {
            "valid_met": {
                "status": "success",
                "chi2_statistic": 1.5,
                "degrees_of_freedom": 1,
                "p_value": 0.22,
                "min_expected_frequency": 10.0,
                "cells_expected_lt_5": 0,
                "total_cells": 4,
                "assumptions_met": True,
            },
            "valid_violated": {
                "status": "success",
                "chi2_statistic": 4.2,
                "degrees_of_freedom": 2,
                "p_value": 0.12,
                "min_expected_frequency": 2.5,
                "cells_expected_lt_5": 1,
                "total_cells": 6,
                "assumptions_met": False,
            },
            "uncomputed_col": {
                "status": "cannot_compute",
                "error": "Degenerate table",
                "chi2_statistic": None,
                "degrees_of_freedom": None,
                "p_value": None,
                "min_expected_frequency": None,
                "cells_expected_lt_5": None,
                "total_cells": None,
                "assumptions_met": False,
            },
            "errored_col": {
                "status": "error",
                "error": "Division by zero",
                "chi2_statistic": None,
                "degrees_of_freedom": None,
                "p_value": None,
                "min_expected_frequency": None,
                "cells_expected_lt_5": None,
                "total_cells": None,
                "assumptions_met": False,
            },
        },
    }
    analyzer.write_reports(sample_metrics)
    report_text = (tmp_path / "eda_summary_report.md").read_text(encoding="utf-8")
    assert "Cochran Varsayım İhlali" in report_text
    assert "`valid_violated`" in report_text
    violation_section = report_text.split("Cochran Varsayım İhlali")[1].split("\n\n")[0]
    assert "`uncomputed_col`" not in violation_section
    assert "`errored_col`" not in violation_section
    assert "`valid_met`" not in violation_section


def test_descriptive_statistics_normal_missing_empty_and_constant() -> None:
    """Verifies descriptive statistics across normal, missing, empty, and constant columns."""
    from ml.src.eda.statistics import compute_descriptive_statistics

    df = pd.DataFrame({
        "account_id": [1, 2, 3, 4, 5],
        "mrr": [100.0, 200.0, 300.0, 400.0, 500.0],
        "seats": [5.0, None, 15.0, 20.0, None],
        "constant_col": [42.0, 42.0, 42.0, 42.0, 42.0],
    })

    stats = compute_descriptive_statistics(df, columns=["account_id", "mrr", "seats", "constant_col"])
    assert "account_id" not in stats  # ID column must be excluded
    assert stats["mrr"]["count"] == 5
    assert stats["mrr"]["missing_count"] == 0
    assert stats["mrr"]["mean"] == 300.0
    assert stats["mrr"]["median"] == 300.0
    assert stats["mrr"]["min"] == 100.0
    assert stats["mrr"]["max"] == 500.0
    assert stats["mrr"]["q1"] == 200.0
    assert stats["mrr"]["q3"] == 400.0

    assert stats["seats"]["count"] == 3
    assert stats["seats"]["missing_count"] == 2
    assert stats["seats"]["missing_pct"] == 40.0
    assert stats["seats"]["median"] == 15.0

    assert stats["constant_col"]["std"] == 0.0
    assert stats["constant_col"]["min"] == 42.0
    assert stats["constant_col"]["max"] == 42.0

    empty_df = pd.DataFrame({"mrr": pd.Series(dtype="float64")})
    empty_stats = compute_descriptive_statistics(empty_df, columns=["mrr"])
    assert empty_stats["mrr"]["count"] == 0
    assert empty_stats["mrr"]["mean"] is None
    assert empty_stats["mrr"]["std"] is None


def test_iqr_outlier_analysis_detects_outliers_without_mutating_data() -> None:
    """Verifies IQR bounds, outlier counts, and that source DataFrame is never mutated."""
    from ml.src.eda.statistics import compute_iqr_outlier_analysis

    df = pd.DataFrame({
        "mrr": [10.0, 12.0, 14.0, 15.0, 16.0, 18.0, 20.0, 200.0],
        "constant_col": [5.0] * 8,
        "missing_col": [None] * 8,
    })
    original_copy = df.copy()

    result = compute_iqr_outlier_analysis(df, columns=["mrr", "constant_col", "missing_col"])
    pd.testing.assert_frame_equal(df, original_copy)
    assert result["action_taken"] == "diagnostic_only_no_removal_or_clipping"

    mrr_out = result["variables"]["mrr"]
    assert mrr_out["outlier_count"] == 1
    assert mrr_out["upper_outlier_count"] == 1
    assert mrr_out["lower_outlier_count"] == 0
    assert mrr_out["outlier_pct"] == 12.5
    assert mrr_out["iqr"] == pytest.approx(mrr_out["q3"] - mrr_out["q1"], abs=1e-2)

    const_out = result["variables"]["constant_col"]
    assert const_out["iqr"] == 0.0
    assert const_out["outlier_count"] == 0
    assert const_out["is_zero_iqr"] is True

    miss_out = result["variables"]["missing_col"]
    assert miss_out["count"] == 0
    assert miss_out["q1"] is None
    assert miss_out["outlier_count"] == 0


def test_correlation_analysis_excludes_ids_target_leakage_and_constants() -> None:
    """Verifies Pearson/Spearman calculations and strict exclusion of ID, target, leakage, and constant columns."""
    from ml.src.eda.statistics import compute_correlation_analysis

    df = pd.DataFrame({
        "account_id": [1, 2, 3, 4, 5, 6],
        "subscription_id": [10, 20, 30, 40, 50, 60],
        "mrr": [10.0, 20.0, 30.0, 40.0, 50.0, 100.0],
        "seats": [1.0, 2.0, 3.0, 4.0, 5.0, 6.0],
        "additional_seats": [0.0, 0.0, 0.0, 0.0, 0.0, 0.0],  # constant
        "tenure_days": [300.0, 250.0, 200.0, 150.0, 100.0, 50.0],  # leakage
        "churn": [0, 0, 0, 1, 1, 1],  # target
    })

    corr = compute_correlation_analysis(
        df,
        feature_columns=["account_id", "subscription_id", "mrr", "seats", "additional_seats", "tenure_days", "churn"],
    )

    assert corr["analyzed_features"] == ["mrr", "seats"]
    assert set(corr["excluded_columns"]["id_columns"]) == {"account_id", "subscription_id"}
    assert corr["excluded_columns"]["target_columns"] == ["churn"]
    assert corr["excluded_columns"]["leakage_columns"] == ["tenure_days"]
    assert corr["excluded_columns"]["constant_columns"] == ["additional_seats"]

    # Spearman rank correlation between strictly increasing mrr and seats is 1.0; Pearson is < 1.0 due to jump to 100
    assert corr["spearman_matrix"]["mrr"]["seats"] == 1.0
    assert 0.85 < corr["pearson_matrix"]["mrr"]["seats"] < 1.0
    assert "leakage_variable_tenure_days_vs_churn" in corr["target_and_leakage_assessment"]
    assert "features_vs_target_churn" in corr["target_and_leakage_assessment"]


def test_eda_report_generation_is_deterministic(tmp_path: Path, eda_dataset: pd.DataFrame, clean_tables: dict[str, pd.DataFrame]) -> None:
    """Verifies that running compute_metrics and write_reports twice produces byte-identical JSON and Markdown files."""
    dir_a = tmp_path / "run_a"
    dir_b = tmp_path / "run_b"
    dir_a.mkdir()
    dir_b.mkdir()

    eda_a = SaasChurnEDA(reports_dir=dir_a)
    eda_b = SaasChurnEDA(reports_dir=dir_b)

    metrics_a = eda_a.compute_metrics(eda_dataset, clean_tables)
    metrics_b = eda_b.compute_metrics(eda_dataset, clean_tables)

    eda_a.write_reports(metrics_a)
    eda_b.write_reports(metrics_b)

    assert (dir_a / "eda_metrics.json").read_text(encoding="utf-8") == (dir_b / "eda_metrics.json").read_text(encoding="utf-8")
    assert (dir_a / "eda_summary_report.md").read_text(encoding="utf-8") == (dir_b / "eda_summary_report.md").read_text(encoding="utf-8")


def test_statistics_handle_infinite_values_non_numeric_and_exact_iqr_boundaries() -> None:
    """Verifies +/-inf coercion, non-numeric string handling, and that exact IQR bounds are NOT flagged as outliers."""
    import json
    import numpy as np
    from ml.src.eda.statistics import (
        compute_correlation_analysis,
        compute_descriptive_statistics,
        compute_iqr_outlier_analysis,
    )

    # Exact IQR boundary test: Q1=10, Q3=20, IQR=10 -> lower=-5, upper=35.
    # Values -5.0 and 35.0 sit exactly on the bounds and MUST NOT be counted as outliers.
    df = pd.DataFrame({
        "mrr": [-5.0, 10.0, 10.0, 15.0, 20.0, 20.0, 35.0, np.inf, -np.inf],
        "seats": [1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, np.inf, 8.0],
        "non_numeric": ["a", "b", "c", "d", "e", "f", "g", "h", "i"],
    })

    desc = compute_descriptive_statistics(df, columns=["mrr", "non_numeric"])
    assert desc["mrr"]["count"] == 7  # inf and -inf excluded
    assert desc["mrr"]["missing_count"] == 2
    assert desc["mrr"]["min"] == -5.0
    assert desc["mrr"]["max"] == 35.0
    assert desc["non_numeric"]["count"] == 0
    assert desc["non_numeric"]["mean"] is None

    outliers = compute_iqr_outlier_analysis(df, columns=["mrr"])
    mrr_out = outliers["variables"]["mrr"]
    assert mrr_out["count"] == 7
    assert mrr_out["q1"] == 10.0
    assert mrr_out["q3"] == 20.0
    assert mrr_out["lower_bound"] == -5.0
    assert mrr_out["upper_bound"] == 35.0
    assert mrr_out["outlier_count"] == 0  # exact boundary values are not outliers

    corr = compute_correlation_analysis(df, feature_columns=["mrr", "seats", "non_numeric"])
    assert corr["analyzed_features"] == ["mrr", "seats"]
    assert "non_numeric" in corr["excluded_columns"]["empty_columns"]
    assert corr["pairwise_n"]["mrr"]["seats"] == 7
    assert corr["spearman_matrix"]["mrr"]["seats"] is not None

    # Strict RFC 8259 JSON serialization check (must never contain NaN/Infinity)
    json.dumps({"desc": desc, "outliers": outliers, "corr": corr}, allow_nan=False)
