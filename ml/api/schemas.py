"""Pydantic request/response schemas and strict input validation for churn inference."""

from __future__ import annotations

import math
from typing import Any

from pydantic import BaseModel, ConfigDict, Field, StrictInt, StrictStr, field_validator

from ml.src.models.inference import EXPECTED_INPUT_FEATURES, validate_artifact_sha256

MAX_BATCH_SIZE = 1000
MAX_CATEGORICAL_LENGTH = 64


class ChurnFeatureRecord(BaseModel):
    """Exact 6-feature input schema matching `EXPECTED_INPUT_FEATURES`."""

    model_config = ConfigDict(extra="forbid")

    segment: StrictStr = Field(
        ...,
        min_length=1,
        max_length=MAX_CATEGORICAL_LENGTH,
        description="Customer segment (e.g. Enterprise, Mid-Market, SMB).",
    )
    acquisition_channel: StrictStr = Field(
        ...,
        min_length=1,
        max_length=MAX_CATEGORICAL_LENGTH,
        description="Initial acquisition channel.",
    )
    account_age_days_at_t0: StrictInt = Field(..., ge=0, description="Account age in days at observation date T0.")
    subscription_tenure_days_at_t0: StrictInt = Field(
        ..., ge=0, description="Subscription tenure in days at observation date T0."
    )
    subscription_start_month: StrictInt = Field(
        ..., ge=1, le=12, description="Calendar month (1-12) when subscription started."
    )
    plan_name: StrictStr = Field(
        ...,
        min_length=1,
        max_length=MAX_CATEGORICAL_LENGTH,
        description="Subscribed plan tier name.",
    )

    @field_validator("segment", "acquisition_channel", "plan_name")
    @classmethod
    def _reject_blank_strings(cls, value: str) -> str:
        stripped = value.strip()
        if not stripped:
            raise ValueError("String feature must not be empty or whitespace-only.")
        return stripped

    def to_ordered_dict(self) -> dict[str, Any]:
        """Return record dictionary strictly ordered by `EXPECTED_INPUT_FEATURES`."""
        data = self.model_dump()
        return {feature: data[feature] for feature in EXPECTED_INPUT_FEATURES}


class PredictRequest(BaseModel):
    """Batch prediction request payload."""

    model_config = ConfigDict(extra="forbid")

    records: list[ChurnFeatureRecord] = Field(
        ...,
        min_length=1,
        max_length=MAX_BATCH_SIZE,
        description=f"Non-empty batch of feature records (max {MAX_BATCH_SIZE}).",
    )


class PredictionItem(BaseModel):
    """Single prediction probability item."""

    model_config = ConfigDict(extra="forbid")

    churn_probability: float = Field(..., ge=0.0, le=1.0)

    @field_validator("churn_probability")
    @classmethod
    def _validate_finite_probability(cls, value: float) -> float:
        if not math.isfinite(value) or value < 0.0 or value > 1.0:
            raise ValueError("churn_probability must be finite and within [0.0, 1.0].")
        return float(value)


class PredictResponse(BaseModel):
    """Batch prediction response payload."""

    model_config = ConfigDict(extra="forbid")

    model_version: str
    artifact_sha256: StrictStr
    predictions: list[PredictionItem]

    @field_validator("artifact_sha256")
    @classmethod
    def _validate_artifact_sha256(cls, value: str) -> str:
        return validate_artifact_sha256(value)


class HealthResponse(BaseModel):
    """Service readiness and model load status payload."""

    model_config = ConfigDict(extra="forbid")

    status: str
    model_loaded: bool
    model_version: str | None = None
    target: str | None = None
    error: str | None = None
