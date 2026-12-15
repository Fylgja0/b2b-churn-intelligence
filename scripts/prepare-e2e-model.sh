#!/usr/bin/env bash
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
E2E_ARTIFACT_DIR="$REPO_ROOT/ml/artifacts/e2e"
ARTIFACT_PATH="$E2E_ARTIFACT_DIR/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib"
METADATA_PATH="$E2E_ARTIFACT_DIR/model_metadata.json"
MODEL_CARD_PATH="$E2E_ARTIFACT_DIR/model_card.md"

if [[ -f "$ARTIFACT_PATH" && -f "$METADATA_PATH" && -f "$MODEL_CARD_PATH" ]]; then
  echo "E2E model artifact and metadata already present under: $E2E_ARTIFACT_DIR"
  exit 0
fi

PYTHON_BIN="${PYTHON_BIN:-}"
if [[ -z "$PYTHON_BIN" ]]; then
  if [[ -x "$REPO_ROOT/.venv/bin/python" ]]; then
    PYTHON_BIN="$REPO_ROOT/.venv/bin/python"
  elif command -v python3 >/dev/null 2>&1; then
    PYTHON_BIN="python3"
  else
    echo "Error: Python 3.12+ with ML dependencies is required to build the E2E model artifact." >&2
    exit 1
  fi
fi

mkdir -p "$E2E_ARTIFACT_DIR"

echo "Building deterministic prototype model artifact into isolated E2E directory ($E2E_ARTIFACT_DIR)..."
(
  cd "$REPO_ROOT" && "$PYTHON_BIN" -m ml.src.models.build_final_model \
    --artifact-path "$ARTIFACT_PATH" \
    --metadata-path "$METADATA_PATH" \
    --model-card-path "$MODEL_CARD_PATH"
)

for required_file in "$ARTIFACT_PATH" "$METADATA_PATH" "$MODEL_CARD_PATH"; do
  if [[ ! -f "$required_file" ]]; then
    echo "Error: Expected E2E model output was not generated at $required_file" >&2
    exit 1
  fi
done

echo "E2E model outputs ready under: $E2E_ARTIFACT_DIR"
