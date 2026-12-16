from __future__ import annotations

import json
from pathlib import Path

import numpy as np
import pandas as pd

from ml.src.evaluation.run_feature_engineering_experiment import (
    FeatureEngineeringExperimentConfig,
    run_feature_engineering_experiment,
)


def _write_synthetic_tables(tables_dir: Path, n_rows: int = 80) -> None:
    tables_dir.mkdir(parents=True, exist_ok=True)
    rng = np.random.default_rng(42)

    plans = pd.DataFrame(
        {
            "plan_id": ["P1", "P2", "P3"],
            "plan_name": ["Starter", "Growth", "Scale"],
            "monthly_price": [49.0, 149.0, 499.0],
            "included_seats": [3, 10, 25],
        }
    )

    acc_ids = [f"ACC-{i:04d}" for i in range(1, n_rows + 1)]
    sub_ids = [f"SUB-{i:04d}" for i in range(1, n_rows + 1)]

    # First 70 rows active at T0=2023-12-31, last 10 start in 2024 (must be excluded from T0=2023-12-31)
    created_dates = []
    started_dates = []
    ended_dates = []
    statuses = []
    for i in range(n_rows):
        if i < 70:
            c_day = pd.Timestamp("2023-01-01") + pd.Timedelta(days=int(rng.integers(0, 300)))
            s_day = c_day + pd.Timedelta(days=int(rng.integers(0, 25)))
            created_dates.append(c_day.strftime("%Y-%m-%d"))
            started_dates.append(s_day.strftime("%Y-%m-%d"))
            if i < 18:
                # Churn within 2024-01-01..2024-12-30 window -> positive target_churn_365d
                e_day = pd.Timestamp("2024-02-01") + pd.Timedelta(days=int(i * 15))
                ended_dates.append(e_day.strftime("%Y-%m-%d"))
                statuses.append("cancelled")
            else:
                ended_dates.append("")
                statuses.append("active")
        else:
            # 2024 cohort rows: must NOT enter T0=2023-12-31 training cohort
            created_dates.append("2024-03-01")
            started_dates.append("2024-03-10")
            ended_dates.append("2025-05-01")
            statuses.append("cancelled")

    accounts = pd.DataFrame(
        {
            "account_id": acc_ids,
            "created_at": created_dates,
            "region": [rng.choice(["EMEA", "APAC", None]) for _ in range(n_rows)],
            "segment": [rng.choice(["SMB", "Mid-Market", "Enterprise"]) for _ in range(n_rows)],
            "acquisition_channel": [rng.choice(["organic", "paid", "partner"]) for _ in range(n_rows)],
        }
    )
    subscriptions = pd.DataFrame(
        {
            "subscription_id": sub_ids,
            "account_id": acc_ids,
            "plan_id": [rng.choice(["P1", "P2", "P3"]) for _ in range(n_rows)],
            "started_at": started_dates,
            "ended_at": ended_dates,
            "status": statuses,
            "seats": [5] * n_rows,
            "mrr": [100.0] * n_rows,
        }
    )
    invoices = pd.DataFrame(
        {
            "invoice_id": ["INV-0001"],
            "subscription_id": ["SUB-0001"],
            "invoice_date": ["2023-02-01"],
            "due_date": ["2023-02-15"],
            "amount_due": [49.0],
            "invoice_status": ["paid"],
        }
    )
    payments = pd.DataFrame(
        {
            "payment_id": ["PAY-0001"],
            "invoice_id": ["INV-0001"],
            "attempted_at": ["2023-02-02"],
            "payment_status": ["succeeded"],
            "amount": [49.0],
        }
    )

    plans.to_csv(tables_dir / "plans.csv", index=False)
    accounts.to_csv(tables_dir / "accounts.csv", index=False)
    subscriptions.to_csv(tables_dir / "subscriptions.csv", index=False)
    invoices.to_csv(tables_dir / "invoices.csv", index=False)
    payments.to_csv(tables_dir / "payments.csv", index=False)


def test_feature_engineering_experiment_outputs_paired_diffs_and_determinism(tmp_path: Path) -> None:
    tables_dir = tmp_path / "tables"
    _write_synthetic_tables(tables_dir)

    data_dir_1 = tmp_path / "data_1"
    reports_dir_1 = tmp_path / "reports_1"
    cfg1 = FeatureEngineeringExperimentConfig(
        tables_dir=tables_dir,
        data_output_dir=data_dir_1,
        reports_output_dir=reports_dir_1,
        enforce_expected_cohort=False,
    )
    summary1 = run_feature_engineering_experiment(cfg1)

    # Verify expected cohort excluded 2024 rows (only 70 T0=2023-12-31 rows, 18 positives)
    assert summary1["cohort_distribution"]["n_samples"] == 70
    assert summary1["cohort_distribution"]["n_positive"] == 18
    assert summary1["uses_2024_test_cohort"] is False
    assert summary1["establishes_production_readiness"] is False

    # Verify all required files exist in isolated tmp_path
    for csv_name in (
        "candidate_comparison.csv",
        "fold_metrics.csv",
        "paired_fold_comparisons.csv",
        "oof_predictions.csv",
    ):
        assert (data_dir_1 / csv_name).exists()

    assert (reports_dir_1 / "feature_engineering_summary.json").exists()
    report_md = (reports_dir_1 / "feature_engineering_report.md").read_text(encoding="utf-8")
    assert "2024 kohortu bu deneyde KESİNLİKLE kullanılmamıştır" in report_md
    assert "bağımsız dış doğrulama veya üretim hazırlığı kanıtı değildir" in report_md
    assert "güven aralığı" in report_md

    # Verify dummy prior reference and paired fold calculations
    assert len(summary1["dummy_prior_reference"]) == 2
    paired_df = pd.read_csv(data_dir_1 / "paired_fold_comparisons.csv")
    # 4 non-baseline candidates * 2 scenarios * 3 models * 5 folds = 120 paired rows
    assert len(paired_df) == 120
    assert np.allclose(paired_df["delta_ap"], paired_df["candidate_ap"] - paired_df["baseline_ap"])
    assert np.allclose(paired_df["delta_brier"], paired_df["candidate_brier"] - paired_df["baseline_brier"])

    # Verify determinism on second run
    data_dir_2 = tmp_path / "data_2"
    reports_dir_2 = tmp_path / "reports_2"
    cfg2 = FeatureEngineeringExperimentConfig(
        tables_dir=tables_dir,
        data_output_dir=data_dir_2,
        reports_output_dir=reports_dir_2,
        enforce_expected_cohort=False,
    )
    summary2 = run_feature_engineering_experiment(cfg2)
    assert summary1["cv_configuration"]["splits_fingerprint"] == summary2["cv_configuration"]["splits_fingerprint"]

    s1 = json.loads((reports_dir_1 / "feature_engineering_summary.json").read_text(encoding="utf-8"))
    s2 = json.loads((reports_dir_2 / "feature_engineering_summary.json").read_text(encoding="utf-8"))
    assert s1["candidate_comparison"] == s2["candidate_comparison"]
    assert s1["paired_summary"] == s2["paired_summary"]


def test_rejects_2024_observation_date_even_when_enforce_expected_cohort_false(tmp_path: Path) -> None:
    import pytest

    tables_dir = tmp_path / "tables"
    _write_synthetic_tables(tables_dir)

    with pytest.raises(ValueError, match="2023-12-31"):
        FeatureEngineeringExperimentConfig(
            tables_dir=tables_dir,
            data_output_dir=tmp_path / "data",
            reports_output_dir=tmp_path / "reports",
            observation_date="2024-12-31",
            enforce_expected_cohort=False,
        )
