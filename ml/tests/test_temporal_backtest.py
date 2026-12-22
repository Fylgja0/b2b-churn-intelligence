"""
Unit Tests for the Account-Disjoint Temporal Backtest Evaluation Pipeline.

Covers:
1. SHA-256 fingerprint validation against temporal_split_summary.json.
2. Schema and target column validation.
3. Binary target validation (non-binary values and single-class targets).
4. Account and subscription overlap rejection.
5. Deterministic model selection ordering and tie-breaking (AP -> ROC-AUC -> Brier -> ID).
6. Scenario feature selection (`region_included` vs `region_excluded`) and identifier isolation.
7. Final estimator construction for baseline/tuned and balanced/unbalanced GB, plus LR/RF/Dummy.
8. Final test metrics (uncalibrated Brier/Log Loss, fixed 0.5 metrics) and Top-K calculations.
9. Report wording, authoritative 2023-12-31 train date, and all methodological caveats.
10. Strict leakage guard verifying test data never enters training CV, selection, or refit.
"""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
import pytest

from ml.src.evaluation.build_temporal_validation import compute_file_sha256
from ml.src.evaluation.run_temporal_backtest import (
    _METHODOLOGICAL_LIMITATION_TR_MAP,
    CandidateSpec,
    EVALUATION_METHODOLOGY_CAVEATS,
    TemporalBacktestConfig,
    _prepare_scenario_X,
    build_and_fit_final_estimator,
    compute_dummy_prior_test_reference,
    compute_test_top_k_metrics,
    evaluate_on_test_dataset,
    evaluate_training_candidates,
    get_candidate_specs,
    load_and_validate_inputs,
    render_temporal_backtest_report,
    run_temporal_backtest,
    select_best_candidate,
)
from ml.src.models.balanced_sample_weight import BalancedSampleWeightClassifier
from ml.src.models.experiment_config import (
    DEFAULT_MANIFEST_PATH,
    SCENARIO_REGION_EXCLUDED,
    SCENARIO_REGION_INCLUDED,
    load_feature_schema,
)
from ml.src.models.hyperparameter_optimization_experiment import BASELINE_GB_PARAMS
from ml.src.models.probability_calibration_experiment import CalibrationModelConfig


def _make_synthetic_dataset(
    n_rows: int,
    id_prefix: str,
    seed: int = 42,
) -> pd.DataFrame:
    """Create a synthetic 13-column dataset matching feature_manifest.json schema."""
    rng = np.random.default_rng(seed)
    regions = np.where(rng.random(n_rows) < 0.25, None, rng.choice(["EMEA", "APAC", "LATAM"], size=n_rows))
    region_missing = [1 if r is None else 0 for r in regions]
    segments = rng.choice(["SMB", "Mid-Market", "Enterprise"], size=n_rows)
    channels = rng.choice(["organic", "paid", "partner", "referral", "outbound"], size=n_rows)
    plans = rng.choice(["Starter", "Growth", "Scale", "Enterprise"], size=n_rows)
    ages = rng.integers(30, 500, size=n_rows)
    tenures = rng.integers(10, 365, size=n_rows)
    months = rng.integers(1, 13, size=n_rows)

    # Ensure balanced-enough binary classes for 2-3 fold synthetic CV
    y365 = np.zeros(n_rows, dtype=int)
    y365[: max(6, n_rows // 3)] = 1
    rng.shuffle(y365)
    y180 = np.where(y365 == 1, rng.binomial(1, 0.6, size=n_rows), 0).astype(int)
    y90 = np.where(y180 == 1, rng.binomial(1, 0.5, size=n_rows), 0).astype(int)

    return pd.DataFrame(
        {
            "subscription_id": [f"{id_prefix}_SUB_{i:04d}" for i in range(n_rows)],
            "account_id": [f"{id_prefix}_ACC_{i:04d}" for i in range(n_rows)],
            "region": regions,
            "region_missing_flag": region_missing,
            "segment": segments,
            "acquisition_channel": channels,
            "account_age_days_at_t0": ages,
            "subscription_tenure_days_at_t0": tenures,
            "subscription_start_month": months,
            "plan_name": plans,
            "target_churn_90d": y90,
            "target_churn_180d": y180,
            "target_churn_365d": y365,
        }
    )


def _write_synthetic_split(
    tmp_path: Path,
    train_df: pd.DataFrame,
    test_df: pd.DataFrame,
    tamper_train_sha: bool = False,
    tamper_test_sha: bool = False,
) -> TemporalBacktestConfig:
    """Persist synthetic train/test CSVs and matching temporal_split_summary.json."""
    tmp_path.mkdir(parents=True, exist_ok=True)
    train_csv = tmp_path / "train_dataset.csv"
    test_csv = tmp_path / "test_dataset.csv"
    summary_json = tmp_path / "temporal_split_summary.json"

    train_df.to_csv(train_csv, index=False)
    test_df.to_csv(test_csv, index=False)

    train_sha = "0" * 64 if tamper_train_sha else compute_file_sha256(train_csv)
    test_sha = "f" * 64 if tamper_test_sha else compute_file_sha256(test_csv)

    def _dist(df: pd.DataFrame) -> dict[str, Any]:
        if "target_churn_365d" not in df.columns:
            return {"total": len(df), "positive_count": 0, "negative_count": len(df), "positive_rate_pct": 0.0}
        pos = int(pd.to_numeric(df["target_churn_365d"], errors="coerce").fillna(0).sum())
        neg = len(df) - pos
        return {
            "total": len(df),
            "positive_count": pos,
            "negative_count": neg,
            "positive_rate_pct": round(pos / len(df) * 100.0, 2) if len(df) else 0.0,
        }

    split_summary = {
        "evaluation_type": "account_disjoint_temporal_backtest",
        "is_independent_external_holdout": False,
        "train_observation_date": "2023-12-31",
        "test_observation_date": "2024-12-31",
        "prediction_horizon_days": 365,
        "selected_target": "target_churn_365d",
        "train_window_end_date": "2024-12-30",
        "test_window_end_date": "2025-12-31",
        "dataset_cutoff_date": "2025-12-31",
        "prediction_horizons": {
            "90d": {"train_window_end_date": "2024-03-30", "test_window_end_date": "2025-03-31"},
            "180d": {"train_window_end_date": "2024-06-28", "test_window_end_date": "2025-06-29"},
            "365d": {"train_window_end_date": "2024-12-30", "test_window_end_date": "2025-12-31"},
        },
        "final_train_rows": len(train_df),
        "final_test_rows": len(test_df),
        "train_target_distribution": _dist(train_df),
        "test_target_distribution": _dist(test_df),
        "schema": {
            "target_columns": ["target_churn_90d", "target_churn_180d", "target_churn_365d"],
        },
        "dataset_fingerprints": {
            "train_dataset_sha256": train_sha,
            "test_dataset_sha256": test_sha,
        },
    }
    summary_json.write_text(json.dumps(split_summary, indent=2), encoding="utf-8")

    return TemporalBacktestConfig(
        train_dataset_path=train_csv,
        test_dataset_path=test_csv,
        split_summary_path=summary_json,
        manifest_path=DEFAULT_MANIFEST_PATH,
        output_data_dir=tmp_path / "eval_data",
        output_reports_dir=tmp_path / "eval_reports",
        n_splits=3,
        random_state=42,
    )


def test_fingerprint_validation_rejects_mismatched_hashes(tmp_path: Path) -> None:
    """Verifies train and test SHA-256 mismatches are rejected before modeling."""
    train_df = _make_synthetic_dataset(30, "TR", seed=1)
    test_df = _make_synthetic_dataset(30, "TE", seed=2)

    cfg_bad_train = _write_synthetic_split(tmp_path / "bad_train", train_df, test_df, tamper_train_sha=True)
    with pytest.raises(ValueError, match="Train dataset SHA-256 mismatch"):
        load_and_validate_inputs(cfg_bad_train)

    cfg_bad_test = _write_synthetic_split(tmp_path / "bad_test", train_df, test_df, tamper_test_sha=True)
    with pytest.raises(ValueError, match="Test dataset SHA-256 mismatch"):
        load_and_validate_inputs(cfg_bad_test)


def test_schema_and_target_validation(tmp_path: Path) -> None:
    """Verifies missing columns, train/test schema mismatch, and invalid targets raise ValueError."""
    train_df = _make_synthetic_dataset(30, "TR", seed=1)
    test_df = _make_synthetic_dataset(30, "TE", seed=2)

    # Missing required feature column
    cfg_missing = _write_synthetic_split(
        tmp_path / "missing_col",
        train_df.drop(columns=["plan_name"]),
        test_df.drop(columns=["plan_name"]),
    )
    with pytest.raises(ValueError, match="missing required columns"):
        load_and_validate_inputs(cfg_missing)

    # Mismatched column order between train and test
    reordered_cols = list(test_df.columns)
    reordered_cols[2], reordered_cols[3] = reordered_cols[3], reordered_cols[2]
    cfg_mismatch = _write_synthetic_split(tmp_path / "mismatch", train_df, test_df[reordered_cols])
    with pytest.raises(ValueError, match="Train/test schema mismatch"):
        load_and_validate_inputs(cfg_mismatch)

    # Invalid target name
    cfg_valid = _write_synthetic_split(tmp_path / "bad_target", train_df, test_df)
    cfg_bad_target = TemporalBacktestConfig(
        train_dataset_path=cfg_valid.train_dataset_path,
        test_dataset_path=cfg_valid.test_dataset_path,
        split_summary_path=cfg_valid.split_summary_path,
        target="target_churn_999d",
    )
    with pytest.raises(ValueError, match="Invalid target"):
        load_and_validate_inputs(cfg_bad_target)


def test_binary_target_validation_rejects_single_class_and_non_binary(tmp_path: Path) -> None:
    """Verifies single-class or non-binary targets are rejected."""
    train_df = _make_synthetic_dataset(30, "TR", seed=1)
    test_df = _make_synthetic_dataset(30, "TE", seed=2)

    # Single-class test target
    test_single = test_df.copy()
    test_single["target_churn_365d"] = 0
    cfg_single = _write_synthetic_split(tmp_path / "single_class", train_df, test_single)
    with pytest.raises(ValueError, match="must contain both classes"):
        load_and_validate_inputs(cfg_single)

    # Non-binary target value
    train_non_bin = train_df.copy()
    train_non_bin.loc[0, "target_churn_365d"] = 2
    cfg_non_bin = _write_synthetic_split(tmp_path / "non_binary", train_non_bin, test_df)
    with pytest.raises(ValueError, match="binary values 0 or 1"):
        load_and_validate_inputs(cfg_non_bin)


def test_account_and_subscription_overlap_rejected(tmp_path: Path) -> None:
    """Verifies shared account_id or subscription_id between train and test raises ValueError."""
    train_df = _make_synthetic_dataset(30, "TR", seed=1)
    test_df = _make_synthetic_dataset(30, "TE", seed=2)

    # Shared account_id
    test_acc_overlap = test_df.copy()
    test_acc_overlap.loc[0, "account_id"] = train_df.loc[0, "account_id"]
    cfg_acc = _write_synthetic_split(tmp_path / "acc_overlap", train_df, test_acc_overlap)
    with pytest.raises(ValueError, match="Account overlap detected"):
        load_and_validate_inputs(cfg_acc)

    # Shared subscription_id
    test_sub_overlap = test_df.copy()
    test_sub_overlap.loc[0, "subscription_id"] = train_df.loc[0, "subscription_id"]
    cfg_sub = _write_synthetic_split(tmp_path / "sub_overlap", train_df, test_sub_overlap)
    with pytest.raises(ValueError, match="Subscription overlap detected"):
        load_and_validate_inputs(cfg_sub)


def test_model_selection_ordering_and_deterministic_tie_breaking() -> None:
    """Verifies AP desc -> ROC-AUC desc -> Brier asc -> candidate_id asc tie-breaking."""
    specs = [
        CandidateSpec("cand_b", "B", "logistic_regression", SCENARIO_REGION_INCLUDED, "baseline", "baseline"),
        CandidateSpec("cand_a", "A", "logistic_regression", SCENARIO_REGION_EXCLUDED, "baseline", "baseline"),
        CandidateSpec("cand_c", "C", "random_forest", SCENARIO_REGION_INCLUDED, "baseline", "baseline"),
        CandidateSpec("cand_d", "D", "random_forest", SCENARIO_REGION_EXCLUDED, "baseline", "baseline"),
        CandidateSpec("cand_e", "E", "dummy", SCENARIO_REGION_INCLUDED, "baseline", "baseline", is_reference_model=True),
    ]
    comparison_df = pd.DataFrame(
        [
            # Exact tie on AP, ROC-AUC, Brier -> cand_a beats cand_b lexicographically
            {"candidate_id": "cand_b", "average_precision_mean": 0.30, "roc_auc_mean": 0.65, "brier_score_mean": 0.14},
            {"candidate_id": "cand_a", "average_precision_mean": 0.30, "roc_auc_mean": 0.65, "brier_score_mean": 0.14},
            # Same AP & ROC-AUC, worse Brier -> ranks behind cand_a & cand_b
            {"candidate_id": "cand_c", "average_precision_mean": 0.30, "roc_auc_mean": 0.65, "brier_score_mean": 0.16},
            # Same AP, lower ROC-AUC -> ranks behind cand_c
            {"candidate_id": "cand_d", "average_precision_mean": 0.30, "roc_auc_mean": 0.62, "brier_score_mean": 0.12},
            # Lower AP -> last
            {"candidate_id": "cand_e", "average_precision_mean": 0.20, "roc_auc_mean": 0.70, "brier_score_mean": 0.10},
        ]
    )

    ranked_df, winner = select_best_candidate(comparison_df, specs)
    assert list(ranked_df["candidate_id"]) == ["cand_a", "cand_b", "cand_c", "cand_d", "cand_e"]
    assert list(ranked_df["comparison_rank"]) == [1, 2, 3, 4, 5]
    assert winner.candidate_id == "cand_a"


def test_scenario_feature_selection_and_identifier_exclusion() -> None:
    """Verifies region_included/region_excluded feature subsets and strict identifier exclusion."""
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    df = _make_synthetic_dataset(20, "SC", seed=3)

    X_inc, sel_inc, cat_inc, num_inc = _prepare_scenario_X(df, SCENARIO_REGION_INCLUDED, schema)
    assert "region" in sel_inc
    assert "region_missing_flag" not in sel_inc
    assert "subscription_id" not in X_inc.columns
    assert "account_id" not in X_inc.columns
    assert "region" in cat_inc
    assert len(sel_inc) == 7

    X_exc, sel_exc, cat_exc, num_exc = _prepare_scenario_X(df, SCENARIO_REGION_EXCLUDED, schema)
    assert "region" not in sel_exc
    assert "region_missing_flag" not in sel_exc
    assert "subscription_id" not in X_exc.columns
    assert "account_id" not in X_exc.columns
    assert "region" not in cat_exc
    assert len(sel_exc) == 6
    assert num_inc == num_exc


@pytest.mark.parametrize(
    "spec_id,expect_balanced,expect_tuned",
    [
        ("baseline_gb_region_included__baseline", False, False),
        ("balanced_gb_region_excluded__baseline", True, False),
        ("balanced_gb_region_included__tuned", True, True),
        ("logistic_regression_region_included", False, False),
        ("random_forest_region_excluded", False, False),
        ("dummy_prior", False, False),
    ],
)
def test_final_estimator_construction_for_all_candidate_types(
    monkeypatch: pytest.MonkeyPatch,
    spec_id: str,
    expect_balanced: bool,
    expect_tuned: bool,
) -> None:
    """Verifies final refit constructs the right estimator type (balanced/unbalanced, baseline/tuned, LR/RF/Dummy)."""
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    train_df = _make_synthetic_dataset(36, "TR", seed=10)
    spec = {s.candidate_id: s for s in get_candidate_specs()}[spec_id]

    if expect_tuned:
        # Shrink grid to 2 candidates in unit test so full 17-candidate search is not executed
        monkeypatch.setattr(
            "ml.src.evaluation.run_temporal_backtest.build_gb_param_grid",
            lambda imb: [
                {
                    "estimator__classifier__n_estimators": [10, 20],
                    "estimator__classifier__learning_rate": [0.1],
                    "estimator__classifier__max_depth": [2],
                    "estimator__classifier__min_samples_leaf": [5],
                }
            ],
        )

    refit_out = build_and_fit_final_estimator(
        selected_candidate=spec,
        train_df=train_df,
        schema=schema,
        target="target_churn_365d",
        n_splits=3,
        random_state=42,
    )
    est = refit_out["fitted_estimator"]
    details = refit_out["refit_details"]

    assert isinstance(est, BalancedSampleWeightClassifier) is expect_balanced
    assert details["n_train_samples"] == len(train_df)
    assert details["calibrated"] is False
    assert details["threshold_optimized"] is False

    if expect_tuned:
        assert details["full_train_grid_search_best_cv_ap"] is not None
        assert details["selected_hyperparameters"]["n_estimators"] in (10, 20)
    elif spec.model_name == "gradient_boosting":
        assert details["selected_hyperparameters"] == BASELINE_GB_PARAMS
        assert details["full_train_grid_search_best_cv_ap"] is None


def test_test_metrics_and_top_k_calculation() -> None:
    """Verifies test probability metrics, fixed 0.5 metrics, Top-K buckets, and lineage-only test predictions."""
    y_true = np.array([1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], dtype=int)
    y_prob = np.linspace(0.95, 0.05, len(y_true))

    topk = compute_test_top_k_metrics(y_true=y_true, y_prob=y_prob)
    assert set(topk.keys()) == {"top_5", "top_10", "top_15", "top_20"}
    # Top 5% of 20 = 1 row (index 0, true=1) -> precision=1.0, recall=1/3, lift=1.0 / (3/20) = 6.6667
    assert topk["top_5"]["selected_count"] == 1
    assert topk["top_5"]["precision"] == pytest.approx(1.0)
    assert topk["top_5"]["recall"] == pytest.approx(1.0 / 3.0)
    assert topk["top_5"]["precision_lift"] == pytest.approx(1.0 / 0.15)
    # Top 20% of 20 = 4 rows (indices 0,1,2,3 -> 3 positives) -> recall=1.0, precision=0.75
    assert topk["top_20"]["selected_count"] == 4
    assert topk["top_20"]["precision"] == pytest.approx(0.75)
    assert topk["top_20"]["recall"] == pytest.approx(1.0)

    # End-to-end evaluate_on_test_dataset check
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    train_df = _make_synthetic_dataset(30, "TR", seed=11)
    test_df = _make_synthetic_dataset(25, "TE", seed=12)
    spec = {s.candidate_id: s for s in get_candidate_specs()}["logistic_regression_region_excluded"]
    fitted = build_and_fit_final_estimator(spec, train_df, schema, n_splits=3)["fitted_estimator"]

    eval_out = evaluate_on_test_dataset(fitted, spec, test_df, schema)
    tm = eval_out["test_metrics"]
    preds_df = eval_out["test_predictions_df"]

    assert tm["probabilities_calibrated"] is False
    assert tm["threshold_optimized"] is False
    assert "brier_score_uncalibrated" in tm
    assert "log_loss_uncalibrated" in tm
    assert set(tm["top_k"].keys()) == {"top_5", "top_10", "top_15", "top_20"}
    assert len(preds_df) == len(test_df)
    assert list(preds_df["subscription_id"]) == list(test_df["subscription_id"])
    assert list(preds_df["account_id"]) == list(test_df["account_id"])


def test_orchestration_boundaries_with_mocked_cv_and_report_accuracy(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    """
    Verifies pipeline orchestration boundaries using a mocked `evaluate_training_candidates`
    and a spying `build_and_fit_final_estimator`:
      - Only `train_df` (never test `account_id`/`subscription_id`) is passed into training CV and refit.
      - Report accurately describes test label usage (input validation + final test evaluation only,
        never ranking/HPO/training) and includes Dummy Prior reference, nested HPO outputs, and all caveats.
    """
    train_df = _make_synthetic_dataset(36, "TRAIN_ONLY", seed=21)
    test_df = _make_synthetic_dataset(30, "TEST_ONLY", seed=22)
    cfg = _write_synthetic_split(tmp_path, train_df, test_df)

    test_accounts = set(test_df["account_id"])
    test_subs = set(test_df["subscription_id"])

    lr_spec = {s.candidate_id: s for s in get_candidate_specs()}["logistic_regression_region_excluded"]
    observed_cv_train_accounts: set[str] = set()
    observed_refit_train_accounts: set[str] = set()

    def fake_evaluate_training_candidates(**kwargs: Any) -> dict[str, Any]:
        received_df: pd.DataFrame = kwargs["train_df"]
        observed_cv_train_accounts.update(received_df["account_id"])
        assert set(received_df["account_id"]).isdisjoint(test_accounts)
        assert set(received_df["subscription_id"]).isdisjoint(test_subs)

        comp_df = pd.DataFrame(
            [
                {
                    "comparison_rank": 1,
                    "candidate_id": lr_spec.candidate_id,
                    "label": lr_spec.label,
                    "model": lr_spec.model_name,
                    "scenario": lr_spec.scenario,
                    "imbalance_method": lr_spec.imbalance_method,
                    "variant": lr_spec.variant,
                    "is_reference_model": False,
                    "target": "target_churn_365d",
                    "n_samples": len(received_df),
                    "n_positive": int(received_df["target_churn_365d"].sum()),
                    "n_folds": 3,
                    "calibrated": False,
                    "decision_threshold": 0.5,
                    "average_precision_mean": 0.42,
                    "average_precision_std": 0.03,
                    "roc_auc_mean": 0.68,
                    "roc_auc_std": 0.04,
                    "brier_score_mean": 0.18,
                    "brier_score_std": 0.01,
                    "log_loss_mean": 0.55,
                    "log_loss_std": 0.02,
                    "recall_mean": 0.30,
                    "recall_std": 0.05,
                    "precision_mean": 0.50,
                    "precision_std": 0.06,
                    "f1_mean": 0.37,
                    "f1_std": 0.05,
                }
            ]
        )
        fold_df = pd.DataFrame([{"candidate_id": lr_spec.candidate_id, "fold": 0, "average_precision": 0.42}])
        oof_df = pd.DataFrame(
            {
                "candidate_id": lr_spec.candidate_id,
                "subscription_id": received_df["subscription_id"].to_numpy(),
                "account_id": received_df["account_id"].to_numpy(),
                "y_true": received_df["target_churn_365d"].to_numpy(),
                "y_probability": np.full(len(received_df), 0.3),
                "fold": np.zeros(len(received_df), dtype=int),
            }
        )
        return {
            "candidate_comparison_df": comp_df,
            "fold_metrics_df": fold_df,
            "oof_predictions_df": oof_df,
            "nested_hpo_search_results_df": pd.DataFrame([{"config_key": "stub", "fold": 0}]),
            "nested_hpo_fold_metrics_df": pd.DataFrame([{"config_key": "stub", "fold": 0, "variant": "tuned"}]),
            "nested_hpo_paired_differences_df": pd.DataFrame([{"config_key": "stub", "fold": 0}]),
            "selected_candidate": lr_spec,
            "outer_fold_distributions": [],
        }

    orig_build_and_fit = build_and_fit_final_estimator

    def spying_build_and_fit(**kwargs: Any) -> dict[str, Any]:
        received_df: pd.DataFrame = kwargs["train_df"]
        observed_refit_train_accounts.update(received_df["account_id"])
        assert set(received_df["account_id"]).isdisjoint(test_accounts)
        assert set(received_df["subscription_id"]).isdisjoint(test_subs)
        return orig_build_and_fit(**kwargs)

    monkeypatch.setattr(
        "ml.src.evaluation.run_temporal_backtest.evaluate_training_candidates",
        fake_evaluate_training_candidates,
    )
    monkeypatch.setattr(
        "ml.src.evaluation.run_temporal_backtest.build_and_fit_final_estimator",
        spying_build_and_fit,
    )

    result = run_temporal_backtest(config=cfg, write_outputs=True)
    summary = result["summary"]
    report_md = result["report_markdown"]

    assert observed_cv_train_accounts == set(train_df["account_id"])
    assert observed_refit_train_accounts == set(train_df["account_id"])

    # Authoritative train observation date must be 2023-12-31
    assert summary["temporal_split_metadata"]["train_observation_date"] == "2023-12-31"
    assert summary["temporal_split_metadata"]["test_observation_date"] == "2024-12-31"
    assert "2023-12-31" in report_md
    assert "kalibre edilmemiş" in report_md.lower()
    assert "güven aralığı veya istatistiksel anlamlılık testi **değildir**" in report_md.lower()

    # Accurate test label handling statement (no overstated "never accessed" claim)
    assert "test etiketleri modelleme öncesi girdi bütünlüğü doğrulaması" in report_md.lower()
    assert "aday sıralaması, hiperparametre araması veya model eğitiminde hiçbir zaman kullanılmamıştır" in report_md.lower()
    assert "test labels were never accessed" not in report_md.lower()

    # Dummy Prior test reference present in summary and report
    dummy_ref = summary["test_evaluation"]["dummy_prior_reference"]
    assert dummy_ref["train_positive_rate_probability"] == pytest.approx(float(train_df["target_churn_365d"].mean()))
    assert dummy_ref["top_k_applicable"] is False
    assert "Dummy Prior Referansı (Eğitim Oranı)" in report_md
    assert "| Karşılaştırma Sırası |" in report_md

    # All required methodological limitations present in both summary and Markdown report
    for caveat in EVALUATION_METHODOLOGY_CAVEATS:
        assert caveat in summary["methodological_limitations"]
        assert _METHODOLOGICAL_LIMITATION_TR_MAP[caveat] in report_md

    # Verify all 9 output files created (7 CSVs + summary JSON + Markdown report)
    assert (cfg.output_data_dir / "training_cv_candidate_comparison.csv").exists()
    assert (cfg.output_data_dir / "training_cv_fold_metrics.csv").exists()
    assert (cfg.output_data_dir / "training_oof_predictions.csv").exists()
    assert (cfg.output_data_dir / "nested_hpo_search_results.csv").exists()
    assert (cfg.output_data_dir / "nested_hpo_fold_metrics.csv").exists()
    assert (cfg.output_data_dir / "nested_hpo_paired_differences.csv").exists()
    assert (cfg.output_data_dir / "test_predictions.csv").exists()
    assert (cfg.output_reports_dir / "temporal_backtest_summary.json").exists()
    assert (cfg.output_reports_dir / "temporal_backtest_report.md").exists()
    assert "nested_hpo_search_results.csv" in report_md
    assert "nested_hpo_fold_metrics.csv" in report_md
    assert "nested_hpo_paired_differences.csv" in report_md


def test_identifier_integrity_accepts_valid_unique_identifiers(tmp_path: Path) -> None:
    """Positive test: unique non-empty identifiers with zero overlap pass validation."""
    train_df = _make_synthetic_dataset(24, "TR", seed=31)
    test_df = _make_synthetic_dataset(24, "TE", seed=32)
    cfg = _write_synthetic_split(tmp_path / "valid_ids", train_df, test_df)

    validated = load_and_validate_inputs(cfg)
    assert len(validated.train_df) == 24
    assert len(validated.test_df) == 24
    assert validated.account_overlap_count == 0
    assert validated.subscription_overlap_count == 0


@pytest.mark.parametrize(
    "split_to_corrupt,col,bad_value,expected_msg",
    [
        ("train", "account_id", None, "null value"),
        ("test", "subscription_id", None, "null value"),
        ("train", "subscription_id", "", "null value|empty or whitespace-only"),
        ("test", "account_id", "   ", "empty or whitespace-only"),
    ],
)
def test_identifier_integrity_rejects_null_empty_whitespace(
    tmp_path: Path,
    split_to_corrupt: str,
    col: str,
    bad_value: Any,
    expected_msg: str,
) -> None:
    """Negative tests: null, empty, or whitespace-only identifiers are rejected."""
    train_df = _make_synthetic_dataset(24, "TR", seed=33)
    test_df = _make_synthetic_dataset(24, "TE", seed=34)

    if split_to_corrupt == "train":
        train_df.loc[0, col] = bad_value
    else:
        test_df.loc[0, col] = bad_value

    cfg = _write_synthetic_split(tmp_path / f"bad_{split_to_corrupt}_{col}", train_df, test_df)
    with pytest.raises(ValueError, match=expected_msg):
        load_and_validate_inputs(cfg)


@pytest.mark.parametrize("split_to_corrupt", ["train", "test"])
def test_identifier_integrity_rejects_duplicate_subscription_and_account_ids(
    tmp_path: Path,
    split_to_corrupt: str,
) -> None:
    """Negative tests: intra-split duplicate subscription_id or account_id raises explicit ValueError."""
    train_df = _make_synthetic_dataset(24, "TR", seed=35)
    test_df = _make_synthetic_dataset(24, "TE", seed=36)

    # Duplicate subscription_id
    tr_dup_sub, te_dup_sub = train_df.copy(), test_df.copy()
    target_df = tr_dup_sub if split_to_corrupt == "train" else te_dup_sub
    target_df.loc[1, "subscription_id"] = target_df.loc[0, "subscription_id"]
    cfg_sub = _write_synthetic_split(tmp_path / f"dup_sub_{split_to_corrupt}", tr_dup_sub, te_dup_sub)
    with pytest.raises(ValueError, match="duplicate subscription_id"):
        load_and_validate_inputs(cfg_sub)

    # Duplicate account_id (violates 1-row-per-account protocol assumption)
    tr_dup_acc, te_dup_acc = train_df.copy(), test_df.copy()
    target_df = tr_dup_acc if split_to_corrupt == "train" else te_dup_acc
    target_df.loc[1, "account_id"] = target_df.loc[0, "account_id"]
    cfg_acc = _write_synthetic_split(tmp_path / f"dup_acc_{split_to_corrupt}", tr_dup_acc, te_dup_acc)
    with pytest.raises(ValueError, match="duplicate account_id"):
        load_and_validate_inputs(cfg_acc)


def test_dummy_prior_reference_uses_only_train_rate_and_excludes_topk() -> None:
    """Verifies Dummy Prior test reference derives constant probability strictly from train y and omits Top-K."""
    y_train = np.array([1, 1, 0, 0, 0, 0, 0, 0, 0, 0], dtype=int)  # 0.20 positive rate
    y_test_a = np.array([1, 0, 0, 0, 0, 0, 0, 0, 0, 0], dtype=int)  # 0.10 positive rate
    y_test_b = np.array([1, 1, 1, 1, 0, 0, 0, 0, 0, 0], dtype=int)  # 0.40 positive rate

    ref_a = compute_dummy_prior_test_reference(y_train=y_train, y_test=y_test_a)
    ref_b = compute_dummy_prior_test_reference(y_train=y_train, y_test=y_test_b)

    # Constant prediction equals train rate regardless of test positive rate
    assert ref_a["train_positive_rate_probability"] == pytest.approx(0.20)
    assert ref_b["train_positive_rate_probability"] == pytest.approx(0.20)
    assert ref_a["roc_auc"] == pytest.approx(0.5)
    assert ref_b["roc_auc"] == pytest.approx(0.5)
    assert ref_a["average_precision"] == pytest.approx(0.10)
    assert ref_b["average_precision"] == pytest.approx(0.40)
    assert ref_a["top_k_applicable"] is False
    assert "top_k" not in ref_a
    assert ref_a["probabilities_calibrated"] is False


def test_select_best_candidate_excludes_reference_model_even_with_highest_ap() -> None:
    """Verifies reference model (dummy_prior) is never selected as the winning candidate."""
    specs = [
        CandidateSpec("dummy_prior", "Dummy", "dummy", SCENARIO_REGION_INCLUDED, "baseline", "baseline", is_reference_model=True),
        CandidateSpec("lr_inc", "LR", "logistic_regression", SCENARIO_REGION_INCLUDED, "baseline", "baseline", is_reference_model=False),
    ]
    comp_df = pd.DataFrame(
        [
            {"candidate_id": "dummy_prior", "average_precision_mean": 0.40, "roc_auc_mean": 0.50, "brier_score_mean": 0.15},
            {"candidate_id": "lr_inc", "average_precision_mean": 0.30, "roc_auc_mean": 0.60, "brier_score_mean": 0.17},
        ]
    )
    ranked_df, winner = select_best_candidate(comp_df, specs)
    assert len(ranked_df) == 2
    assert list(ranked_df["comparison_rank"]) == [1, 2]
    assert list(ranked_df["candidate_id"]) == ["dummy_prior", "lr_inc"]
    assert winner.candidate_id == "lr_inc"


def test_nested_hpo_audit_outputs_and_gridsearch_outer_fold_isolation(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    """
    Real (non-mocked) nested HPO test with a tiny 2-candidate grid and 2 outer folds:
      1. Verifies nested HPO audit DataFrames (`search_results`, `fold_metrics`, `paired_differences`)
         have expected row counts and required columns across all 4 GB configurations.
      2. Spies on `GridSearchCV.fit()` to verify NO outer validation row index ever enters inner CV fitting.
    """
    from sklearn.model_selection import GridSearchCV

    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    train_df = _make_synthetic_dataset(36, "HPO", seed=41)

    # Use a 2-candidate grid so the real nested CV runs in <2 seconds while testing all 4 GB configs
    def _small_gb_grid(imbalance_method: str) -> list[dict[str, list[Any]]]:
        prefix = "classifier__" if imbalance_method == "baseline" else "estimator__classifier__"
        return [
            {
                f"{prefix}n_estimators": [10, 15],
                f"{prefix}learning_rate": [0.1],
                f"{prefix}max_depth": [2],
                f"{prefix}min_samples_leaf": [5],
            }
        ]

    monkeypatch.setattr(
        "ml.src.models.hyperparameter_optimization_experiment.build_gb_param_grid",
        _small_gb_grid,
    )

    gridsearch_fit_indices: list[set[int]] = []
    orig_gs_fit = GridSearchCV.fit

    def spying_gs_fit(self: GridSearchCV, X: pd.DataFrame, y: Any = None, **fit_params: Any) -> GridSearchCV:
        gridsearch_fit_indices.append(set(X.index.tolist()))
        return orig_gs_fit(self, X, y, **fit_params)

    monkeypatch.setattr(GridSearchCV, "fit", spying_gs_fit)

    cv_out = evaluate_training_candidates(
        train_df=train_df,
        schema=schema,
        target="target_churn_365d",
        n_splits=2,
        random_state=42,
    )

    # 4 GB configs * 2 outer folds = 8 GridSearchCV.fit calls
    assert len(gridsearch_fit_indices) == 8
    all_indices = set(train_df.index.tolist())
    # Each outer training fold must be a strict subset (half of 36 = 18 rows) and disjoint from its validation fold
    for idx_set in gridsearch_fit_indices:
        assert len(idx_set) == 18
        assert idx_set.issubset(all_indices)
    # Within each GB config (pairs of consecutive folds), fold 0 train + fold 1 train partition all_indices
    for cfg_idx in range(4):
        f0_train = gridsearch_fit_indices[2 * cfg_idx]
        f1_train = gridsearch_fit_indices[2 * cfg_idx + 1]
        assert f0_train.isdisjoint(f1_train)
        assert (f0_train | f1_train) == all_indices

    search_df = cv_out["nested_hpo_search_results_df"]
    fold_df = cv_out["nested_hpo_fold_metrics_df"]
    paired_df = cv_out["nested_hpo_paired_differences_df"]

    # 4 configs * 2 folds * 2 candidates = 16 search rows
    assert len(search_df) == 16
    assert {"config_key", "fold", "candidate_index", "n_estimators", "mean_test_ap", "rank_test_ap"}.issubset(
        set(search_df.columns)
    )
    # 4 configs * 2 folds * 2 variants (baseline/tuned) = 16 fold rows
    assert len(fold_df) == 16
    assert {"config_key", "variant", "fold", "average_precision", "roc_auc", "brier_score", "log_loss"}.issubset(
        set(fold_df.columns)
    )
    # 4 configs * 2 folds = 8 paired rows
    assert len(paired_df) == 8
    assert {"config_key", "fold", "average_precision_baseline", "average_precision_tuned", "average_precision_diff"}.issubset(
        set(paired_df.columns)
    )
