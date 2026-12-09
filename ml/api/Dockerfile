# syntax=docker/dockerfile:1

FROM python:3.12-slim AS runtime

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    PIP_NO_CACHE_DIR=1 \
    CHURN_MODEL_ARTIFACT_PATH=/app/ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib \
    CHURN_MODEL_METADATA_PATH=/app/ml/reports/modeling/final_model/model_metadata.json

WORKDIR /app

COPY ml/api/requirements.txt /app/ml/api/requirements.txt
RUN pip install --no-cache-dir -r /app/ml/api/requirements.txt

# Copy only the Python runtime modules and model metadata (never .joblib binaries).
COPY ml/__init__.py /app/ml/__init__.py
COPY ml/api/__init__.py ml/api/dependencies.py ml/api/main.py ml/api/schemas.py /app/ml/api/
COPY ml/src/__init__.py /app/ml/src/__init__.py
COPY ml/src/evaluation/__init__.py ml/src/evaluation/metrics.py /app/ml/src/evaluation/
COPY ml/src/models/__init__.py \
     ml/src/models/balanced_sample_weight.py \
     ml/src/models/cross_validation.py \
     ml/src/models/experiment_config.py \
     ml/src/models/model_registry.py \
     ml/src/models/preprocessing.py \
     ml/src/models/inference.py \
     /app/ml/src/models/
COPY ml/api/probability_calibration_experiment_shim.py /app/ml/src/models/probability_calibration_experiment.py
COPY ml/reports/modeling/final_model/model_metadata.json /app/ml/reports/modeling/final_model/model_metadata.json

RUN addgroup --system appgroup \
    && adduser --system --ingroup appgroup --no-create-home appuser \
    && mkdir -p /app/ml/artifacts/models/final \
    && chown -R appuser:appgroup /app

USER appuser

EXPOSE 8000

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD ["python", "-c", "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8000/health', timeout=3)"]

CMD ["uvicorn", "ml.api.main:app", "--host", "0.0.0.0", "--port", "8000"]
