"""
Unit & Integration Tests for Final Prototype Model Builder & Inference Contract.

Verifies:
1. Estimator is constructed with `balanced_gb_region_excluded` + `sigmoid` calibration,
   `CalibratedClassifierCV(ensemble=False)`, 5-fold `StratifiedKFold(shuffle=True, random_state=42)`,
   `BalancedSampleWeightClassifier`, and `GradientBoostingClassifier(n_estimators=100,
   learning_rate=0.1, max_depth=3, min_samples_leaf=1, random_state=42)`.
2. Manifest feature list for `region_excluded` resolves to the exact 6 expected features.
3. Artifact can be trained on small synthetic data (with `verify_expected_fingerprints=False`),
   saved via joblib, and reloaded.
4. Fingerprint verification raises `ValueError` when enabled on non-canonical data.
5. `predict` and `predict_proba` (single & batch, plus reordered input columns) produce
   valid, finite probabilities in `[0.0, 1.0]` with `model_version`.
6. Missing features, forbidden columns (`subscription_id`, `account_id`, targets), and
   unexpected columns raise `ValueError`.
7. Generated `model_metadata.json` contains all required fields with accurate values
   and historical prototype warnings.
8. Source modeling dataset and `feature_manifest.json` remain byte-identical.
"""

from __future__ import annotations

import hashlib
import json
from pathlib import Path

import joblib
import numpy as np
import pandas as pd
import pytest
from sklearn.calibration import CalibratedClassifierCV
from sklearn.ensemble import GradientBoostingClassifier
from sklearn.model_selection import StratifiedKFold
from sklearn.pipeline import Pipeline

from ml.src.models.build_final_model import (
    FINAL_CALIBRATION_METHOD,
    FINAL_CONFIG_KEY,
    build_final_model,
    get_final_model_config,
)
from ml.src.models.experiment_config import (
    DEFAULT_DATASET_PATH,
    DEFAULT_MANIFEST_PATH,
    PRIMARY_TARGET,
    SCENARIO_REGION_EXCLUDED,
    load_feature_schema,
    resolve_scenario_features,
)
from ml.src.models.inference import (
    DEFAULT_MODEL_VERSION,
    EXPECTED_INPUT_FEATURES,
    FinalChurnPredictor,
    validate_probabilities,
)
from ml.src.models.probability_calibration_experiment import (
    BalancedSampleWeightClassifier,
    build_calibration_estimator,
)
from ml.src.models.train import compute_dataset_fingerprint
from ml.tests.test_class_imbalance_experiment import make_imbalanced_synthetic_df


def test_manifest_resolves_exact_region_excluded_features() -> None:
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    selected, categorical, numeric = resolve_scenario_features(
        SCENARIO_REGION_EXCLUDED, schema
    )
    assert tuple(selected) == EXPECTED_INPUT_FEATURES
    assert categorical == ["segment", "acquisition_channel", "plan_name"]
    assert numeric == [
        "account_age_days_at_t0",
        "subscription_tenure_days_at_t0",
        "subscription_start_month",
    ]


def test_estimator_built_with_expected_configuration() -> None:
    schema = load_feature_schema(DEFAULT_MANIFEST_PATH)
    _, categorical, numeric = resolve_scenario_features(SCENARIO_REGION_EXCLUDED, schema)
    cfg = get_final_model_config(FINAL_CONFIG_KEY)

    estimator = build_calibration_estimator(
        config=cfg,
        calibration_method=FINAL_CALIBRATION_METHOD,
        categorical_features=categorical,
        numeric_features=numeric,
        n_splits=5,
        shuffle=True,
        random_state=42,
    )

    assert isinstance(estimator, CalibratedClassifierCV)
    assert estimator.method == "sigmoid"
    assert estimator.ensemble is False
    assert estimator.n_jobs == 1
    assert isinstance(estimator.cv, StratifiedKFold)
    assert estimator.cv.n_splits == 5
    assert estimator.cv.shuffle is True
    assert estimator.cv.random_state == 42

    assert isinstance(estimator.estimator, BalancedSampleWeightClassifier)
    inner_pipe = estimator.estimator.estimator
    assert isinstance(inner_pipe, Pipeline)
    clf = inner_pipe.named_steps["classifier"]
    assert isinstance(clf, GradientBoostingClassifier)
    assert clf.n_estimators == 100
    assert clf.learning_rate == 0.1
    assert clf.max_depth == 3
    assert clf.min_samples_leaf == 1
    assert clf.random_state == 42


def test_fingerprint_verification_rejects_synthetic_data_when_enabled(
    tmp_path: Path,
) -> None:
    synthetic_csv = tmp_path / "synthetic.csv"
    make_imbalanced_synthetic_df(n_rows=100, seed=7).to_csv(synthetic_csv, index=False)

    with pytest.raises(ValueError, match="Dataset fingerprint mismatch"):
        build_final_model(
            dataset_path=synthetic_csv,
            manifest_path=DEFAULT_MANIFEST_PATH,
            artifact_path=tmp_path / "model.joblib",
            metadata_path=tmp_path / "model_metadata.json",
            model_card_path=tmp_path / "model_card.md",
            verify_expected_fingerprints=True,
        )


def test_build_save_reload_and_inference_contract_with_synthetic_data(
    tmp_path: Path,
) -> None:
    dataset_fp_before = (
        compute_dataset_fingerprint(DEFAULT_DATASET_PATH)
        if DEFAULT_DATASET_PATH.exists()
        else None
    )
    manifest_fp_before = compute_dataset_fingerprint(DEFAULT_MANIFEST_PATH)

    synthetic_df = make_imbalanced_synthetic_df(n_rows=120, seed=42)
    synthetic_csv = tmp_path / "synthetic_modeling.csv"
    synthetic_df.to_csv(synthetic_csv, index=False)

    artifact_path = tmp_path / "artifacts" / "final_model.joblib"
    metadata_path = tmp_path / "reports" / "model_metadata.json"
    model_card_path = tmp_path / "reports" / "model_card.md"

    metadata = build_final_model(
        dataset_path=synthetic_csv,
        manifest_path=DEFAULT_MANIFEST_PATH,
        artifact_path=artifact_path,
        metadata_path=metadata_path,
        model_card_path=model_card_path,
        n_splits=3,
        verify_expected_fingerprints=False,
    )

    assert artifact_path.exists()
    assert metadata_path.exists()
    assert model_card_path.exists()

    # Verify metadata schema and values
    loaded_meta = json.loads(metadata_path.read_text(encoding="utf-8"))
    assert loaded_meta == metadata
    assert loaded_meta["model_version"] == DEFAULT_MODEL_VERSION
    assert loaded_meta["model_name"] == "gradient_boosting"
    assert loaded_meta["configuration_key"] == "balanced_gb_region_excluded"
    assert loaded_meta["target"] == PRIMARY_TARGET
    assert loaded_meta["calibration_method"] == "sigmoid"
    assert loaded_meta["model_parameters"] == {
        "n_estimators": 100,
        "learning_rate": 0.1,
        "max_depth": 3,
        "min_samples_leaf": 1,
        "random_state": 42,
    }
    assert loaded_meta["selected_features"] == list(EXPECTED_INPUT_FEATURES)
    assert loaded_meta["feature_types"] == {
        "segment": "categorical",
        "acquisition_channel": "categorical",
        "account_age_days_at_t0": "numeric",
        "subscription_tenure_days_at_t0": "numeric",
        "subscription_start_month": "numeric",
        "plan_name": "categorical",
    }
    assert loaded_meta["manifest_version"] == "1.1.0"
    assert loaded_meta["observation_date"] == "2024-12-31"
    assert loaded_meta["dataset_cutoff_date"] == "2025-12-31"
    assert loaded_meta["dataset_fingerprint"] == compute_dataset_fingerprint(synthetic_csv)
    assert loaded_meta["training_row_count"] == 120
    assert loaded_meta["training_positive_count"] == int(synthetic_df[PRIMARY_TARGET].sum())
    assert loaded_meta["cv_configuration"]["strategy"] == "StratifiedKFold"
    assert loaded_meta["cv_configuration"]["n_splits"] == 3
    assert "3-fold" in loaded_meta["cv_configuration"]["calibration_mechanism"]
    assert "5-fold" not in loaded_meta["cv_configuration"]["calibration_mechanism"]
    assert loaded_meta["cv_configuration"]["shuffle"] is True
    assert loaded_meta["cv_configuration"]["ensemble"] is False
    assert loaded_meta["random_state"] == 42
    assert set(loaded_meta["runtime_versions"].keys()) == {
        "python",
        "scikit_learn",
        "joblib",
    }
    assert loaded_meta["validation_status"] == "prototype_historical_demo_candidate"
    assert "2024-12-31" in loaded_meta["prototype_notice"]
    assert "2025-12-31" in loaded_meta["prototype_notice"]

    # Reload via joblib & FinalChurnPredictor
    raw_loaded = joblib.load(artifact_path)
    expected_digest = hashlib.sha256(artifact_path.read_bytes()).hexdigest()
    predictor = FinalChurnPredictor.from_artifact(
        artifact_path=artifact_path,
        metadata_path=metadata_path,
    )
    assert predictor.artifact_sha256 == expected_digest
    assert len(predictor.artifact_sha256) == 64

    # Prepare inference input (strictly the 6 expected features, reversed column order to test alignment)
    inference_df = synthetic_df[list(reversed(EXPECTED_INPUT_FEATURES))].head(5).copy()
    raw_preds = raw_loaded.predict(synthetic_df[list(EXPECTED_INPUT_FEATURES)].head(5))
    assert set(np.unique(raw_preds)).issubset({0, 1})

    probs = predictor.predict_proba(inference_df)
    assert probs.shape == (5,)
    assert np.all(np.isfinite(probs))
    assert np.all((probs >= 0.0) & (probs <= 1.0))

    # Single-record prediction contract
    single_record = inference_df.iloc[0].to_dict()
    single_result = predictor.predict_single(single_record)
    assert single_result.model_version == DEFAULT_MODEL_VERSION
    assert np.isclose(single_result.churn_probability, probs[0])
    assert 0.0 <= single_result.churn_probability <= 1.0

    # Batch prediction contract
    batch_result = predictor.predict_batch(inference_df)
    assert batch_result.model_version == DEFAULT_MODEL_VERSION
    assert len(batch_result.probabilities) == 5
    np.testing.assert_allclose(batch_result.probabilities, probs)

    # Error handling: missing feature
    missing_df = inference_df.drop(columns=["plan_name"])
    with pytest.raises(ValueError, match="missing required feature columns"):
        predictor.predict_proba(missing_df)

    # Error handling: forbidden identifier or target columns
    for forbidden_col in ("subscription_id", "account_id", PRIMARY_TARGET):
        forbidden_df = inference_df.copy()
        forbidden_df[forbidden_col] = "forbidden_val"
        with pytest.raises(ValueError, match="identifier or target columns"):
            predictor.predict_proba(forbidden_df)

    # Error handling: unexpected extra feature
    extra_df = inference_df.copy()
    extra_df["region"] = "EMEA"
    with pytest.raises(ValueError, match="unexpected columns"):
        predictor.predict_proba(extra_df)

    # Source dataset and manifest must remain byte-identical
    assert compute_dataset_fingerprint(DEFAULT_MANIFEST_PATH) == manifest_fp_before
    if dataset_fp_before is not None:
        assert compute_dataset_fingerprint(DEFAULT_DATASET_PATH) == dataset_fp_before


def test_validate_probabilities_rejects_invalid_values() -> None:
    with pytest.raises(ValueError, match="non-finite"):
        validate_probabilities(np.array([0.2, np.nan]))
    with pytest.raises(ValueError, match="within \\[0.0, 1.0\\]"):
        validate_probabilities(np.array([0.2, 1.05]))
    with pytest.raises(ValueError, match="within \\[0.0, 1.0\\]"):
        validate_probabilities(np.array([-0.01, 0.5]))


@pytest.mark.parametrize(
    "bad_digest",
    [
        "",
        "   ",
        "a" * 63,
        "a" * 65,
        "A" * 64,
        "g" * 64,
        "0123456789abcdef" * 3 + "0123456789abcdeZ",
    ],
)
def test_final_churn_predictor_rejects_invalid_artifact_sha256(bad_digest: str) -> None:
    with pytest.raises(ValueError, match="artifact_sha256"):
        FinalChurnPredictor(estimator=object(), artifact_sha256=bad_digest)


def test_from_artifact_rejects_missing_and_empty_artifact(tmp_path: Path) -> None:
    missing_path = tmp_path / "missing.joblib"
    with pytest.raises(FileNotFoundError, match="Model artifact not found"):
        FinalChurnPredictor.from_artifact(artifact_path=missing_path)

    empty_path = tmp_path / "empty.joblib"
    empty_path.write_bytes(b"")
    with pytest.raises(ValueError, match="Model artifact file is empty"):
        FinalChurnPredictor.from_artifact(artifact_path=empty_path)
