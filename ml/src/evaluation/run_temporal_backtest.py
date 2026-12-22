"""
Reproducible Account-Disjoint Temporal Backtest Evaluation Pipeline.

Executes a leakage-safe temporal backtest on the account-disjoint split created
by `build_temporal_validation.py`:
  1. Verifies train/test CSV SHA-256 fingerprints, schemas, binary targets,
     row counts, target distributions, and zero account/subscription overlap
     against `temporal_split_summary.json`.
  2. Runs 5-fold stratified outer CV exclusively on the training dataset
     (`T0 = 2023-12-31`, 660 rows) across:
       - Dummy Classifier (reference candidate)
       - Logistic Regression (`region_included`, `region_excluded`)
       - Random Forest (`region_included`, `region_excluded`)
       - Four Gradient Boosting configurations (`HYPERPARAM_MODEL_CONFIGS`),
         each evaluated in both baseline and nested-HPO tuned variants
         using the existing 17-candidate search space.
  3. Selects the best candidate strictly from outer-fold training CV metrics
     (primary: mean Average Precision; tie-breakers: higher ROC-AUC, lower
     Brier Score, deterministic candidate ID).
  4. Refits the selected candidate on the complete training dataset (660 rows),
     running full-training CV grid search if a tuned GB candidate is selected.
  5. Evaluates the finalized estimator once on the account-disjoint test dataset
     (`T0 = 2024-12-31`, 710 rows) without calibration or threshold optimization.

Methodological framing:
  This evaluation is an account-disjoint temporal backtest, NOT an untouched
  independent external holdout. No production/prototype `.joblib` model
  artifacts are saved or overwritten.
"""

from __future__ import annotations

import argparse
import json
import logging
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
from sklearn.base import clone
from sklearn.model_selection import GridSearchCV, StratifiedKFold

from ml.src.evaluation.build_temporal_validation import (
    DEFAULT_TEMPORAL_OUTPUT_DIR,
    DEFAULT_TEMPORAL_REPORTS_DIR,
    compute_file_sha256,
)
from ml.src.evaluation.metrics import (
    DEFAULT_DECISION_THRESHOLD,
    compute_binary_metrics,
    compute_class_distribution,
    validate_binary_target,
)
from ml.src.models.cross_validation import (
    generate_cv_splits,
    run_cross_validation,
    summarize_fold_class_distributions,
)
from ml.src.models.experiment_config import (
    DEFAULT_CV_SPLITS,
    DEFAULT_MANIFEST_PATH,
    FeatureSchema,
    PRIMARY_TARGET,
    RANDOM_STATE,
    SCENARIO_REGION_EXCLUDED,
    SCENARIO_REGION_INCLUDED,
    load_feature_schema,
    resolve_scenario_features,
    to_relative_path,
)
from ml.src.models.hyperparameter_optimization_experiment import (
    BASELINE_GB_PARAMS,
    HYPERPARAM_MODEL_CONFIGS,
    TOP_K_CAPACITIES,
    build_gb_estimator,
    build_gb_param_grid,
    evaluate_config_nested_hyperparams,
    get_param_prefix,
)
from ml.src.models.model_registry import ModelRegistry, get_default_registry
from ml.src.models.preprocessing import prepare_feature_matrix
from ml.src.models.probability_calibration_experiment import CalibrationModelConfig
from ml.src.models.threshold_optimization_experiment import (
    _extract_positive_proba,
    _summarize_metric_values,
    compute_decision_metrics,
    compute_probability_metrics,
    select_top_k_predictions,
)

logger = logging.getLogger(__name__)

DEFAULT_TRAIN_DATASET_PATH = DEFAULT_TEMPORAL_OUTPUT_DIR / "train_dataset.csv"
DEFAULT_TEST_DATASET_PATH = DEFAULT_TEMPORAL_OUTPUT_DIR / "test_dataset.csv"
DEFAULT_SPLIT_SUMMARY_PATH = DEFAULT_TEMPORAL_REPORTS_DIR / "temporal_split_summary.json"
DEFAULT_EVALUATION_DATA_DIR = DEFAULT_TEMPORAL_OUTPUT_DIR / "evaluation"
DEFAULT_EVALUATION_REPORTS_DIR = DEFAULT_TEMPORAL_REPORTS_DIR / "evaluation"

EVALUATION_METHODOLOGY_CAVEATS: tuple[str, ...] = (
    "This is an account-disjoint temporal backtest, not an untouched independent external holdout.",
    "The 2024 cohort was used in earlier random-CV, ablation, and model-selection experiments.",
    "Source event completeness through the declared cutoff remains independently unverified.",
    "Time invariance of `region`, `segment`, and `plan_name` is assumed due to missing historical snapshots.",
    "Test metrics are descriptive evidence, not proof of production readiness.",
    "No probability calibration or threshold optimization was performed in this phase.",
)


@dataclass(frozen=True)
class TemporalBacktestConfig:
    """Configuration for the account-disjoint temporal backtest evaluation pipeline."""

    train_dataset_path: Path = DEFAULT_TRAIN_DATASET_PATH
    test_dataset_path: Path = DEFAULT_TEST_DATASET_PATH
    split_summary_path: Path = DEFAULT_SPLIT_SUMMARY_PATH
    manifest_path: Path = DEFAULT_MANIFEST_PATH
    output_data_dir: Path = DEFAULT_EVALUATION_DATA_DIR
    output_reports_dir: Path = DEFAULT_EVALUATION_REPORTS_DIR
    target: str = PRIMARY_TARGET
    n_splits: int = DEFAULT_CV_SPLITS
    random_state: int = RANDOM_STATE
    decision_threshold: float = DEFAULT_DECISION_THRESHOLD


@dataclass(frozen=True)
class CandidateSpec:
    """Declarative specification for a candidate configuration evaluated in training CV."""

    candidate_id: str
    label: str
    model_name: str
    scenario: str
    imbalance_method: str
    variant: str
    is_reference_model: bool = False
    gb_config: CalibrationModelConfig | None = None


@dataclass
class ValidatedBacktestInputs:
    """Validated train/test datasets and authoritative metadata."""

    train_df: pd.DataFrame
    test_df: pd.DataFrame
    split_summary: dict[str, Any]
    feature_schema: FeatureSchema
    train_sha256: str
    test_sha256: str
    account_overlap_count: int
    subscription_overlap_count: int


def get_candidate_specs() -> list[CandidateSpec]:
    """Build the ordered list of all candidate configurations evaluated in training CV."""
    specs: list[CandidateSpec] = [
        CandidateSpec(
            candidate_id="dummy_prior",
            label="Dummy Classifier (Prior Reference)",
            model_name="dummy",
            scenario=SCENARIO_REGION_INCLUDED,
            imbalance_method="baseline",
            variant="baseline",
            is_reference_model=True,
        ),
        CandidateSpec(
            candidate_id="logistic_regression_region_included",
            label="Logistic Regression (region_included)",
            model_name="logistic_regression",
            scenario=SCENARIO_REGION_INCLUDED,
            imbalance_method="baseline",
            variant="baseline",
        ),
        CandidateSpec(
            candidate_id="logistic_regression_region_excluded",
            label="Logistic Regression (region_excluded)",
            model_name="logistic_regression",
            scenario=SCENARIO_REGION_EXCLUDED,
            imbalance_method="baseline",
            variant="baseline",
        ),
        CandidateSpec(
            candidate_id="random_forest_region_included",
            label="Random Forest (region_included)",
            model_name="random_forest",
            scenario=SCENARIO_REGION_INCLUDED,
            imbalance_method="baseline",
            variant="baseline",
        ),
        CandidateSpec(
            candidate_id="random_forest_region_excluded",
            label="Random Forest (region_excluded)",
            model_name="random_forest",
            scenario=SCENARIO_REGION_EXCLUDED,
            imbalance_method="baseline",
            variant="baseline",
        ),
    ]
    for gb_cfg in HYPERPARAM_MODEL_CONFIGS:
        specs.append(
            CandidateSpec(
                candidate_id=f"{gb_cfg.key}__baseline",
                label=f"{gb_cfg.label} [baseline]",
                model_name=gb_cfg.model_name,
                scenario=gb_cfg.scenario,
                imbalance_method=gb_cfg.imbalance_method,
                variant="baseline",
                gb_config=gb_cfg,
            )
        )
        specs.append(
            CandidateSpec(
                candidate_id=f"{gb_cfg.key}__tuned",
                label=f"{gb_cfg.label} [tuned]",
                model_name=gb_cfg.model_name,
                scenario=gb_cfg.scenario,
                imbalance_method=gb_cfg.imbalance_method,
                variant="tuned",
                gb_config=gb_cfg,
            )
        )
    return specs


def _validate_identifier_column(
    df: pd.DataFrame,
    col: str,
    split_name: str,
) -> set[str]:
    """
    Validate identifier integrity within a single split:
      - Reject null/NaN values
      - Reject empty or whitespace-only values
      - Enforce strict uniqueness within the split (including one row per account_id
        under the current temporal backtest protocol)
    """
    series = df[col]
    if series.isna().any():
        n_null = int(series.isna().sum())
        raise ValueError(
            f"{split_name} dataset contains {n_null} null value(s) in identifier column '{col}'."
        )

    stripped = series.astype(str).str.strip()
    if (stripped == "").any():
        n_blank = int((stripped == "").sum())
        raise ValueError(
            f"{split_name} dataset contains {n_blank} empty or whitespace-only value(s) in identifier column '{col}'."
        )

    if not stripped.is_unique:
        n_dup = int(stripped.duplicated().sum())
        if col == "account_id":
            raise ValueError(
                f"{split_name} dataset contains {n_dup} duplicate account_id value(s); "
                f"the current temporal backtest protocol assumes exactly one row per account_id within each split."
            )
        raise ValueError(
            f"{split_name} dataset contains {n_dup} duplicate {col} value(s)."
        )

    return set(stripped.unique())


def load_and_validate_inputs(config: TemporalBacktestConfig) -> ValidatedBacktestInputs:
    """
    Load and strictly validate temporal train/test CSVs, split summary metadata,
    and feature schema before any model training begins.
    """
    split_summary_path = Path(config.split_summary_path)
    train_path = Path(config.train_dataset_path)
    test_path = Path(config.test_dataset_path)

    if not split_summary_path.exists():
        raise FileNotFoundError(f"Temporal split summary not found at: {split_summary_path}")
    if not train_path.exists():
        raise FileNotFoundError(f"Temporal train dataset not found at: {train_path}")
    if not test_path.exists():
        raise FileNotFoundError(f"Temporal test dataset not found at: {test_path}")

    with open(split_summary_path, "r", encoding="utf-8") as f:
        split_summary = json.load(f)

    schema = load_feature_schema(config.manifest_path)

    # 1. Verify SHA-256 fingerprints against temporal_split_summary.json
    fingerprints = split_summary.get("dataset_fingerprints", {})
    expected_train_sha = fingerprints.get("train_dataset_sha256")
    expected_test_sha = fingerprints.get("test_dataset_sha256")
    if not expected_train_sha or not expected_test_sha:
        raise ValueError("Split summary is missing train/test dataset SHA-256 fingerprints.")

    actual_train_sha = compute_file_sha256(train_path)
    actual_test_sha = compute_file_sha256(test_path)
    if actual_train_sha != expected_train_sha:
        raise ValueError(
            f"Train dataset SHA-256 mismatch: expected '{expected_train_sha}', got '{actual_train_sha}'."
        )
    if actual_test_sha != expected_test_sha:
        raise ValueError(
            f"Test dataset SHA-256 mismatch: expected '{expected_test_sha}', got '{actual_test_sha}'."
        )

    # 2. Load CSVs
    train_df = pd.read_csv(train_path)
    test_df = pd.read_csv(test_path)

    # 3. Verify identifiers never appear in feature columns
    meta_set = set(schema.metadata_columns)
    feat_set = set(schema.all_feature_columns)
    if meta_set & feat_set:
        raise ValueError(
            f"Identifier metadata columns must never appear in feature columns: {sorted(meta_set & feat_set)}"
        )

    # 4. Verify selected target is valid
    if config.target not in schema.target_columns:
        raise ValueError(
            f"Invalid target '{config.target}'. Valid targets in feature schema: {list(schema.target_columns)}"
        )
    summary_targets = split_summary.get("schema", {}).get("target_columns", [])
    if summary_targets and config.target not in summary_targets:
        raise ValueError(
            f"Target '{config.target}' is not present in split summary target_columns: {summary_targets}"
        )

    # 5. Verify required columns and matching train/test schemas
    required_cols = set(schema.metadata_columns) | set(schema.all_feature_columns) | set(schema.target_columns)
    missing_train = sorted(required_cols - set(train_df.columns))
    missing_test = sorted(required_cols - set(test_df.columns))
    if missing_train:
        raise ValueError(f"Train dataset is missing required columns: {missing_train}")
    if missing_test:
        raise ValueError(f"Test dataset is missing required columns: {missing_test}")

    if list(train_df.columns) != list(test_df.columns):
        raise ValueError(
            f"Train/test schema mismatch: train={list(train_df.columns)} vs test={list(test_df.columns)}"
        )

    # 6. Verify binary target and presence of both classes {0, 1}
    y_train = validate_binary_target(train_df[config.target], name="train_target")
    y_test = validate_binary_target(test_df[config.target], name="test_target")
    if set(np.unique(y_train)) != {0, 1}:
        raise ValueError(f"Train target '{config.target}' must contain both classes {{0, 1}}.")
    if set(np.unique(y_test)) != {0, 1}:
        raise ValueError(f"Test target '{config.target}' must contain both classes {{0, 1}}.")

    # 7. Verify identifier integrity (non-null, non-empty/whitespace, intra-split uniqueness)
    train_accounts = _validate_identifier_column(train_df, "account_id", "Train")
    test_accounts = _validate_identifier_column(test_df, "account_id", "Test")
    train_subscriptions = _validate_identifier_column(train_df, "subscription_id", "Train")
    test_subscriptions = _validate_identifier_column(test_df, "subscription_id", "Test")

    # 8. Verify zero account_id and subscription_id overlap across splits
    account_overlap = train_accounts & test_accounts
    if account_overlap:
        raise ValueError(
            f"Account overlap detected between train and test datasets: {len(account_overlap)} shared accounts."
        )

    subscription_overlap = train_subscriptions & test_subscriptions
    if subscription_overlap:
        raise ValueError(
            f"Subscription overlap detected between train and test datasets: "
            f"{len(subscription_overlap)} shared subscriptions."
        )

    # 8. Verify row counts and target distributions against temporal_split_summary.json
    expected_train_rows = split_summary.get("final_train_rows")
    expected_test_rows = split_summary.get("final_test_rows")
    if expected_train_rows is not None and len(train_df) != int(expected_train_rows):
        raise ValueError(
            f"Train row count mismatch: expected {expected_train_rows} from split summary, got {len(train_df)}."
        )
    if expected_test_rows is not None and len(test_df) != int(expected_test_rows):
        raise ValueError(
            f"Test row count mismatch: expected {expected_test_rows} from split summary, got {len(test_df)}."
        )

    if config.target == split_summary.get("selected_target"):
        train_dist = split_summary.get("train_target_distribution", {})
        test_dist = split_summary.get("test_target_distribution", {})
        actual_train_pos = int(np.sum(y_train == 1))
        actual_train_neg = int(np.sum(y_train == 0))
        actual_test_pos = int(np.sum(y_test == 1))
        actual_test_neg = int(np.sum(y_test == 0))

        if (
            actual_train_pos != int(train_dist["positive_count"])
            or actual_train_neg != int(train_dist["negative_count"])
        ):
            raise ValueError(
                f"Train target distribution mismatch for '{config.target}': "
                f"expected (pos={train_dist['positive_count']}, neg={train_dist['negative_count']}), "
                f"got (pos={actual_train_pos}, neg={actual_train_neg})."
            )
        if (
            actual_test_pos != int(test_dist["positive_count"])
            or actual_test_neg != int(test_dist["negative_count"])
        ):
            raise ValueError(
                f"Test target distribution mismatch for '{config.target}': "
                f"expected (pos={test_dist['positive_count']}, neg={test_dist['negative_count']}), "
                f"got (pos={actual_test_pos}, neg={actual_test_neg})."
            )

    return ValidatedBacktestInputs(
        train_df=train_df,
        test_df=test_df,
        split_summary=split_summary,
        feature_schema=schema,
        train_sha256=actual_train_sha,
        test_sha256=actual_test_sha,
        account_overlap_count=len(account_overlap),
        subscription_overlap_count=len(subscription_overlap),
    )


def _prepare_scenario_X(
    df: pd.DataFrame,
    scenario: str,
    schema: FeatureSchema,
) -> tuple[pd.DataFrame, list[str], list[str], list[str]]:
    """Extract leakage-safe feature matrix X for a scenario using manifest schema."""
    selected, categorical, numeric = resolve_scenario_features(scenario, schema)
    X = prepare_feature_matrix(
        df=df,
        feature_columns=selected,
        categorical_columns=categorical,
        metadata_columns=schema.metadata_columns,
        target_columns=schema.target_columns,
        excluded_columns=schema.excluded_columns,
    )
    return X, selected, categorical, numeric


def _summarize_candidate_from_oof(
    spec: CandidateSpec,
    oof_df: pd.DataFrame,
    target: str,
    decision_threshold: float = DEFAULT_DECISION_THRESHOLD,
) -> tuple[dict[str, Any], list[dict[str, Any]]]:
    """
    Compute uniform outer-fold metrics (AP, ROC-AUC, Brier Score, Log Loss,
    Recall, Precision, F1 at fixed threshold 0.5) from a candidate's OOF table.
    """
    fold_rows: list[dict[str, Any]] = []
    for fold_id, grp in oof_df.groupby("fold", sort=True):
        y_val = grp["y_true"].to_numpy(dtype=int)
        y_prob = grp["y_probability"].to_numpy(dtype=float)
        prob_m = compute_probability_metrics(y_true=y_val, y_prob=y_prob)
        bin_m = compute_binary_metrics(y_true=y_val, y_prob=y_prob, threshold=decision_threshold)
        fold_rows.append(
            {
                "candidate_id": spec.candidate_id,
                "label": spec.label,
                "model": spec.model_name,
                "scenario": spec.scenario,
                "imbalance_method": spec.imbalance_method,
                "variant": spec.variant,
                "is_reference_model": spec.is_reference_model,
                "target": target,
                "fold": int(fold_id),
                "n_samples": int(len(y_val)),
                "n_positive": int(np.sum(y_val == 1)),
                "average_precision": float(prob_m["average_precision"]),
                "roc_auc": float(prob_m["roc_auc"]),
                "brier_score": float(prob_m["brier_score"]),
                "log_loss": float(prob_m["log_loss"]),
                "recall": float(bin_m["recall"]),
                "precision": float(bin_m["precision"]),
                "f1": float(bin_m["f1"]),
            }
        )

    fold_df = pd.DataFrame(fold_rows)
    y_all = oof_df["y_true"].to_numpy(dtype=int)
    p_all = oof_df["y_probability"].to_numpy(dtype=float)
    pooled_prob = compute_probability_metrics(y_true=y_all, y_prob=p_all)
    pooled_bin = compute_binary_metrics(y_true=y_all, y_prob=p_all, threshold=decision_threshold)

    summary_row: dict[str, Any] = {
        "candidate_id": spec.candidate_id,
        "label": spec.label,
        "model": spec.model_name,
        "scenario": spec.scenario,
        "imbalance_method": spec.imbalance_method,
        "variant": spec.variant,
        "is_reference_model": spec.is_reference_model,
        "target": target,
        "n_samples": int(len(y_all)),
        "n_positive": int(np.sum(y_all == 1)),
        "n_folds": int(len(fold_rows)),
        "calibrated": False,
        "decision_threshold": float(decision_threshold),
    }

    for metric in ("average_precision", "roc_auc", "brier_score", "log_loss", "recall", "precision", "f1"):
        stats = _summarize_metric_values(fold_df[metric].to_numpy(dtype=float))
        summary_row[f"{metric}_mean"] = stats["mean"]
        summary_row[f"{metric}_std"] = stats["std"]

    summary_row["average_precision_oof_diagnostic"] = float(pooled_prob["average_precision"])
    summary_row["roc_auc_oof_diagnostic"] = float(pooled_prob["roc_auc"])
    summary_row["brier_score_oof_diagnostic"] = float(pooled_prob["brier_score"])
    summary_row["log_loss_oof_diagnostic"] = float(pooled_prob["log_loss"])
    summary_row["f1_oof_diagnostic"] = float(pooled_bin["f1"])

    return summary_row, fold_rows


def select_best_candidate(
    candidate_comparison_df: pd.DataFrame,
    candidate_specs: list[CandidateSpec],
) -> tuple[pd.DataFrame, CandidateSpec]:
    """
    Deterministically rank candidates using outer-fold training CV metrics:
      1. Primary metric: higher `average_precision_mean`
      2. First tie-breaker: higher `roc_auc_mean`
      3. Second tie-breaker: lower `brier_score_mean`
      4. Final deterministic tie-breaker: ascending `candidate_id`

    Reference models (`is_reference_model == True`) remain visible in the ranked
    comparison table for context but are excluded from winning model selection
    whenever at least one non-reference candidate is present.
    """
    if candidate_comparison_df.empty:
        raise ValueError("Candidate comparison DataFrame must not be empty.")

    ranked_df = candidate_comparison_df.sort_values(
        by=["average_precision_mean", "roc_auc_mean", "brier_score_mean", "candidate_id"],
        ascending=[False, False, True, True],
        kind="mergesort",
    ).reset_index(drop=True)
    ranked_df.insert(0, "comparison_rank", np.arange(1, len(ranked_df) + 1, dtype=int))

    spec_map = {s.candidate_id: s for s in candidate_specs}
    eligible_df = ranked_df[
        ~ranked_df["candidate_id"].map(lambda cid: spec_map[cid].is_reference_model if cid in spec_map else False)
    ]
    winner_row = eligible_df.iloc[0] if not eligible_df.empty else ranked_df.iloc[0]
    winner_id = str(winner_row["candidate_id"])
    if winner_id not in spec_map:
        raise KeyError(f"Selected candidate_id '{winner_id}' not found in candidate_specs.")

    return ranked_df, spec_map[winner_id]


def evaluate_training_candidates(
    train_df: pd.DataFrame,
    schema: FeatureSchema,
    target: str = PRIMARY_TARGET,
    n_splits: int = DEFAULT_CV_SPLITS,
    random_state: int = RANDOM_STATE,
    decision_threshold: float = DEFAULT_DECISION_THRESHOLD,
    registry: ModelRegistry | None = None,
) -> dict[str, Any]:
    """
    Run training-only outer CV across all candidate configurations using one shared
    set of stratified outer splits. Test data is never passed into this function.
    """
    active_registry = registry or get_default_registry()
    y_train = validate_binary_target(train_df[target], name="train_target")
    metadata_df = train_df[list(schema.metadata_columns)].copy()

    outer_splits = generate_cv_splits(
        y=y_train,
        n_splits=n_splits,
        shuffle=True,
        random_state=random_state,
    )
    fold_distributions = summarize_fold_class_distributions(y_train, outer_splits)

    all_specs = get_candidate_specs()
    spec_by_id = {s.candidate_id: s for s in all_specs}

    summary_rows: list[dict[str, Any]] = []
    fold_rows: list[dict[str, Any]] = []
    oof_frames: list[pd.DataFrame] = []
    nested_search_rows: list[dict[str, Any]] = []
    nested_fold_rows: list[dict[str, Any]] = []
    nested_paired_rows: list[dict[str, Any]] = []

    # Cache scenario feature matrices to avoid redundant preparation
    scenario_cache: dict[str, tuple[pd.DataFrame, list[str], list[str], list[str]]] = {}
    for scenario in (SCENARIO_REGION_INCLUDED, SCENARIO_REGION_EXCLUDED):
        scenario_cache[scenario] = _prepare_scenario_X(train_df, scenario, schema)

    # 1. Non-GB candidates evaluated via existing run_cross_validation
    for spec in all_specs:
        if spec.model_name == "gradient_boosting":
            continue

        X_train, _, cat_cols, num_cols = scenario_cache[spec.scenario]
        pipeline = active_registry.create_pipeline(
            name=spec.model_name,
            categorical_features=cat_cols,
            numeric_features=num_cols,
            random_state=random_state,
        )
        logger.info("Evaluating training CV candidate: %s", spec.candidate_id)
        cv_res = run_cross_validation(
            pipeline=pipeline,
            X=X_train,
            y=y_train,
            metadata_df=metadata_df,
            scenario=spec.scenario,
            target=target,
            model_name=spec.model_name,
            splits=outer_splits,
            n_splits=n_splits,
            shuffle=True,
            random_state=random_state,
            decision_threshold=decision_threshold,
        )

        oof_df = cv_res.oof_predictions.copy()
        oof_df.insert(0, "candidate_id", spec.candidate_id)
        oof_df.insert(1, "scenario", spec.scenario)
        oof_df.insert(2, "imbalance_method", spec.imbalance_method)
        oof_df.insert(3, "variant", spec.variant)
        oof_frames.append(oof_df)

        s_row, f_rows = _summarize_candidate_from_oof(
            spec=spec,
            oof_df=oof_df,
            target=target,
            decision_threshold=decision_threshold,
        )
        summary_rows.append(s_row)
        fold_rows.extend(f_rows)

    # 2. Gradient Boosting configurations evaluated via existing nested HPO evaluator
    for gb_cfg in HYPERPARAM_MODEL_CONFIGS:
        X_train, _, cat_cols, num_cols = scenario_cache[gb_cfg.scenario]
        gb_estimator = build_gb_estimator(
            config=gb_cfg,
            categorical_features=cat_cols,
            numeric_features=num_cols,
            random_state=random_state,
            registry=active_registry,
        )
        logger.info("Evaluating nested HPO training CV for GB config: %s", gb_cfg.key)
        nested_res = evaluate_config_nested_hyperparams(
            config=gb_cfg,
            estimator=gb_estimator,
            X=X_train,
            y=y_train,
            metadata_df=metadata_df,
            outer_splits=outer_splits,
            target=target,
            n_splits=n_splits,
            shuffle=True,
            random_state=random_state,
        )

        # Preserve full nested HPO audit records
        nested_search_rows.extend(nested_res["search_rows"])
        nested_fold_rows.extend(nested_res["fold_rows"])
        nested_paired_rows.extend(nested_res["paired_rows"])

        nested_oof = nested_res["oof_df"]
        for variant in ("baseline", "tuned"):
            cand_id = f"{gb_cfg.key}__{variant}"
            spec = spec_by_id[cand_id]
            v_oof = nested_oof[nested_oof["variant"] == variant].copy()
            v_oof["y_pred_0_5"] = (v_oof["y_probability"] >= decision_threshold).astype(int)
            v_oof_norm = pd.DataFrame(
                {
                    "candidate_id": spec.candidate_id,
                    "scenario": spec.scenario,
                    "imbalance_method": spec.imbalance_method,
                    "variant": spec.variant,
                    "subscription_id": v_oof["subscription_id"].to_numpy(),
                    "account_id": v_oof["account_id"].to_numpy(),
                    "target": target,
                    "model": spec.model_name,
                    "y_true": v_oof["y_true"].to_numpy(dtype=int),
                    "y_probability": v_oof["y_probability"].to_numpy(dtype=float),
                    "y_pred_0_5": v_oof["y_pred_0_5"].to_numpy(dtype=int),
                    "fold": v_oof["fold"].to_numpy(dtype=int),
                }
            )
            oof_frames.append(v_oof_norm)

            s_row, f_rows = _summarize_candidate_from_oof(
                spec=spec,
                oof_df=v_oof_norm,
                target=target,
                decision_threshold=decision_threshold,
            )
            summary_rows.append(s_row)
            fold_rows.extend(f_rows)

    comparison_df = pd.DataFrame(summary_rows)
    ranked_comparison_df, selected_spec = select_best_candidate(comparison_df, all_specs)
    fold_metrics_df = pd.DataFrame(fold_rows)
    oof_predictions_df = pd.concat(oof_frames, ignore_index=True)

    return {
        "candidate_comparison_df": ranked_comparison_df,
        "fold_metrics_df": fold_metrics_df,
        "oof_predictions_df": oof_predictions_df,
        "nested_hpo_search_results_df": pd.DataFrame(nested_search_rows),
        "nested_hpo_fold_metrics_df": pd.DataFrame(nested_fold_rows),
        "nested_hpo_paired_differences_df": pd.DataFrame(nested_paired_rows),
        "selected_candidate": selected_spec,
        "outer_fold_distributions": fold_distributions,
    }


def build_and_fit_final_estimator(
    selected_candidate: CandidateSpec,
    train_df: pd.DataFrame,
    schema: FeatureSchema,
    target: str = PRIMARY_TARGET,
    n_splits: int = DEFAULT_CV_SPLITS,
    random_state: int = RANDOM_STATE,
    registry: ModelRegistry | None = None,
) -> dict[str, Any]:
    """
    Recreate the selected estimator from its configuration and fit it on the
    complete training dataset. Test data is never passed into this function.
    """
    active_registry = registry or get_default_registry()
    X_train, selected_features, cat_cols, num_cols = _prepare_scenario_X(
        train_df, selected_candidate.scenario, schema
    )
    y_train = validate_binary_target(train_df[target], name="train_target")

    refit_details: dict[str, Any] = {
        "candidate_id": selected_candidate.candidate_id,
        "label": selected_candidate.label,
        "model": selected_candidate.model_name,
        "scenario": selected_candidate.scenario,
        "imbalance_method": selected_candidate.imbalance_method,
        "variant": selected_candidate.variant,
        "selected_features": selected_features,
        "categorical_features": cat_cols,
        "numeric_features": num_cols,
        "n_train_samples": int(len(X_train)),
        "n_train_positive": int(np.sum(y_train == 1)),
        "calibrated": False,
        "threshold_optimized": False,
    }

    if selected_candidate.model_name == "gradient_boosting":
        gb_cfg = selected_candidate.gb_config or CalibrationModelConfig(
            key=selected_candidate.candidate_id.split("__")[0],
            label=selected_candidate.label,
            model_name="gradient_boosting",
            scenario=selected_candidate.scenario,
            imbalance_method=selected_candidate.imbalance_method,
        )
        base_est = build_gb_estimator(
            config=gb_cfg,
            categorical_features=cat_cols,
            numeric_features=num_cols,
            random_state=random_state,
            registry=active_registry,
        )
        prefix = get_param_prefix(selected_candidate.imbalance_method)

        if selected_candidate.variant == "tuned":
            param_grid = build_gb_param_grid(selected_candidate.imbalance_method)
            cv = StratifiedKFold(n_splits=n_splits, shuffle=True, random_state=random_state)
            grid_search = GridSearchCV(
                estimator=clone(base_est),
                param_grid=param_grid,
                scoring="average_precision",
                cv=cv,
                refit=True,
                n_jobs=1,
                pre_dispatch=1,
                return_train_score=False,
                error_score="raise",
            )
            grid_search.fit(X_train, y_train)
            fitted_estimator = grid_search.best_estimator_
            selected_hyperparams = {
                param: grid_search.best_params_[f"{prefix}{param}"]
                for param in BASELINE_GB_PARAMS
            }
            refit_details["selected_hyperparameters"] = {
                "n_estimators": int(selected_hyperparams["n_estimators"]),
                "learning_rate": float(selected_hyperparams["learning_rate"]),
                "max_depth": int(selected_hyperparams["max_depth"]),
                "min_samples_leaf": int(selected_hyperparams["min_samples_leaf"]),
            }
            refit_details["full_train_grid_search_best_cv_ap"] = float(grid_search.best_score_)
            refit_details["full_train_grid_search_n_candidates"] = len(grid_search.cv_results_["params"])
        else:
            fitted_estimator = clone(base_est)
            fitted_estimator.set_params(
                **{f"{prefix}{k}": v for k, v in BASELINE_GB_PARAMS.items()}
            )
            fitted_estimator.fit(X_train, y_train)
            refit_details["selected_hyperparameters"] = dict(BASELINE_GB_PARAMS)
            refit_details["full_train_grid_search_best_cv_ap"] = None
            refit_details["full_train_grid_search_n_candidates"] = 1
    else:
        pipeline = active_registry.create_pipeline(
            name=selected_candidate.model_name,
            categorical_features=cat_cols,
            numeric_features=num_cols,
            random_state=random_state,
        )
        fitted_estimator = clone(pipeline)
        fitted_estimator.fit(X_train, y_train)
        classifier = fitted_estimator.named_steps["classifier"]
        refit_details["selected_hyperparameters"] = {
            k: (v if isinstance(v, (int, float, str, bool, type(None))) else str(v))
            for k, v in classifier.get_params().items()
        }
        refit_details["full_train_grid_search_best_cv_ap"] = None
        refit_details["full_train_grid_search_n_candidates"] = 1

    return {
        "fitted_estimator": fitted_estimator,
        "refit_details": refit_details,
    }


def compute_test_top_k_metrics(
    y_true: np.ndarray,
    y_prob: np.ndarray,
) -> dict[str, dict[str, Any]]:
    """
    Compute Top-5%, Top-10%, Top-15%, and Top-20% Precision, Recall, and
    Precision Lift using the existing label-independent Top-K helpers.
    """
    results: dict[str, dict[str, Any]] = {}
    for key, fraction in TOP_K_CAPACITIES:
        y_pred, cutoff_prob, k = select_top_k_predictions(y_prob=y_prob, capacity_fraction=fraction)
        dec = compute_decision_metrics(y_true=y_true, y_pred=y_pred)
        results[key] = {
            "capacity_fraction": float(fraction),
            "capacity_pct": int(round(fraction * 100)),
            "selected_count": int(k),
            "cutoff_probability": float(cutoff_prob),
            "precision": float(dec["precision"]),
            "recall": float(dec["recall"]),
            "precision_lift": float(dec["precision_lift"]),
            "tp": int(dec["tp"]),
            "fp": int(dec["fp"]),
            "tn": int(dec["tn"]),
            "fn": int(dec["fn"]),
        }
    return results


def evaluate_on_test_dataset(
    fitted_estimator: Any,
    selected_candidate: CandidateSpec,
    test_df: pd.DataFrame,
    schema: FeatureSchema,
    target: str = PRIMARY_TARGET,
    decision_threshold: float = DEFAULT_DECISION_THRESHOLD,
) -> dict[str, Any]:
    """
    Perform the single final evaluation on the account-disjoint test dataset.
    Identifiers are attached strictly for prediction lineage, never model input.
    """
    X_test, _, _, _ = _prepare_scenario_X(test_df, selected_candidate.scenario, schema)
    y_test = validate_binary_target(test_df[target], name="test_target")

    proba = fitted_estimator.predict_proba(X_test)
    test_prob = _extract_positive_proba(proba, fitted_estimator.classes_)
    test_pred_0_5 = (test_prob >= decision_threshold).astype(int)

    prob_metrics = compute_probability_metrics(y_true=y_test, y_prob=test_prob)
    bin_metrics = compute_binary_metrics(
        y_true=y_test,
        y_prob=test_prob,
        threshold=decision_threshold,
    )
    top_k_metrics = compute_test_top_k_metrics(y_true=y_test, y_prob=test_prob)

    test_predictions_df = pd.DataFrame(
        {
            "subscription_id": test_df["subscription_id"].to_numpy(),
            "account_id": test_df["account_id"].to_numpy(),
            "target": target,
            "candidate_id": selected_candidate.candidate_id,
            "model": selected_candidate.model_name,
            "scenario": selected_candidate.scenario,
            "imbalance_method": selected_candidate.imbalance_method,
            "variant": selected_candidate.variant,
            "y_true": y_test,
            "y_probability": test_prob,
            "y_pred_0_5": test_pred_0_5,
        }
    )

    test_metrics = {
        "n_samples": int(len(y_test)),
        "n_positive": int(np.sum(y_test == 1)),
        "n_negative": int(np.sum(y_test == 0)),
        "positive_rate_pct": round(float(np.mean(y_test) * 100.0), 2),
        "decision_threshold": float(decision_threshold),
        "threshold_optimized": False,
        "probabilities_calibrated": False,
        "average_precision": float(prob_metrics["average_precision"]),
        "roc_auc": float(prob_metrics["roc_auc"]),
        "brier_score_uncalibrated": float(prob_metrics["brier_score"]),
        "log_loss_uncalibrated": float(prob_metrics["log_loss"]),
        "precision_at_0_5": float(bin_metrics["precision"]),
        "recall_at_0_5": float(bin_metrics["recall"]),
        "f1_at_0_5": float(bin_metrics["f1"]),
        "top_k": top_k_metrics,
    }

    return {
        "test_metrics": test_metrics,
        "test_predictions_df": test_predictions_df,
    }


def compute_dummy_prior_test_reference(
    y_train: Any,
    y_test: Any,
) -> dict[str, Any]:
    """
    Compute a train-only Dummy Prior reference benchmark on the test dataset.

    The constant predicted probability is computed strictly from the training
    target positive rate and applied identically to every test row. Test labels
    are never used to compute or adjust the reference probability. Top-K
    comparison is intentionally omitted because constant probabilities rank all
    test observations equally.
    """
    y_train_arr = validate_binary_target(y_train, name="y_train")
    y_test_arr = validate_binary_target(y_test, name="y_test")

    train_prior_prob = float(np.mean(y_train_arr))
    y_prob_ref = np.full(len(y_test_arr), train_prior_prob, dtype=float)
    prob_metrics = compute_probability_metrics(y_true=y_test_arr, y_prob=y_prob_ref)

    return {
        "reference_name": "dummy_prior_train_rate",
        "description": (
            "Constant probability equal to the training dataset positive rate applied to every test row. "
            "Excluded from model selection; Top-K comparison is omitted because constant probabilities "
            "rank all observations identically."
        ),
        "train_positive_rate_probability": train_prior_prob,
        "n_test_samples": int(len(y_test_arr)),
        "n_test_positive": int(np.sum(y_test_arr == 1)),
        "probabilities_calibrated": False,
        "average_precision": float(prob_metrics["average_precision"]),
        "roc_auc": float(prob_metrics["roc_auc"]),
        "brier_score_uncalibrated": float(prob_metrics["brier_score"]),
        "log_loss_uncalibrated": float(prob_metrics["log_loss"]),
        "top_k_applicable": False,
    }


_METHODOLOGICAL_LIMITATION_TR_MAP: dict[str, str] = {
    "This is an account-disjoint temporal backtest, not an untouched independent external holdout.": (
        "Bu değerlendirme, hesap-ayrık bir zamansal geri testtir (account-disjoint temporal backtest); "
        "dokunulmamış bağımsız bir dış tutma (independent external holdout) değildir."
    ),
    "The 2024 cohort was used in earlier random-CV, ablation, and model-selection experiments.": (
        "2024 kohortu daha önceki rastgele çapraz doğrulama (random-CV), özellik eksiltme (ablation) "
        "ve model seçimi deneylerinde kullanılmıştır."
    ),
    "Source event completeness through the declared cutoff remains independently unverified.": (
        "Beyan edilen kesim tarihine kadar kaynak olay bütünlüğü bağımsız olarak doğrulanmamıştır."
    ),
    "Time invariance of `region`, `segment`, and `plan_name` is assumed due to missing historical snapshots.": (
        "Tarihsel anlık görüntüler (historical snapshot) bulunmadığından `region`, `segment` ve `plan_name` "
        "alanlarının zaman içinde sabit kaldığı varsayılmıştır."
    ),
    "Test metrics are descriptive evidence, not proof of production readiness.": (
        "Test metrikleri tanımlayıcı nitelikte kanıt sunar; üretime hazır olunduğunun kanıtı değildir."
    ),
    "No probability calibration or threshold optimization was performed in this phase.": (
        "Bu aşamada olasılık kalibrasyonu veya karar eşiği optimizasyonu uygulanmamıştır."
    ),
}


def render_temporal_backtest_report(
    summary: dict[str, Any],
    candidate_comparison_df: pd.DataFrame,
) -> str:
    """Render a comprehensive Turkish Markdown report for the temporal backtest evaluation."""
    split_meta = summary["temporal_split_metadata"]
    refit = summary["final_refit"]
    test_m = summary["test_evaluation"]
    dummy_ref = test_m.get("dummy_prior_reference")
    delta_ref = test_m.get("delta_vs_dummy_prior")
    paths = summary["output_paths"]
    overlap = summary["overlap_verification"]

    candidate_rows: list[str] = []
    for _, r in candidate_comparison_df.iterrows():
        ref_tag = " *(referans — seçim dışı)*" if bool(r["is_reference_model"]) else ""
        candidate_rows.append(
            f"| {int(r['comparison_rank'])} | `{r['candidate_id']}`{ref_tag} | `{r['scenario']}` | "
            f"`{r['imbalance_method']}` | `{r['variant']}` | "
            f"{float(r['average_precision_mean']):.4f} ± {float(r['average_precision_std']):.4f} | "
            f"{float(r['roc_auc_mean']):.4f} ± {float(r['roc_auc_std']):.4f} | "
            f"{float(r['brier_score_mean']):.4f} ± {float(r['brier_score_std']):.4f} | "
            f"{float(r['log_loss_mean']):.4f} ± {float(r['log_loss_std']):.4f} |"
        )

    topk_rows: list[str] = []
    for key, _ in TOP_K_CAPACITIES:
        tk = test_m["top_k"][key]
        topk_rows.append(
            f"| Top-%{tk['capacity_pct']} | {tk['selected_count']:,} | {tk['cutoff_probability']:.4f} | "
            f"{tk['precision']:.4f} | {tk['recall']:.4f} | {tk['precision_lift']:.2f}x | "
            f"{tk['tp']} / {tk['fp']} |"
        )

    dummy_comparison_section: list[str] = []
    if dummy_ref is not None and delta_ref is not None:
        dummy_comparison_section = [
            "### Seçilen Model ile Eğitim Öncülü Dummy Referansı Karşılaştırması (Test Seti)",
            "",
            f"Dummy Prior referans modeli, her test gözlemi için sabit eğitim pozitif oranını (`{dummy_ref['train_positive_rate_probability']:.4f}`, yalnızca eğitim veri setinden hesaplanmıştır) tahmin eder. Model seçimine dahil edilmez; sabit olasılıklar tüm satırları eşit sıraladığı için Top-K karşılaştırması yapılmaz.",
            "",
            "| Metrik | Seçilen Model | Dummy Prior Referansı (Eğitim Oranı) | Fark (Model - Referans) |",
            "|---|---:|---:|---:|",
            f"| **Average Precision (AP)** | **{test_m['average_precision']:.4f}** | {dummy_ref['average_precision']:.4f} | {delta_ref['average_precision']:+.4f} |",
            f"| **ROC-AUC** | **{test_m['roc_auc']:.4f}** | {dummy_ref['roc_auc']:.4f} | {delta_ref['roc_auc']:+.4f} |",
            f"| Brier Score *(kalibre edilmemiş, düşük daha iyi)* | {test_m['brier_score_uncalibrated']:.4f} | {dummy_ref['brier_score_uncalibrated']:.4f} | {delta_ref['brier_score_uncalibrated']:+.4f} |",
            f"| Log Loss *(kalibre edilmemiş, düşük daha iyi)* | {test_m['log_loss_uncalibrated']:.4f} | {dummy_ref['log_loss_uncalibrated']:.4f} | {delta_ref['log_loss_uncalibrated']:+.4f} |",
            "",
        ]

    caveat_lines = [
        f"- {_METHODOLOGICAL_LIMITATION_TR_MAP.get(c, c)}"
        for c in summary["methodological_limitations"]
    ]

    lines = [
        "# B2B Churn Intelligence — Hesap-Ayrık Zamansal Geri Test (Account-Disjoint Temporal Backtest) Değerlendirme Raporu",
        "",
        "> [!WARNING]",
        "> **Metodolojik Çerçeve — Hesap-Ayrık Zamansal Geri Test (Bağımsız Dış Tutma Değildir)**:",
        "> Bu değerlendirme, hesap-ayrık bir zamansal geri testtir (account-disjoint temporal backtest); "
        "dokunulmamış bağımsız bir dış tutma (independent external holdout) değildir. "
        "2024 kohortu daha önceki rastgele çapraz doğrulama (random-CV), özellik eksiltme (ablation) ve model seçimi deneylerinde zaten kullanılmıştır. "
        "Test metrikleri tanımlayıcı kanıttır; üretime hazır olunduğunun kanıtı değildir.",
        "",
        "## 1. Veri Seti Parmak İzleri, Kohort Tarihleri ve Sıfır Çakışma Doğrulaması",
        "",
        "| Bölünme | Gözlem Tarihi ($T_0$) | Etiket Penceresi Bitişi (Dahil) | Beyan Edilen Kesim Tarihi | Satır | Pozitif | Pozitif Oran | SHA-256 Parmak İzi |",
        "|---|:---:|:---:|:---:|---:|---:|---:|---|",
        f"| Eğitim (Train) | `{split_meta['train_observation_date']}` | `{split_meta['train_window_end_date']}` | `{split_meta['dataset_cutoff_date']}` | {split_meta['train_rows']:,} | {split_meta['train_positives']:,} | %{split_meta['train_positive_rate_pct']:.2f} | `{split_meta['train_dataset_sha256']}` |",
        f"| Hesap-Ayrık Test | `{split_meta['test_observation_date']}` | `{split_meta['test_window_end_date']}` | `{split_meta['dataset_cutoff_date']}` | {split_meta['test_rows']:,} | {split_meta['test_positives']:,} | %{split_meta['test_positive_rate_pct']:.2f} | `{split_meta['test_dataset_sha256']}` |",
        "",
        f"- **Seçilen Hedef**: `{summary['target']}`",
        f"- **Hesap Çakışması (`account_id`)**: `{overlap['account_id_overlap_count']}` (0 olduğu doğrulandı; bölünme içi tekillik zorunlu tutuldu)",
        f"- **Abonelik Çakışması (`subscription_id`)**: `{overlap['subscription_id_overlap_count']}` (0 olduğu doğrulandı; bölünme içi tekillik zorunlu tutuldu)",
        "- **Yetkili Tarih Kaynağı**: Gözlem tarihleri ve etiket pencereleri yalnızca `temporal_split_summary.json` dosyasından alınmıştır (`feature_manifest.json` içindeki varsayılan 2024 tarihinden alınmamıştır).",
        "",
        "## 2. Yalnızca Eğitim Verisine Dayalı Model Karşılaştırması ve Seçim Sıralaması",
        "",
        f"- **Dış Çapraz Doğrulama (Outer CV) Stratejisi**: Yalnızca {split_meta['train_rows']:,} satırlık eğitim veri seti üzerinde oluşturulan `{summary['cv_strategy']}` (`n_splits={summary['n_splits']}`, `shuffle=True`, `random_state={summary['random_state']}`).",
        "- **Seçim Kuralı**: Birincil metrik = dış katman ortalama **Average Precision (AP)**; ilk eşitlik bozucu = daha yüksek dış katman ortalama **ROC-AUC**; ikinci eşitlik bozucu = daha düşük dış katman ortalama **Brier Score**; son deterministik eşitlik bozucu = artan `candidate_id` sırası. Referans modeller (`dummy_prior`) bağlam sunmak amacıyla gösterilir ve kazanan seçiminin dışında tutulur.",
        "- **Dağılım Notu**: Katman standart sapması (`± Std`), dış katmanlar arasındaki ampirik değişkenliği özetler; bir güven aralığı veya istatistiksel anlamlılık testi **değildir**.",
        "- **Test Etiketi Kullanım Politikası**: Test etiketleri modelleme öncesi girdi bütünlüğü doğrulaması (ikili/sınıf kontrolleri ve bölünme özeti doğrulaması) sırasında okunmuş ve yalnızca nihai test değerlendirmesinde bir kez kullanılmıştır; aday sıralaması, hiperparametre araması veya model eğitiminde hiçbir zaman kullanılmamıştır.",
        "",
        "| Karşılaştırma Sırası | Aday Kimliği (`candidate_id`) | Senaryo | Dengesizlik Yöntemi | Varyant | Dış AP (Ort. ± Std) | Dış ROC-AUC (Ort. ± Std) | Dış Brier (Ort. ± Std, kalibre edilmemiş) | Dış Log Loss (Ort. ± Std, kalibre edilmemiş) |",
        "|---:|---|---|---|---|---:|---:|---:|---:|",
        *candidate_rows,
        "",
        f"- **Seçilen Aday**: `{refit['candidate_id']}` (`{refit['label']}`)",
        "",
        "## 3. Tüm Eğitim Veri Seti Üzerinde Nihai Yeniden Eğitim (Refit)",
        "",
        f"- **Aday**: `{refit['candidate_id']}` (`model={refit['model']}`, `scenario={refit['scenario']}`, `imbalance_method={refit['imbalance_method']}`, `variant={refit['variant']}`)",
        f"- **Kullanılan Eğitim Örnekleri**: {refit['n_train_samples']:,} satır ({refit['n_train_positive']:,} pozitif)",
        f"- **Seçilen Özellikler ({len(refit['selected_features'])})**: " + ", ".join(f"`{c}`" for c in refit["selected_features"]),
        f"- **Seçilen Hiperparametreler**: `{json.dumps(refit['selected_hyperparameters'], sort_keys=True)}`",
        f"- **Tam Eğitim Grid Search En İyi CV AP**: `{refit['full_train_grid_search_best_cv_ap']}`" if refit["full_train_grid_search_best_cv_ap"] is not None else "- **Tam Eğitim Grid Search En İyi CV AP**: `Uygulanmadı (sabit baseline konfigürasyonu)`",
        "- **Olasılık Kalibrasyonu / Eşik Optimizasyonu**: Bu aşamada uygulanmamıştır (`calibrated=False`, `threshold_optimized=False`).",
        "- **Model Artifact Politikası**: Herhangi bir üretim veya prototip `.joblib` model artifact'ı kaydedilmemiş veya üzerine yazılmamıştır.",
        "",
        "## 4. Nihai Hesap-Ayrık Test Değerlendirmesi",
        "",
        f"{test_m['n_samples']:,} satırlık hesap-ayrık test veri seti üzerinde tek seferde değerlendirilmiştir ({test_m['n_positive']:,} pozitif, %{test_m['positive_rate_pct']:.2f} pozitif oranı):",
        "",
        "### Olasılık ve Sabit Eşik Metrikleri",
        "",
        "| Metrik | Değer | Notlar |",
        "|---|---:|---|",
        f"| **Average Precision (AP)** | **{test_m['average_precision']:.4f}** | Birincil sıralama metriği |",
        f"| **ROC-AUC** | **{test_m['roc_auc']:.4f}** | Ayrıştırma metriği |",
        f"| Brier Score *(kalibre edilmemiş)* | {test_m['brier_score_uncalibrated']:.4f} | Kalibre edilmemiş olasılıklar üzerinden hesaplandı |",
        f"| Log Loss *(kalibre edilmemiş)* | {test_m['log_loss_uncalibrated']:.4f} | Kalibre edilmemiş olasılıklar üzerinden hesaplandı |",
        f"| Precision (@ 0.5) | {test_m['precision_at_0_5']:.4f} | Optimize edilmemiş sabit eşik = 0.5 |",
        f"| Recall (@ 0.5) | {test_m['recall_at_0_5']:.4f} | Optimize edilmemiş sabit eşik = 0.5 |",
        f"| F1 (@ 0.5) | {test_m['f1_at_0_5']:.4f} | Optimize edilmemiş sabit eşik = 0.5 |",
        "",
        *dummy_comparison_section,
        "### Top-K Kapasite Metrikleri (Seçilen Model, Etiketten Bağımsız Sıralama)",
        "",
        "| Kapasite Dilimi | Seçilen Hesap Sayısı | Kesim Olasılığı | Precision | Recall | Precision Lift | TP / FP |",
        "|---|---:|---:|---:|---:|---:|:---:|",
        *topk_rows,
        "",
        "## 5. Metodolojik Sınırlamalar",
        "",
        *caveat_lines,
        "",
        "## 6. Üretilen Çıktılar",
        "",
        f"- **Eğitim CV Aday Karşılaştırma CSV**: `{paths['training_cv_candidate_comparison_csv']}`",
        f"- **Eğitim CV Katman Metrikleri CSV**: `{paths['training_cv_fold_metrics_csv']}`",
        f"- **Eğitim OOF Tahminleri CSV**: `{paths['training_oof_predictions_csv']}`",
        f"- **İç İçe (Nested) HPO Arama Sonuçları CSV**: `{paths['nested_hpo_search_results_csv']}`",
        f"- **İç İçe (Nested) HPO Katman Metrikleri CSV**: `{paths['nested_hpo_fold_metrics_csv']}`",
        f"- **İç İçe (Nested) HPO Eşleştirilmiş Farklar CSV**: `{paths['nested_hpo_paired_differences_csv']}`",
        f"- **Test Tahminleri CSV**: `{paths['test_predictions_csv']}`",
        f"- **Özet JSON**: `{paths['summary_json']}`",
        f"- **Markdown Raporu**: `{paths['report_md']}`",
        "",
    ]
    return "\n".join(lines)


def run_temporal_backtest(
    config: TemporalBacktestConfig | None = None,
    registry: ModelRegistry | None = None,
    write_outputs: bool = True,
) -> dict[str, Any]:
    """
    Execute the complete reproducible account-disjoint temporal backtest pipeline:
      1. Validate inputs, identifiers, & fingerprints.
      2. Run training-only CV candidate comparison and deterministic selection.
      3. Refit the selected candidate on the complete training dataset.
      4. Perform one final evaluation on the account-disjoint test dataset alongside
         a train-prior Dummy reference benchmark.
      5. Persist CSV, JSON, and Markdown outputs (when `write_outputs=True`).
    """
    cfg = config or TemporalBacktestConfig()

    # Step 1: Input integrity checks
    validated = load_and_validate_inputs(cfg)
    split_summary = validated.split_summary
    schema = validated.feature_schema

    # Step 2: Training-only model comparison & selection (test_df NOT passed)
    cv_output = evaluate_training_candidates(
        train_df=validated.train_df,
        schema=schema,
        target=cfg.target,
        n_splits=cfg.n_splits,
        random_state=cfg.random_state,
        decision_threshold=cfg.decision_threshold,
        registry=registry,
    )
    ranked_df: pd.DataFrame = cv_output["candidate_comparison_df"]
    fold_metrics_df: pd.DataFrame = cv_output["fold_metrics_df"]
    oof_predictions_df: pd.DataFrame = cv_output["oof_predictions_df"]
    nested_hpo_search_df: pd.DataFrame = cv_output.get("nested_hpo_search_results_df", pd.DataFrame())
    nested_hpo_fold_df: pd.DataFrame = cv_output.get("nested_hpo_fold_metrics_df", pd.DataFrame())
    nested_hpo_paired_df: pd.DataFrame = cv_output.get("nested_hpo_paired_differences_df", pd.DataFrame())
    selected_candidate: CandidateSpec = cv_output["selected_candidate"]

    # Step 3: Final refit on complete training dataset (test_df NOT passed)
    refit_output = build_and_fit_final_estimator(
        selected_candidate=selected_candidate,
        train_df=validated.train_df,
        schema=schema,
        target=cfg.target,
        n_splits=cfg.n_splits,
        random_state=cfg.random_state,
        registry=registry,
    )
    fitted_estimator = refit_output["fitted_estimator"]
    refit_details = refit_output["refit_details"]

    # Step 4: One final evaluation on the account-disjoint test dataset + train-prior Dummy reference
    test_output = evaluate_on_test_dataset(
        fitted_estimator=fitted_estimator,
        selected_candidate=selected_candidate,
        test_df=validated.test_df,
        schema=schema,
        target=cfg.target,
        decision_threshold=cfg.decision_threshold,
    )
    test_metrics = test_output["test_metrics"]
    test_predictions_df: pd.DataFrame = test_output["test_predictions_df"]

    dummy_prior_ref = compute_dummy_prior_test_reference(
        y_train=validated.train_df[cfg.target],
        y_test=validated.test_df[cfg.target],
    )
    test_metrics["dummy_prior_reference"] = dummy_prior_ref
    test_metrics["delta_vs_dummy_prior"] = {
        "average_precision": float(test_metrics["average_precision"] - dummy_prior_ref["average_precision"]),
        "roc_auc": float(test_metrics["roc_auc"] - dummy_prior_ref["roc_auc"]),
        "brier_score_uncalibrated": float(
            test_metrics["brier_score_uncalibrated"] - dummy_prior_ref["brier_score_uncalibrated"]
        ),
        "log_loss_uncalibrated": float(
            test_metrics["log_loss_uncalibrated"] - dummy_prior_ref["log_loss_uncalibrated"]
        ),
    }

    # Authoritative cohort dates and class distributions
    train_class_dist = compute_class_distribution(validated.train_df[cfg.target])
    test_class_dist = compute_class_distribution(validated.test_df[cfg.target])

    prediction_horizons = split_summary.get("prediction_horizons", {})
    horizon_key = cfg.target.replace("target_churn_", "")
    horizon_meta = prediction_horizons.get(horizon_key, {})
    train_window_end = horizon_meta.get("train_window_end_date", split_summary.get("train_window_end_date"))
    test_window_end = horizon_meta.get("test_window_end_date", split_summary.get("test_window_end_date"))

    # Output paths
    comparison_csv_path = cfg.output_data_dir / "training_cv_candidate_comparison.csv"
    fold_metrics_csv_path = cfg.output_data_dir / "training_cv_fold_metrics.csv"
    oof_csv_path = cfg.output_data_dir / "training_oof_predictions.csv"
    nested_search_csv_path = cfg.output_data_dir / "nested_hpo_search_results.csv"
    nested_fold_csv_path = cfg.output_data_dir / "nested_hpo_fold_metrics.csv"
    nested_paired_csv_path = cfg.output_data_dir / "nested_hpo_paired_differences.csv"
    test_preds_csv_path = cfg.output_data_dir / "test_predictions.csv"
    summary_json_path = cfg.output_reports_dir / "temporal_backtest_summary.json"
    report_md_path = cfg.output_reports_dir / "temporal_backtest_report.md"

    output_paths = {
        "train_dataset_csv": to_relative_path(cfg.train_dataset_path),
        "test_dataset_csv": to_relative_path(cfg.test_dataset_path),
        "split_summary_json": to_relative_path(cfg.split_summary_path),
        "feature_manifest_json": to_relative_path(cfg.manifest_path),
        "training_cv_candidate_comparison_csv": to_relative_path(comparison_csv_path),
        "training_cv_fold_metrics_csv": to_relative_path(fold_metrics_csv_path),
        "training_oof_predictions_csv": to_relative_path(oof_csv_path),
        "nested_hpo_search_results_csv": to_relative_path(nested_search_csv_path),
        "nested_hpo_fold_metrics_csv": to_relative_path(nested_fold_csv_path),
        "nested_hpo_paired_differences_csv": to_relative_path(nested_paired_csv_path),
        "test_predictions_csv": to_relative_path(test_preds_csv_path),
        "summary_json": to_relative_path(summary_json_path),
        "report_md": to_relative_path(report_md_path),
    }

    selected_row = ranked_df[ranked_df["candidate_id"] == selected_candidate.candidate_id].iloc[0].to_dict()
    summary: dict[str, Any] = {
        "evaluation_type": "account_disjoint_temporal_backtest_evaluation",
        "is_independent_external_holdout": False,
        "target": cfg.target,
        "cv_strategy": "StratifiedKFold",
        "n_splits": cfg.n_splits,
        "random_state": cfg.random_state,
        "decision_threshold": cfg.decision_threshold,
        "selection_criteria": {
            "primary_metric": "average_precision_mean (higher is better)",
            "first_tie_breaker": "roc_auc_mean (higher is better)",
            "second_tie_breaker": "brier_score_mean (lower is better)",
            "final_tie_breaker": "candidate_id (ascending)",
            "reference_models_excluded_from_selection": True,
            "fold_std_note": (
                "Fold standard deviation describes empirical dispersion across outer CV folds; "
                "it is not a confidence interval or statistical significance test."
            ),
        },
        "temporal_split_metadata": {
            "train_observation_date": split_summary["train_observation_date"],
            "test_observation_date": split_summary["test_observation_date"],
            "train_window_end_date": train_window_end,
            "test_window_end_date": test_window_end,
            "dataset_cutoff_date": split_summary["dataset_cutoff_date"],
            "train_rows": train_class_dist["n_samples"],
            "train_positives": train_class_dist["n_positive"],
            "train_negatives": train_class_dist["n_negative"],
            "train_positive_rate_pct": train_class_dist["positive_rate_pct"],
            "test_rows": test_class_dist["n_samples"],
            "test_positives": test_class_dist["n_positive"],
            "test_negatives": test_class_dist["n_negative"],
            "test_positive_rate_pct": test_class_dist["positive_rate_pct"],
            "train_dataset_sha256": validated.train_sha256,
            "test_dataset_sha256": validated.test_sha256,
        },
        "overlap_verification": {
            "account_id_overlap_count": validated.account_overlap_count,
            "subscription_id_overlap_count": validated.subscription_overlap_count,
        },
        "outer_fold_distributions": cv_output["outer_fold_distributions"],
        "selected_candidate": {
            "candidate_id": selected_candidate.candidate_id,
            "label": selected_candidate.label,
            "model": selected_candidate.model_name,
            "scenario": selected_candidate.scenario,
            "imbalance_method": selected_candidate.imbalance_method,
            "variant": selected_candidate.variant,
            "is_reference_model": selected_candidate.is_reference_model,
            "outer_cv_average_precision_mean": float(selected_row["average_precision_mean"]),
            "outer_cv_average_precision_std": float(selected_row["average_precision_std"]),
            "outer_cv_roc_auc_mean": float(selected_row["roc_auc_mean"]),
            "outer_cv_roc_auc_std": float(selected_row["roc_auc_std"]),
            "outer_cv_brier_score_mean": float(selected_row["brier_score_mean"]),
            "outer_cv_brier_score_std": float(selected_row["brier_score_std"]),
            "outer_cv_log_loss_mean": float(selected_row["log_loss_mean"]),
            "outer_cv_log_loss_std": float(selected_row["log_loss_std"]),
        },
        "candidate_ranking": ranked_df.to_dict(orient="records"),
        "final_refit": refit_details,
        "test_evaluation": test_metrics,
        "methodological_limitations": list(EVALUATION_METHODOLOGY_CAVEATS),
        "output_paths": output_paths,
    }

    report_md = render_temporal_backtest_report(summary, ranked_df)

    if write_outputs:
        cfg.output_data_dir.mkdir(parents=True, exist_ok=True)
        cfg.output_reports_dir.mkdir(parents=True, exist_ok=True)
        ranked_df.to_csv(comparison_csv_path, index=False)
        fold_metrics_df.to_csv(fold_metrics_csv_path, index=False)
        oof_predictions_df.to_csv(oof_csv_path, index=False)
        nested_hpo_search_df.to_csv(nested_search_csv_path, index=False)
        nested_hpo_fold_df.to_csv(nested_fold_csv_path, index=False)
        nested_hpo_paired_df.to_csv(nested_paired_csv_path, index=False)
        test_predictions_df.to_csv(test_preds_csv_path, index=False)
        with open(summary_json_path, "w", encoding="utf-8") as f:
            json.dump(summary, f, indent=2, ensure_ascii=False)
        with open(report_md_path, "w", encoding="utf-8") as f:
            f.write(report_md)
        logger.info(
            "Saved temporal backtest evaluation artifacts under %s and %s",
            to_relative_path(cfg.output_data_dir),
            to_relative_path(cfg.output_reports_dir),
        )

    return {
        "summary": summary,
        "report_markdown": report_md,
        "candidate_comparison_df": ranked_df,
        "fold_metrics_df": fold_metrics_df,
        "oof_predictions_df": oof_predictions_df,
        "nested_hpo_search_results_df": nested_hpo_search_df,
        "nested_hpo_fold_metrics_df": nested_hpo_fold_df,
        "nested_hpo_paired_differences_df": nested_hpo_paired_df,
        "test_predictions_df": test_predictions_df,
    }


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    """Parse CLI arguments for the temporal backtest evaluation pipeline."""
    parser = argparse.ArgumentParser(
        description=(
            "Run the reproducible account-disjoint temporal backtest evaluation "
            "with training-only model selection and a single final test evaluation."
        )
    )
    parser.add_argument(
        "--train-dataset",
        type=Path,
        default=DEFAULT_TRAIN_DATASET_PATH,
        help="Path to temporal training dataset CSV.",
    )
    parser.add_argument(
        "--test-dataset",
        type=Path,
        default=DEFAULT_TEST_DATASET_PATH,
        help="Path to account-disjoint temporal test dataset CSV.",
    )
    parser.add_argument(
        "--split-summary",
        type=Path,
        default=DEFAULT_SPLIT_SUMMARY_PATH,
        help="Path to temporal_split_summary.json.",
    )
    parser.add_argument(
        "--manifest",
        type=Path,
        default=DEFAULT_MANIFEST_PATH,
        help="Path to feature_manifest.json.",
    )
    parser.add_argument(
        "--output-data-dir",
        type=Path,
        default=DEFAULT_EVALUATION_DATA_DIR,
        help="Directory for generated evaluation CSV outputs.",
    )
    parser.add_argument(
        "--output-reports-dir",
        type=Path,
        default=DEFAULT_EVALUATION_REPORTS_DIR,
        help="Directory for temporal_backtest_summary.json and temporal_backtest_report.md.",
    )
    parser.add_argument(
        "--target",
        type=str,
        default=PRIMARY_TARGET,
        help="Target column to evaluate (default: target_churn_365d).",
    )
    parser.add_argument(
        "--n-splits",
        type=int,
        default=DEFAULT_CV_SPLITS,
        help="Number of stratified CV folds (default: 5).",
    )
    parser.add_argument(
        "--random-state",
        type=int,
        default=RANDOM_STATE,
        help="Random seed for deterministic CV and models (default: 42).",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> dict[str, Any]:
    """CLI entrypoint for the temporal backtest evaluation pipeline."""
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s [%(levelname)s] %(message)s",
        datefmt="%Y-%m-%d %H:%M:%S",
    )
    args = parse_args(argv)
    config = TemporalBacktestConfig(
        train_dataset_path=args.train_dataset,
        test_dataset_path=args.test_dataset,
        split_summary_path=args.split_summary,
        manifest_path=args.manifest,
        output_data_dir=args.output_data_dir,
        output_reports_dir=args.output_reports_dir,
        target=args.target,
        n_splits=args.n_splits,
        random_state=args.random_state,
    )
    result = run_temporal_backtest(config=config, write_outputs=True)
    s = result["summary"]
    sel = s["selected_candidate"]
    tm = s["test_evaluation"]

    print("\n" + "=" * 76)
    print("ACCOUNT-DISJOINT TEMPORAL BACKTEST EVALUATION COMPLETE")
    print(f"Target               : {s['target']}")
    print(f"Train Snapshot (T0)  : {s['temporal_split_metadata']['train_observation_date']} "
          f"({s['temporal_split_metadata']['train_rows']:,} rows)")
    print(f"Test Snapshot  (T0)  : {s['temporal_split_metadata']['test_observation_date']} "
          f"({s['temporal_split_metadata']['test_rows']:,} rows)")
    print(f"Selected Candidate   : {sel['candidate_id']} "
          f"(Outer CV AP={sel['outer_cv_average_precision_mean']:.4f} ± {sel['outer_cv_average_precision_std']:.4f})")
    print(f"Final Test Metrics   : AP={tm['average_precision']:.4f} | ROC-AUC={tm['roc_auc']:.4f} | "
          f"Brier(uncal)={tm['brier_score_uncalibrated']:.4f} | LogLoss(uncal)={tm['log_loss_uncalibrated']:.4f}")
    print(f"Fixed Threshold 0.5  : Precision={tm['precision_at_0_5']:.4f} | "
          f"Recall={tm['recall_at_0_5']:.4f} | F1={tm['f1_at_0_5']:.4f}")
    print(f"Summary JSON         : {s['output_paths']['summary_json']}")
    print(f"Markdown Report      : {s['output_paths']['report_md']}")
    print("=" * 76 + "\n")

    return s


if __name__ == "__main__":
    main()
