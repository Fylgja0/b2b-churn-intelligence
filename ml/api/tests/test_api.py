"""Unit and API contract tests for the FastAPI ML inference service.

These tests do not depend on the local `.joblib` model artifact on disk.
"""

from __future__ import annotations

import logging
import math
from pathlib import Path
from typing import Any

import numpy as np
import pytest
from fastapi.testclient import TestClient

from ml.api.dependencies import (
    GENERIC_MODEL_LOAD_ERROR,
    GENERIC_MODEL_UNAVAILABLE_DETAIL,
    ModelServiceState,
)
from ml.api.main import GENERIC_INFERENCE_ERROR_DETAIL, create_app
from ml.api.schemas import MAX_BATCH_SIZE, MAX_CATEGORICAL_LENGTH
from ml.src.models.inference import (
    EXPECTED_INPUT_FEATURES,
    FinalChurnPredictor,
)


def _valid_record() -> dict[str, Any]:
    return {
        "segment": "enterprise",
        "acquisition_channel": "referral",
        "account_age_days_at_t0": 730,
        "subscription_tenure_days_at_t0": 450,
        "subscription_start_month": 3,
        "plan_name": "Growth",
    }


class _FakeEstimator:
    """Minimal scikit-learn-like estimator for testing FinalChurnPredictor."""

    def __init__(self, probs: np.ndarray | None = None) -> None:
        self._probs = probs
        self.received_columns: list[list[str]] = []

    def predict_proba(self, X: Any) -> np.ndarray:
        self.received_columns.append(list(X.columns))
        if self._probs is not None:
            return self._probs
        n = len(X)
        pos = np.linspace(0.15, 0.85, num=n) if n > 1 else np.array([0.234567])
        return np.column_stack([1.0 - pos, pos])


TEST_ARTIFACT_SHA256 = "a" * 64


def _build_test_client(
    estimator: _FakeEstimator | None = None,
    model_version: str = "1.0.0-prototype",
    artifact_sha256: str = TEST_ARTIFACT_SHA256,
) -> tuple[TestClient, _FakeEstimator]:
    fake_estimator = estimator or _FakeEstimator()
    predictor = FinalChurnPredictor(
        estimator=fake_estimator,
        artifact_sha256=artifact_sha256,
        model_version=model_version,
    )
    app = create_app()
    app.state.model_state = ModelServiceState(
        predictor=predictor,
        model_loaded=True,
        model_version=model_version,
        target="target_churn_365d",
        error=None,
    )
    return TestClient(app), fake_estimator


def test_health_endpoint_success() -> None:
    client, _ = _build_test_client()
    response = client.get("/health")

    assert response.status_code == 200
    body = response.json()
    assert body == {
        "status": "ok",
        "model_loaded": True,
        "model_version": "1.0.0-prototype",
        "target": "target_churn_365d",
        "error": None,
    }


def test_predict_single_record() -> None:
    client, fake_estimator = _build_test_client()
    response = client.post("/v1/predict", json={"records": [_valid_record()]})

    assert response.status_code == 200
    body = response.json()
    assert body["model_version"] == "1.0.0-prototype"
    assert body["artifact_sha256"] == TEST_ARTIFACT_SHA256
    assert len(body["predictions"]) == 1
    assert "artifact_sha256" not in body["predictions"][0]
    assert math.isclose(body["predictions"][0]["churn_probability"], 0.234567, rel_tol=1e-6)
    assert fake_estimator.received_columns == [list(EXPECTED_INPUT_FEATURES)]


def test_predict_batch_multiple_records() -> None:
    custom_digest = "0123456789abcdef" * 4
    client, fake_estimator = _build_test_client(artifact_sha256=custom_digest)
    second_record = {
        "plan_name": "Scale",
        "subscription_start_month": 11,
        "subscription_tenure_days_at_t0": 120,
        "account_age_days_at_t0": 200,
        "acquisition_channel": "organic",
        "segment": "SMB",
    }
    response = client.post("/v1/predict", json={"records": [_valid_record(), second_record]})

    assert response.status_code == 200
    body = response.json()
    assert body["model_version"] == "1.0.0-prototype"
    assert body["artifact_sha256"] == custom_digest
    assert len(body["predictions"]) == 2
    assert all("artifact_sha256" not in item for item in body["predictions"])
    assert [p["churn_probability"] for p in body["predictions"]] == [0.15, 0.85]
    # Feature ordering must strictly match EXPECTED_INPUT_FEATURES even when input JSON keys are reordered
    assert fake_estimator.received_columns == [list(EXPECTED_INPUT_FEATURES)]


@pytest.mark.parametrize("missing_field", list(EXPECTED_INPUT_FEATURES))
def test_missing_feature_rejected(missing_field: str) -> None:
    client, _ = _build_test_client()
    record = _valid_record()
    del record[missing_field]

    response = client.post("/v1/predict", json={"records": [record]})
    assert response.status_code == 422


def test_extra_feature_rejected() -> None:
    client, _ = _build_test_client()
    record = _valid_record()
    record["region"] = "EMEA"

    response = client.post("/v1/predict", json={"records": [record]})
    assert response.status_code == 422


@pytest.mark.parametrize(
    "forbidden_field,value",
    [
        ("subscription_id", "sub_123"),
        ("account_id", "acc_456"),
        ("target_churn_365d", 1),
        ("target_churn_90d", 0),
        ("target_churn_180d", 0),
    ],
)
def test_forbidden_identifier_or_target_rejected(forbidden_field: str, value: Any) -> None:
    client, _ = _build_test_client()
    record = _valid_record()
    record[forbidden_field] = value

    response = client.post("/v1/predict", json={"records": [record]})
    assert response.status_code == 422


@pytest.mark.parametrize(
    "field,bad_value",
    [
        ("account_age_days_at_t0", -1),
        ("account_age_days_at_t0", 12.5),
        ("account_age_days_at_t0", True),
        ("subscription_tenure_days_at_t0", -5),
        ("subscription_start_month", 0),
        ("subscription_start_month", 13),
        ("segment", "   "),
        ("plan_name", ""),
        ("acquisition_channel", 123),
    ],
)
def test_invalid_feature_types_and_ranges_rejected(field: str, bad_value: Any) -> None:
    client, _ = _build_test_client()
    record = _valid_record()
    record[field] = bad_value

    response = client.post("/v1/predict", json={"records": [record]})
    assert response.status_code == 422


@pytest.mark.parametrize("categorical_field", ["segment", "acquisition_channel", "plan_name"])
def test_categorical_max_length_enforced(categorical_field: str) -> None:
    client, _ = _build_test_client()

    valid_at_limit = _valid_record()
    valid_at_limit[categorical_field] = "a" * MAX_CATEGORICAL_LENGTH
    ok_response = client.post("/v1/predict", json={"records": [valid_at_limit]})
    assert ok_response.status_code == 200

    too_long = _valid_record()
    too_long[categorical_field] = "a" * (MAX_CATEGORICAL_LENGTH + 1)
    bad_response = client.post("/v1/predict", json={"records": [too_long]})
    assert bad_response.status_code == 422


def test_empty_batch_rejected() -> None:
    client, _ = _build_test_client()
    response = client.post("/v1/predict", json={"records": []})
    assert response.status_code == 422


def test_exceeding_max_batch_size_rejected() -> None:
    client, _ = _build_test_client()
    oversized_batch = [_valid_record() for _ in range(MAX_BATCH_SIZE + 1)]
    response = client.post("/v1/predict", json={"records": oversized_batch})
    assert response.status_code == 422


@pytest.mark.parametrize(
    "invalid_probs",
    [
        np.array([[0.5, float("nan")]]),
        np.array([[0.5, float("inf")]]),
        np.array([[0.5, -0.01]]),
        np.array([[0.5, 1.05]]),
    ],
)
def test_invalid_or_non_finite_probabilities_rejected(
    invalid_probs: np.ndarray, caplog: pytest.LogCaptureFixture
) -> None:
    client, _ = _build_test_client(estimator=_FakeEstimator(probs=invalid_probs))
    with caplog.at_level(logging.ERROR):
        response = client.post("/v1/predict", json={"records": [_valid_record()]})

    assert response.status_code == 500
    detail = response.json()["detail"]
    assert detail == GENERIC_INFERENCE_ERROR_DETAIL
    assert "non-finite" not in detail.lower()
    assert "(nan or inf)" not in detail.lower()
    assert "[0.0, 1.0]" not in detail
    assert "valueerror" not in detail.lower()
    assert any(record.exc_info is not None for record in caplog.records)


def test_model_load_failure_reflected_in_health_and_predict(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    missing_artifact = tmp_path / "does_not_exist.joblib"
    metadata_file = tmp_path / "model_metadata.json"
    metadata_file.write_text('{"model_version": "1.0.0-prototype", "target": "target_churn_365d"}', encoding="utf-8")

    app = create_app(artifact_path=missing_artifact, metadata_path=metadata_file)
    with caplog.at_level(logging.ERROR):
        with TestClient(app) as client:
            health_response = client.get("/health")
            assert health_response.status_code == 503
            health_body = health_response.json()
            assert health_body["status"] == "degraded"
            assert health_body["model_loaded"] is False
            assert health_body["model_version"] is None
            assert health_body["target"] == "target_churn_365d"
            assert health_body["error"] == GENERIC_MODEL_LOAD_ERROR
            assert "does_not_exist.joblib" not in str(health_body)
            assert str(tmp_path) not in str(health_body)
            assert "filenotfounderror" not in str(health_body).lower()

            predict_response = client.post("/v1/predict", json={"records": [_valid_record()]})
            assert predict_response.status_code == 503
            predict_detail = predict_response.json()["detail"]
            assert predict_detail == GENERIC_MODEL_UNAVAILABLE_DETAIL
            assert "does_not_exist.joblib" not in predict_detail
            assert str(tmp_path) not in predict_detail

    assert any(record.exc_info is not None for record in caplog.records)


def test_model_loaded_once_at_startup(monkeypatch: pytest.MonkeyPatch, tmp_path: Path) -> None:
    load_calls = 0
    fake_estimator = _FakeEstimator()

    def _fake_from_artifact(cls: type[FinalChurnPredictor], **kwargs: Any) -> FinalChurnPredictor:
        nonlocal load_calls
        load_calls += 1
        return FinalChurnPredictor(
            estimator=fake_estimator,
            artifact_sha256=TEST_ARTIFACT_SHA256,
            model_version="1.0.0-test",
        )

    monkeypatch.setattr(FinalChurnPredictor, "from_artifact", classmethod(_fake_from_artifact))

    app = create_app(artifact_path=tmp_path / "fake.joblib", metadata_path=tmp_path / "fake.json")
    with TestClient(app) as client:
        assert load_calls == 1
        assert client.get("/health").status_code == 200
        first_res = client.post("/v1/predict", json={"records": [_valid_record()]})
        assert first_res.status_code == 200
        assert first_res.json()["artifact_sha256"] == TEST_ARTIFACT_SHA256
        assert client.post("/v1/predict", json={"records": [_valid_record()]}).status_code == 200
        assert load_calls == 1


def test_unexpected_inference_exception_returns_generic_500(caplog: pytest.LogCaptureFixture) -> None:
    class _FailingEstimator:
        def predict_proba(self, X: Any) -> np.ndarray:
            raise RuntimeError("sensitive internal backend failure")

    client, _ = _build_test_client(estimator=_FailingEstimator())  # type: ignore[arg-type]
    with caplog.at_level(logging.ERROR):
        response = client.post("/v1/predict", json={"records": [_valid_record()]})

    assert response.status_code == 500
    detail = response.json()["detail"]
    assert detail == GENERIC_INFERENCE_ERROR_DETAIL
    assert "sensitive internal backend failure" not in detail
    assert any(record.exc_info is not None for record in caplog.records)


def test_prediction_count_mismatch_returns_generic_500(caplog: pytest.LogCaptureFixture) -> None:
    single_prob_for_two_records = np.array([[0.7, 0.3]])
    client, _ = _build_test_client(estimator=_FakeEstimator(probs=single_prob_for_two_records))

    with caplog.at_level(logging.ERROR):
        response = client.post("/v1/predict", json={"records": [_valid_record(), _valid_record()]})

    assert response.status_code == 500
    detail = response.json()["detail"]
    assert detail == GENERIC_INFERENCE_ERROR_DETAIL
    assert "mismatch" not in detail.lower()
    assert "expected 2" not in detail.lower()
    assert "runtimeerror" not in detail.lower()
    assert any(record.exc_info is not None for record in caplog.records)


def test_empty_artifact_file_fails_safely_at_startup(tmp_path: Path) -> None:
    empty_artifact = tmp_path / "empty.joblib"
    empty_artifact.write_bytes(b"")
    metadata_file = tmp_path / "model_metadata.json"
    metadata_file.write_text('{"model_version": "1.0.0-prototype", "target": "target_churn_365d"}', encoding="utf-8")

    app = create_app(artifact_path=empty_artifact, metadata_path=metadata_file)
    with TestClient(app) as client:
        health_response = client.get("/health")
        assert health_response.status_code == 503
        assert health_response.json()["model_loaded"] is False
        assert health_response.json()["error"] == GENERIC_MODEL_LOAD_ERROR

        predict_response = client.post("/v1/predict", json={"records": [_valid_record()]})
        assert predict_response.status_code == 503
        assert predict_response.json()["detail"] == GENERIC_MODEL_UNAVAILABLE_DETAIL
