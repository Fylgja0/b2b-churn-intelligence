"""
Inference Contract & Predictor Helper for Final Churn Model.

Defines the strict input schema, validation rules, and probability prediction
contract for the `target_churn_365d` (`balanced_gb_region_excluded`, sigmoid)
prototype model artifact.

Key guarantees:
  - Enforces exact 6-feature input order (`region_excluded` scenario).
  - Rejects lineage/identifier columns (`subscription_id`, `account_id`) and
    target columns if passed into model input.
  - Reuses `prepare_feature_matrix()` for consistent missing-value handling.
  - Validates that predicted probabilities are finite and within `[0.0, 1.0]`.
  - Returns raw calibrated probability + `model_version` without applying
    business-level Top-K ranking rules (handled in the .NET Application layer).
"""

from __future__ import annotations

import hashlib
import io
import json
import re
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Mapping, Sequence

import joblib
import numpy as np
import pandas as pd

from ml.src.models.experiment_config import DEFAULT_ARTIFACTS_DIR, ML_DIR
from ml.src.models.preprocessing import prepare_feature_matrix

DEFAULT_MODEL_VERSION = "1.0.0-prototype"
DEFAULT_FINAL_ARTIFACT_PATH = (
    DEFAULT_ARTIFACTS_DIR
    / "final"
    / "target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib"
)
DEFAULT_FINAL_REPORTS_DIR = ML_DIR / "reports" / "modeling" / "final_model"
DEFAULT_FINAL_METADATA_PATH = DEFAULT_FINAL_REPORTS_DIR / "model_metadata.json"

SHA256_HEX_PATTERN = re.compile(r"^[0-9a-f]{64}$")

EXPECTED_INPUT_FEATURES: tuple[str, ...] = (
    "segment",
    "acquisition_channel",
    "account_age_days_at_t0",
    "subscription_tenure_days_at_t0",
    "subscription_start_month",
    "plan_name",
)
CATEGORICAL_INPUT_FEATURES: tuple[str, ...] = (
    "segment",
    "acquisition_channel",
    "plan_name",
)
NUMERIC_INPUT_FEATURES: tuple[str, ...] = (
    "account_age_days_at_t0",
    "subscription_tenure_days_at_t0",
    "subscription_start_month",
)
FORBIDDEN_INPUT_COLUMNS: tuple[str, ...] = (
    "subscription_id",
    "account_id",
    "target_churn_90d",
    "target_churn_180d",
    "target_churn_365d",
)


def validate_artifact_sha256(digest: str) -> str:
    """Validate that an artifact digest is exactly 64 lowercase hexadecimal characters."""
    if not isinstance(digest, str) or SHA256_HEX_PATTERN.fullmatch(digest) is None:
        raise ValueError(
            "artifact_sha256 must be a 64-character lowercase hexadecimal SHA-256 digest."
        )
    return digest


@dataclass(frozen=True)
class ChurnPredictionResult:
    """Single-record inference output contract."""

    churn_probability: float
    model_version: str

    def to_dict(self) -> dict[str, Any]:
        return {
            "churn_probability": self.churn_probability,
            "model_version": self.model_version,
        }


@dataclass(frozen=True)
class BatchChurnPredictionResult:
    """Batch inference output contract."""

    probabilities: list[float]
    model_version: str

    def to_dicts(self) -> list[dict[str, Any]]:
        return [
            {
                "churn_probability": prob,
                "model_version": self.model_version,
            }
            for prob in self.probabilities
        ]


def load_model_artifact_with_digest(
    artifact_path: Path = DEFAULT_FINAL_ARTIFACT_PATH,
) -> tuple[Any, str]:
    """
    Read a serialized joblib model artifact once into memory, compute its lowercase
    SHA-256 digest, and deserialize the estimator from those exact bytes.
    """
    path = Path(artifact_path)
    if not path.exists():
        raise FileNotFoundError(f"Model artifact not found at: {path}")

    artifact_bytes = path.read_bytes()
    if not artifact_bytes:
        raise ValueError(f"Model artifact file is empty: {path}")

    digest = hashlib.sha256(artifact_bytes).hexdigest()
    estimator = joblib.load(io.BytesIO(artifact_bytes))
    return estimator, digest


def load_model_artifact(artifact_path: Path = DEFAULT_FINAL_ARTIFACT_PATH) -> Any:
    """Load a serialized scikit-learn / joblib model artifact from disk."""
    estimator, _ = load_model_artifact_with_digest(artifact_path)
    return estimator


def load_model_version(
    metadata_path: Path = DEFAULT_FINAL_METADATA_PATH,
    default_version: str = DEFAULT_MODEL_VERSION,
) -> str:
    """Read `model_version` from metadata JSON if available, else return default."""
    path = Path(metadata_path)
    if not path.exists():
        return default_version
    with open(path, "r", encoding="utf-8") as f:
        payload = json.load(f)
    return str(payload.get("model_version", default_version))


def _coerce_inputs_to_dataframe(
    inputs: pd.DataFrame | Mapping[str, Any] | Sequence[Mapping[str, Any]],
) -> pd.DataFrame:
    """Normalize single dict, sequence of dicts, or DataFrame into a DataFrame copy."""
    if isinstance(inputs, pd.DataFrame):
        df = inputs.copy()
    elif isinstance(inputs, Mapping):
        df = pd.DataFrame([dict(inputs)])
    elif isinstance(inputs, Sequence) and not isinstance(inputs, (str, bytes)):
        records = list(inputs)
        if not records:
            raise ValueError("Inference input sequence cannot be empty.")
        df = pd.DataFrame([dict(r) for r in records])
    else:
        raise TypeError(
            "Inference inputs must be a pandas DataFrame, a mapping, or a sequence of mappings."
        )

    if df.empty:
        raise ValueError("Inference input DataFrame cannot be empty.")
    return df


def prepare_inference_dataframe(
    inputs: pd.DataFrame | Mapping[str, Any] | Sequence[Mapping[str, Any]],
    expected_features: Sequence[str] = EXPECTED_INPUT_FEATURES,
    categorical_features: Sequence[str] = CATEGORICAL_INPUT_FEATURES,
    forbidden_columns: Sequence[str] = FORBIDDEN_INPUT_COLUMNS,
) -> pd.DataFrame:
    """
    Validate inference input columns and return a feature matrix ordered strictly
    according to `expected_features`.
    """
    df = _coerce_inputs_to_dataframe(inputs)

    present_forbidden = sorted(set(df.columns) & set(forbidden_columns))
    if present_forbidden:
        raise ValueError(
            f"Inference input must not contain identifier or target columns: {present_forbidden}"
        )

    missing = [col for col in expected_features if col not in df.columns]
    if missing:
        raise ValueError(f"Inference input is missing required feature columns: {missing}")

    unexpected = sorted(set(df.columns) - set(expected_features))
    if unexpected:
        raise ValueError(f"Inference input contains unexpected columns: {unexpected}")

    return prepare_feature_matrix(
        df=df,
        feature_columns=expected_features,
        categorical_columns=categorical_features,
        metadata_columns=(),
        target_columns=(),
        excluded_columns=(),
    )


def validate_probabilities(probs: np.ndarray) -> np.ndarray:
    """
    Validate predicted positive-class probabilities are finite and within `[0.0, 1.0]`.
    """
    arr = np.asarray(probs, dtype=float)
    if arr.ndim == 2:
        if arr.shape[1] != 2:
            raise ValueError(
                f"Expected binary probability matrix with 2 columns, got shape {arr.shape}."
            )
        arr = arr[:, 1]
    elif arr.ndim != 1:
        raise ValueError(f"Expected 1D or 2D probability array, got {arr.ndim}D.")

    if not np.all(np.isfinite(arr)):
        raise ValueError("Predicted probabilities contain non-finite values (NaN or Inf).")
    if np.any((arr < 0.0) | (arr > 1.0)):
        raise ValueError("Predicted probabilities must lie within [0.0, 1.0].")
    return arr


class FinalChurnPredictor:
    """Inference wrapper around the fitted calibrated churn model artifact."""

    def __init__(
        self,
        estimator: Any,
        *,
        artifact_sha256: str,
        model_version: str = DEFAULT_MODEL_VERSION,
        expected_features: Sequence[str] = EXPECTED_INPUT_FEATURES,
        categorical_features: Sequence[str] = CATEGORICAL_INPUT_FEATURES,
    ) -> None:
        self.estimator = estimator
        self._artifact_sha256 = validate_artifact_sha256(artifact_sha256)
        self.model_version = model_version
        self.expected_features = tuple(expected_features)
        self.categorical_features = tuple(categorical_features)

    @property
    def artifact_sha256(self) -> str:
        """Lowercase 64-character SHA-256 hex digest of the exact loaded artifact bytes."""
        return self._artifact_sha256

    @classmethod
    def from_artifact(
        cls,
        artifact_path: Path = DEFAULT_FINAL_ARTIFACT_PATH,
        metadata_path: Path = DEFAULT_FINAL_METADATA_PATH,
        model_version: str | None = None,
    ) -> FinalChurnPredictor:
        """Load predictor from serialized joblib artifact and optional metadata JSON."""
        estimator, artifact_sha256 = load_model_artifact_with_digest(artifact_path)
        resolved_version = model_version or load_model_version(metadata_path)
        return cls(
            estimator=estimator,
            artifact_sha256=artifact_sha256,
            model_version=resolved_version,
        )

    def predict_proba(
        self,
        inputs: pd.DataFrame | Mapping[str, Any] | Sequence[Mapping[str, Any]],
    ) -> np.ndarray:
        """
        Validate inputs, align columns to `expected_features`, and return
        validated positive-class churn probabilities as a 1D float array.
        """
        X = prepare_inference_dataframe(
            inputs=inputs,
            expected_features=self.expected_features,
            categorical_features=self.categorical_features,
        )
        raw_probs = self.estimator.predict_proba(X)
        return validate_probabilities(raw_probs)

    def predict_single(self, record: Mapping[str, Any]) -> ChurnPredictionResult:
        """Run single-record inference and return probability + model version."""
        if not isinstance(record, Mapping):
            raise TypeError("predict_single expects a mapping for a single record.")
        probs = self.predict_proba(record)
        return ChurnPredictionResult(
            churn_probability=float(probs[0]),
            model_version=self.model_version,
        )

    def predict_batch(
        self,
        records: pd.DataFrame | Sequence[Mapping[str, Any]],
    ) -> BatchChurnPredictionResult:
        """Run batch inference and return probabilities + model version."""
        if isinstance(records, Mapping):
            raise TypeError(
                "predict_batch expects a DataFrame or sequence of mappings, not a single mapping."
            )
        probs = self.predict_proba(records)
        return BatchChurnPredictionResult(
            probabilities=[float(p) for p in probs],
            model_version=self.model_version,
        )
