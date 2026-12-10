"""Model lifecycle management and FastAPI dependency helpers."""

from __future__ import annotations

import json
import logging
import os
from dataclasses import dataclass
from pathlib import Path
from typing import Protocol, Sequence

from fastapi import HTTPException, Request, status

from ml.src.models.inference import (
    DEFAULT_FINAL_ARTIFACT_PATH,
    DEFAULT_FINAL_METADATA_PATH,
    BatchChurnPredictionResult,
    ChurnPredictionResult,
    FinalChurnPredictor,
)

logger = logging.getLogger(__name__)

ENV_ARTIFACT_PATH = "CHURN_MODEL_ARTIFACT_PATH"
ENV_METADATA_PATH = "CHURN_MODEL_METADATA_PATH"
DEFAULT_TARGET_NAME = "target_churn_365d"
GENERIC_MODEL_UNAVAILABLE_DETAIL = "Model is currently unavailable."
GENERIC_MODEL_LOAD_ERROR = "Model failed to load."


class PredictorProtocol(Protocol):
    """Minimal predictor interface required by the API layer."""

    model_version: str

    @property
    def artifact_sha256(self) -> str: ...

    def predict_single(self, record: dict[str, object]) -> ChurnPredictionResult: ...

    def predict_batch(self, records: Sequence[dict[str, object]]) -> BatchChurnPredictionResult: ...


@dataclass
class ModelServiceState:
    """Holds the loaded predictor instance and startup diagnostics."""

    predictor: PredictorProtocol | None = None
    model_loaded: bool = False
    model_version: str | None = None
    target: str = DEFAULT_TARGET_NAME
    error: str | None = None


def resolve_artifact_path() -> Path:
    """Resolve model artifact path from environment or default."""
    raw = os.getenv(ENV_ARTIFACT_PATH)
    return Path(raw) if raw else DEFAULT_FINAL_ARTIFACT_PATH


def resolve_metadata_path() -> Path:
    """Resolve model metadata JSON path from environment or default."""
    raw = os.getenv(ENV_METADATA_PATH)
    return Path(raw) if raw else DEFAULT_FINAL_METADATA_PATH


def _read_target_from_metadata(metadata_path: Path, default_target: str = DEFAULT_TARGET_NAME) -> str:
    """Read target column name from metadata JSON when available."""
    if not metadata_path.exists():
        return default_target
    try:
        with open(metadata_path, "r", encoding="utf-8") as f:
            payload = json.load(f)
        return str(payload.get("target", default_target))
    except Exception:
        return default_target


def load_predictor_state(
    artifact_path: Path | None = None,
    metadata_path: Path | None = None,
) -> ModelServiceState:
    """Load `FinalChurnPredictor` once and capture any failure in `ModelServiceState`."""
    resolved_artifact = artifact_path or resolve_artifact_path()
    resolved_metadata = metadata_path or resolve_metadata_path()
    target_name = _read_target_from_metadata(resolved_metadata)

    try:
        predictor = FinalChurnPredictor.from_artifact(
            artifact_path=resolved_artifact,
            metadata_path=resolved_metadata,
        )
        return ModelServiceState(
            predictor=predictor,
            model_loaded=True,
            model_version=predictor.model_version,
            target=target_name,
            error=None,
        )
    except Exception:
        logger.exception("Failed to load churn prediction model artifact.")
        return ModelServiceState(
            predictor=None,
            model_loaded=False,
            model_version=None,
            target=target_name,
            error=GENERIC_MODEL_LOAD_ERROR,
        )


def get_service_state(request: Request) -> ModelServiceState:
    """Retrieve `ModelServiceState` from FastAPI application state."""
    state = getattr(request.app.state, "model_state", None)
    if state is None:
        return ModelServiceState(model_loaded=False, error=GENERIC_MODEL_UNAVAILABLE_DETAIL)
    return state


def get_predictor(request: Request) -> PredictorProtocol:
    """FastAPI dependency returning the loaded predictor or raising 503."""
    state = get_service_state(request)
    if not state.model_loaded or state.predictor is None:
        raise HTTPException(
            status_code=status.HTTP_503_SERVICE_UNAVAILABLE,
            detail=GENERIC_MODEL_UNAVAILABLE_DETAIL,
        )
    return state.predictor
