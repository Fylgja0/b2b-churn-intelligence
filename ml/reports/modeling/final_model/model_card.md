# Model Card — B2B Churn Prototype (`target_churn_365d`)

> **PROTOTYPE / HISTORICAL DEMO CANDIDATE**: This model was trained on historical
> cohort data with observation date `T0=2024-12-31` and dataset
> cutoff `2025-12-31`. It is **not** a production model validated
> on an independent hold-out test set or current live customer data.

## Model Overview
- **Model Version**: `1.0.0-prototype`
- **Configuration**: `balanced_gb_region_excluded`
- **Algorithm**: `gradient_boosting` (`GradientBoostingClassifier`)
- **Imbalance Handling**: `balanced_sample_weight` (`BalancedSampleWeightClassifier`)
- **Calibration**: `sigmoid` (Platt scaling via `CalibratedClassifierCV`, `ensemble=False`)
- **Target**: `target_churn_365d`
- **Scenario**: `region_excluded`
- **Artifact Path**: `ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib`

## Hyperparameters
- `n_estimators`: `100`
- `learning_rate`: `0.1`
- `max_depth`: `3`
- `min_samples_leaf`: `1`
- `random_state`: `42`

## Input Feature Contract (Exact Order)
  1. `segment` (categorical)
  2. `acquisition_channel` (categorical)
  3. `account_age_days_at_t0` (numeric)
  4. `subscription_tenure_days_at_t0` (numeric)
  5. `subscription_start_month` (numeric)
  6. `plan_name` (categorical)

Identifier columns (`subscription_id`, `account_id`), `region`, `region_missing_flag`,
and target/leakage columns are strictly excluded from model inputs.

## Training Data & Calibration Setup
- **Manifest Version**: `1.1.0`
- **Dataset Fingerprint (SHA-256)**: `06834bedfca4671bee5b1bcc02562cacdccc544117f99da945db77c41b8e9537`
- **Training Rows**: `1242`
- **Positive Class Count**: `182` (14.65%)
- **Calibration CV**: `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)`, `ensemble=False`

## Runtime Environment
- **Python**: `3.12.3`
- **scikit-learn**: `1.9.1`
- **joblib**: `1.6.0`
