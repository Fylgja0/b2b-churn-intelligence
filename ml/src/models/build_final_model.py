"""
Final Prototype Model Artifact Builder (`target_churn_365d`).

Builds, calibrates, fits, and persists the selected MVP prototype churn model:
  - Configuration: `balanced_gb_region_excluded`
  - Base Model: `GradientBoostingClassifier` (`n_estimators=100`, `learning_rate=0.1`,
    `max_depth=3`, `min_samples_leaf=1`, `random_state=42`)
  - Imbalance Handling: `BalancedSampleWeightClassifier` (fold-local balanced weights)
  - Calibration: `sigmoid` (Platt scaling) via `CalibratedClassifierCV(..., ensemble=False)`
    using 5-fold `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)`
  - Scenario: `region_excluded` (6 manifest-resolved features)
  - Target: `target_churn_365d`

IMPORTANT:
  This artifact is a historical prototype / demo candidate trained on the
  T0=2024-12-31, cutoff=2025-12-31 cohort. It has NOT been validated on an
  independent hold-out test set or live production customer data.
"""

from __future__ import annotations

import argparse
import json
import logging
import platform
from pathlib import Path
from typing import Any

import joblib
import pandas as pd
import sklearn

from ml.src.evaluation.metrics import compute_class_distribution
from ml.src.models.experiment_config import (
    DEFAULT_CV_SPLITS,
    DEFAULT_DATASET_PATH,
    DEFAULT_MANIFEST_PATH,
    PRIMARY_TARGET,
    RANDOM_STATE,
    SCENARIO_REGION_EXCLUDED,
    FeatureSchema,
    load_feature_schema,
    resolve_scenario_features,
    to_relative_path,
)
from ml.src.models.inference import (
    DEFAULT_FINAL_ARTIFACT_PATH,
    DEFAULT_FINAL_METADATA_PATH,
    DEFAULT_FINAL_REPORTS_DIR,
    DEFAULT_MODEL_VERSION,
    EXPECTED_INPUT_FEATURES,
)
from ml.src.models.model_registry import ModelRegistry, get_default_registry
from ml.src.models.preprocessing import prepare_feature_matrix
from ml.src.models.probability_calibration_experiment import (
    CALIBRATION_MODEL_CONFIGS,
    EXPECTED_DATASET_FINGERPRINT,
    EXPECTED_N_POSITIVE,
    EXPECTED_N_SAMPLES,
    CalibrationModelConfig,
    build_calibration_estimator,
)
from ml.src.models.train import compute_dataset_fingerprint

logger = logging.getLogger(__name__)

FINAL_CONFIG_KEY = "balanced_gb_region_excluded"
FINAL_CALIBRATION_METHOD = "sigmoid"
DEFAULT_MODEL_CARD_PATH = DEFAULT_FINAL_REPORTS_DIR / "model_card.md"


def get_final_model_config(config_key: str = FINAL_CONFIG_KEY) -> CalibrationModelConfig:
    """Look up the selected `CalibrationModelConfig` by key."""
    for cfg in CALIBRATION_MODEL_CONFIGS:
        if cfg.key == config_key:
            return cfg
    available = [cfg.key for cfg in CALIBRATION_MODEL_CONFIGS]
    raise KeyError(f"Unknown model config '{config_key}'. Available: {available}")


def _extract_feature_types(
    schema: FeatureSchema,
    selected_features: list[str],
    categorical_features: list[str],
    numeric_features: list[str],
) -> dict[str, str]:
    """Build a feature -> type mapping for the selected features."""
    cat_set = set(categorical_features)
    num_set = set(numeric_features)
    feature_types: dict[str, str] = {}
    for col in selected_features:
        if col in cat_set:
            feature_types[col] = "categorical"
        elif col in num_set:
            feature_types[col] = "numeric"
        else:
            raise ValueError(
                f"Feature '{col}' from manifest version '{schema.version}' is neither "
                "categorical nor numeric."
            )
    return feature_types


def _extract_classifier_params(fitted_estimator: Any) -> dict[str, Any]:
    """Extract key hyperparameters from the fitted base classifier."""
    base = fitted_estimator
    if hasattr(base, "calibrated_classifiers_") and base.calibrated_classifiers_:
        base = base.calibrated_classifiers_[0].estimator
    if hasattr(base, "estimator_"):
        base = base.estimator_
    if hasattr(base, "named_steps") and "classifier" in base.named_steps:
        base = base.named_steps["classifier"]

    params = base.get_params() if hasattr(base, "get_params") else {}
    keys = ("n_estimators", "learning_rate", "max_depth", "min_samples_leaf", "random_state")
    return {k: params[k] for k in keys if k in params}


def _render_model_card(metadata: dict[str, Any]) -> str:
    """Render a concise Turkish Markdown model card for the prototype artifact."""
    params = metadata["model_parameters"]
    cv_cfg = metadata["cv_configuration"]
    rt = metadata["runtime_versions"]
    feature_type_labels = {
        "categorical": "kategorik",
        "numeric": "sayısal",
    }
    features_lines = "\n".join(
        f"  {idx}. `{feat}` ({feature_type_labels.get(metadata['feature_types'][feat], metadata['feature_types'][feat])})"
        for idx, feat in enumerate(metadata["selected_features"], start=1)
    )
    return "\n".join(
        [
            "# Model Kartı — B2B Müşteri Kaybı (Churn) Prototipi (`target_churn_365d`)",
            "",
            "> **PROTOTİP / TARİHSEL DEMO ADAYI**: Bu model, gözlem tarihi `T0="
            f"{metadata['observation_date']}` ve veri seti kesim tarihi `{metadata['dataset_cutoff_date']}`",
            "> olan tarihsel kohort verisi üzerinde eğitilmiştir. Bağımsız bir dış tutma (hold-out) test setinde",
            "> veya güncel canlı müşteri verileri üzerinde doğrulanmış bir **üretim (production) modeli değildir**.",
            "",
            "## Model Özeti",
            f"- **Model Sürümü**: `{metadata['model_version']}`",
            f"- **Konfigürasyon**: `{metadata['configuration_key']}`",
            f"- **Algoritma**: `{metadata['model_name']}` (`GradientBoostingClassifier`)",
            f"- **Sınıf Dengesizliği Yöntemi**: `{metadata['imbalance_method']}` (`BalancedSampleWeightClassifier`)",
            f"- **Olasılık Kalibrasyonu**: `{metadata['calibration_method']}` (`CalibratedClassifierCV` ile Platt ölçekleme, `ensemble=False`)",
            f"- **Hedef Değişken**: `{metadata['target']}`",
            f"- **Senaryo**: `{metadata['scenario']}`",
            f"- **Artifact Yolu**: `{metadata['artifact_relative_path']}`",
            "",
            "## Hiperparametreler",
            f"- `n_estimators`: `{params.get('n_estimators')}`",
            f"- `learning_rate`: `{params.get('learning_rate')}`",
            f"- `max_depth`: `{params.get('max_depth')}`",
            f"- `min_samples_leaf`: `{params.get('min_samples_leaf')}`",
            f"- `random_state`: `{params.get('random_state')}`",
            "",
            "## Girdi Özellik Sözleşmesi (Kesin Sıra)",
            features_lines,
            "",
            "Kimlik sütunları (`subscription_id`, `account_id`), `region`, `region_missing_flag`",
            "ve hedef/sızıntı sütunları model girdilerinden kesin olarak hariç tutulmuştur.",
            "",
            "## Eğitim Verisi ve Kalibrasyon Kurulumu",
            f"- **Manifest Sürümü**: `{metadata['manifest_version']}`",
            f"- **Veri Seti Parmak İzi (SHA-256)**: `{metadata['dataset_fingerprint']}`",
            f"- **Eğitim Satır Sayısı**: `{metadata['training_row_count']}`",
            f"- **Pozitif Sınıf Sayısı**: `{metadata['training_positive_count']}` (%{metadata['training_positive_rate_pct']:.2f})",
            f"- **Kalibrasyon Çapraz Doğrulama (CV)**: `{cv_cfg['strategy']}(n_splits={cv_cfg['n_splits']}, shuffle={cv_cfg['shuffle']}, random_state={cv_cfg['random_state']})`, `ensemble={cv_cfg['ensemble']}`",
            "",
            "## Çalışma Zamanı Ortamı",
            f"- **Python**: `{rt['python']}`",
            f"- **scikit-learn**: `{rt['scikit_learn']}`",
            f"- **joblib**: `{rt['joblib']}`",
            "",
        ]
    )


def build_final_model(
    dataset_path: Path = DEFAULT_DATASET_PATH,
    manifest_path: Path = DEFAULT_MANIFEST_PATH,
    artifact_path: Path = DEFAULT_FINAL_ARTIFACT_PATH,
    metadata_path: Path = DEFAULT_FINAL_METADATA_PATH,
    model_card_path: Path | None = DEFAULT_MODEL_CARD_PATH,
    target: str = PRIMARY_TARGET,
    model_version: str = DEFAULT_MODEL_VERSION,
    n_splits: int = DEFAULT_CV_SPLITS,
    shuffle: bool = True,
    random_state: int = RANDOM_STATE,
    registry: ModelRegistry | None = None,
    verify_expected_fingerprints: bool = True,
) -> dict[str, Any]:
    """
    Train the calibrated `balanced_gb_region_excluded` model on all eligible
    modeling data using `CalibratedClassifierCV(..., ensemble=False)` OOF
    calibration and persist the joblib artifact + metadata JSON (+ optional model card).
    """
    dataset_file = Path(dataset_path)
    if not dataset_file.exists():
        raise FileNotFoundError(f"Modeling dataset not found at: {dataset_file}")

    schema = load_feature_schema(manifest_path)
    if target not in schema.target_columns:
        raise ValueError(f"Invalid target '{target}'. Valid targets: {schema.target_columns}")

    cfg = get_final_model_config(FINAL_CONFIG_KEY)
    if cfg.scenario != SCENARIO_REGION_EXCLUDED:
        raise ValueError(
            f"Expected scenario '{SCENARIO_REGION_EXCLUDED}', got '{cfg.scenario}'."
        )

    selected_features, categorical_features, numeric_features = resolve_scenario_features(
        scenario=cfg.scenario,
        schema=schema,
    )
    if tuple(selected_features) != EXPECTED_INPUT_FEATURES:
        raise ValueError(
            f"Resolved manifest features {tuple(selected_features)} do not match "
            f"expected inference contract {EXPECTED_INPUT_FEATURES}."
        )

    df = pd.read_csv(dataset_file)
    if df.empty:
        raise ValueError("Modeling dataset is empty.")

    required_cols = set(schema.metadata_columns) | set(selected_features) | {target}
    missing_cols = sorted(required_cols - set(df.columns))
    if missing_cols:
        raise ValueError(f"Modeling dataset is missing required columns: {missing_cols}")

    dataset_fingerprint = compute_dataset_fingerprint(dataset_file)
    y = df[target]
    class_dist = compute_class_distribution(y)

    if verify_expected_fingerprints:
        if dataset_fingerprint != EXPECTED_DATASET_FINGERPRINT:
            raise ValueError(
                f"Dataset fingerprint mismatch: expected {EXPECTED_DATASET_FINGERPRINT}, "
                f"got {dataset_fingerprint}"
            )
        if (
            class_dist["n_samples"] != EXPECTED_N_SAMPLES
            or class_dist["n_positive"] != EXPECTED_N_POSITIVE
        ):
            raise ValueError(
                f"Dataset row/positive count mismatch: expected ({EXPECTED_N_SAMPLES}, {EXPECTED_N_POSITIVE}), "
                f"got ({class_dist['n_samples']}, {class_dist['n_positive']})"
            )

    X = prepare_feature_matrix(
        df=df,
        feature_columns=selected_features,
        categorical_columns=categorical_features,
        metadata_columns=schema.metadata_columns,
        target_columns=schema.target_columns,
        excluded_columns=schema.excluded_columns,
    )
    y_arr = y.to_numpy(dtype=int)

    estimator = build_calibration_estimator(
        config=cfg,
        calibration_method=FINAL_CALIBRATION_METHOD,
        categorical_features=categorical_features,
        numeric_features=numeric_features,
        n_splits=n_splits,
        shuffle=shuffle,
        random_state=random_state,
        registry=registry or get_default_registry(),
    )

    logger.info(
        "Fitting calibrated final prototype model | config=%s | calibration=%s | rows=%d | positives=%d",
        cfg.key,
        FINAL_CALIBRATION_METHOD,
        class_dist["n_samples"],
        class_dist["n_positive"],
    )
    estimator.fit(X, y_arr)

    artifact_file = Path(artifact_path)
    artifact_file.parent.mkdir(parents=True, exist_ok=True)
    joblib.dump(estimator, artifact_file)

    metadata_payload: dict[str, Any] = {
        "model_version": model_version,
        "model_name": cfg.model_name,
        "configuration_key": cfg.key,
        "imbalance_method": cfg.imbalance_method,
        "scenario": cfg.scenario,
        "target": target,
        "calibration_method": FINAL_CALIBRATION_METHOD,
        "model_parameters": _extract_classifier_params(estimator),
        "selected_features": selected_features,
        "categorical_features": categorical_features,
        "numeric_features": numeric_features,
        "feature_types": _extract_feature_types(
            schema=schema,
            selected_features=selected_features,
            categorical_features=categorical_features,
            numeric_features=numeric_features,
        ),
        "manifest_version": schema.version,
        "observation_date": schema.observation_date,
        "dataset_cutoff_date": schema.dataset_cutoff_date,
        "dataset_fingerprint": dataset_fingerprint,
        "training_row_count": int(class_dist["n_samples"]),
        "training_positive_count": int(class_dist["n_positive"]),
        "training_negative_count": int(class_dist["n_negative"]),
        "training_positive_rate_pct": float(class_dist["positive_rate_pct"]),
        "cv_configuration": {
            "strategy": "StratifiedKFold",
            "n_splits": int(n_splits),
            "shuffle": bool(shuffle),
            "random_state": int(random_state),
            "ensemble": False,
            "calibration_mechanism": f"{n_splits}-fold OOF via CalibratedClassifierCV(ensemble=False)",
        },
        "random_state": int(random_state),
        "runtime_versions": {
            "python": platform.python_version(),
            "scikit_learn": sklearn.__version__,
            "joblib": joblib.__version__,
        },
        "artifact_relative_path": to_relative_path(artifact_file),
        "validation_status": "prototype_historical_demo_candidate",
        "prototype_notice": (
            f"Historical prototype candidate trained on T0={schema.observation_date}, "
            f"cutoff={schema.dataset_cutoff_date} cohort. Not validated on an independent "
            "hold-out test set or current production customer data."
        ),
    }

    metadata_file = Path(metadata_path)
    metadata_file.parent.mkdir(parents=True, exist_ok=True)
    with open(metadata_file, "w", encoding="utf-8") as f:
        json.dump(metadata_payload, f, indent=2)

    if model_card_path is not None:
        card_file = Path(model_card_path)
        card_file.parent.mkdir(parents=True, exist_ok=True)
        card_file.write_text(_render_model_card(metadata_payload), encoding="utf-8")

    logger.info("Saved final model artifact to %s", to_relative_path(artifact_file))
    logger.info("Saved final model metadata to %s", to_relative_path(metadata_file))
    return metadata_payload


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Build and persist the calibrated final prototype churn model artifact."
    )
    parser.add_argument("--dataset-path", type=Path, default=DEFAULT_DATASET_PATH)
    parser.add_argument("--manifest-path", type=Path, default=DEFAULT_MANIFEST_PATH)
    parser.add_argument("--artifact-path", type=Path, default=DEFAULT_FINAL_ARTIFACT_PATH)
    parser.add_argument("--metadata-path", type=Path, default=DEFAULT_FINAL_METADATA_PATH)
    parser.add_argument("--model-card-path", type=Path, default=DEFAULT_MODEL_CARD_PATH)
    parser.add_argument("--model-version", type=str, default=DEFAULT_MODEL_VERSION)
    parser.add_argument("--skip-fingerprint-check", action="store_true")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> None:
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s | %(levelname)s | %(name)s | %(message)s",
    )
    args = parse_args(argv)
    build_final_model(
        dataset_path=args.dataset_path,
        manifest_path=args.manifest_path,
        artifact_path=args.artifact_path,
        metadata_path=args.metadata_path,
        model_card_path=args.model_card_path,
        model_version=args.model_version,
        verify_expected_fingerprints=not args.skip_fingerprint_check,
    )


if __name__ == "__main__":
    main()
