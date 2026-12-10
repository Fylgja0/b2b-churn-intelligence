"""FastAPI ML Inference Service for B2B Churn Intelligence."""

from __future__ import annotations

from contextlib import asynccontextmanager
import logging
from pathlib import Path
from typing import AsyncIterator

from fastapi import Depends, FastAPI, HTTPException, Request, status
from fastapi.responses import JSONResponse

from ml.api.dependencies import (
    GENERIC_MODEL_LOAD_ERROR,
    PredictorProtocol,
    get_predictor,
    get_service_state,
    load_predictor_state,
)
from ml.api.schemas import (
    HealthResponse,
    PredictionItem,
    PredictRequest,
    PredictResponse,
)

logger = logging.getLogger(__name__)
GENERIC_INFERENCE_ERROR_DETAIL = "Model inference failed due to an internal error."


def create_app(
    artifact_path: Path | None = None,
    metadata_path: Path | None = None,
) -> FastAPI:
    """Create and configure the FastAPI churn inference application."""

    @asynccontextmanager
    async def lifespan(application: FastAPI) -> AsyncIterator[None]:
        application.state.model_state = load_predictor_state(
            artifact_path=artifact_path,
            metadata_path=metadata_path,
        )
        yield

    application = FastAPI(
        title="B2B Churn Intelligence ML Inference API",
        version="1.0.0-prototype",
        description="Stateless HTTP inference service wrapping FinalChurnPredictor.",
        lifespan=lifespan,
    )

    @application.get(
        "/health",
        response_model=HealthResponse,
        responses={
            status.HTTP_503_SERVICE_UNAVAILABLE: {"model": HealthResponse},
        },
        summary="Service readiness and model load status",
    )
    def health(request: Request) -> HealthResponse | JSONResponse:
        state = get_service_state(request)
        if not state.model_loaded:
            payload = HealthResponse(
                status="degraded",
                model_loaded=False,
                model_version=None,
                target=state.target,
                error=GENERIC_MODEL_LOAD_ERROR,
            )
            return JSONResponse(
                status_code=status.HTTP_503_SERVICE_UNAVAILABLE,
                content=payload.model_dump(),
            )

        return HealthResponse(
            status="ok",
            model_loaded=True,
            model_version=state.model_version,
            target=state.target,
            error=None,
        )

    @application.post(
        "/v1/predict",
        response_model=PredictResponse,
        summary="Run batch churn probability inference",
    )
    def predict(
        payload: PredictRequest,
        predictor: PredictorProtocol = Depends(get_predictor),
    ) -> PredictResponse:
        ordered_records = [record.to_ordered_dict() for record in payload.records]

        try:
            if len(ordered_records) == 1:
                single_result = predictor.predict_single(ordered_records[0])
                probabilities = [single_result.churn_probability]
                model_version = single_result.model_version
            else:
                batch_result = predictor.predict_batch(ordered_records)
                probabilities = batch_result.probabilities
                model_version = batch_result.model_version

            if len(probabilities) != len(ordered_records):
                raise RuntimeError(
                    f"Prediction count mismatch: expected {len(ordered_records)}, got {len(probabilities)}."
                )

            items = [PredictionItem(churn_probability=prob) for prob in probabilities]
            return PredictResponse(
                model_version=model_version,
                artifact_sha256=predictor.artifact_sha256,
                predictions=items,
            )
        except Exception as exc:
            logger.exception("Model inference failed or produced invalid output.")
            raise HTTPException(
                status_code=status.HTTP_500_INTERNAL_SERVER_ERROR,
                detail=GENERIC_INFERENCE_ERROR_DETAIL,
            ) from exc

    return application


app = create_app()
