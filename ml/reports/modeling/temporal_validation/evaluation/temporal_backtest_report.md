# B2B Churn Intelligence — Account-Disjoint Temporal Backtest Evaluation Report

> [!WARNING]
> **Methodological Framing — Account-Disjoint Temporal Backtest (Not Independent External Holdout)**:
> This evaluation is an account-disjoint temporal backtest, not an untouched independent external holdout. The 2024 cohort was already used in earlier random-CV, ablation, and model-selection experiments. Test metrics are descriptive evidence, not proof of production readiness.

## 1. Dataset Fingerprints, Cohort Dates & Zero-Overlap Verification

| Split | Observation Date ($T_0$) | Label Window End (Inclusive) | Declared Cutoff | Rows | Positives | Positive Rate | SHA-256 Fingerprint |
|---|:---:|:---:|:---:|---:|---:|---:|---|
| Training | `2023-12-31` | `2024-12-30` | `2025-12-31` | 660 | 128 | 19.39% | `2b8c5a7db032517c6af72752af26ec5c8359bd4b5590679b9b065be6be3f1a8b` |
| Account-Disjoint Test | `2024-12-31` | `2025-12-31` | `2025-12-31` | 710 | 129 | 18.17% | `7429c56fa952de7ac620a7e2eaf41b972d84cbb2002735e9b55aa7355b120e7d` |

- **Selected Target**: `target_churn_365d`
- **Account Overlap (`account_id`)**: `0` (verified 0; intra-split uniqueness enforced)
- **Subscription Overlap (`subscription_id`)**: `0` (verified 0; intra-split uniqueness enforced)
- **Authoritative Date Source**: Observation dates and label windows are sourced strictly from `temporal_split_summary.json` (not from the default 2024 date in `feature_manifest.json`).

## 2. Training-Only Model Comparison & Selection Ranking

- **Outer CV Strategy**: `StratifiedKFold` (`n_splits=5`, `shuffle=True`, `random_state=42`) generated exclusively on the 660-row training dataset.
- **Selection Rule**: Primary metric = outer-fold mean **Average Precision (AP)**; first tie-breaker = higher outer-fold mean **ROC-AUC**; second tie-breaker = lower outer-fold mean **Brier Score**; final deterministic tie-breaker = ascending `candidate_id`. Reference models (`dummy_prior`) are shown for context and excluded from winning selection.
- **Dispersion Note**: Fold standard deviation (`± Std`) summarizes empirical variation across the outer folds; it is **not** a confidence interval or a statistical significance test.
- **Test Label Handling**: Test labels were read during pre-modeling input integrity validation (binary/class checks and split-summary verification) and used once during final test evaluation; they were never used in candidate ranking, hyperparameter search, or model fitting.

| Comparison Rank | Candidate ID | Scenario | Imbalance Method | Variant | Outer AP (Mean ± Std) | Outer ROC-AUC (Mean ± Std) | Outer Brier (Mean ± Std, uncalibrated) | Outer Log Loss (Mean ± Std, uncalibrated) |
|---:|---|---|---|---|---:|---:|---:|---:|
| 1 | `baseline_gb_region_included__baseline` | `region_included` | `baseline` | `baseline` | 0.2632 ± 0.0641 | 0.5397 ± 0.0407 | 0.1692 ± 0.0115 | 0.5347 ± 0.0288 |
| 2 | `balanced_gb_region_included__baseline` | `region_included` | `balanced_sample_weight` | `baseline` | 0.2585 ± 0.0435 | 0.5544 ± 0.0343 | 0.2152 ± 0.0121 | 0.6281 ± 0.0281 |
| 3 | `baseline_gb_region_excluded__baseline` | `region_excluded` | `baseline` | `baseline` | 0.2516 ± 0.0425 | 0.5476 ± 0.0479 | 0.1698 ± 0.0106 | 0.5305 ± 0.0277 |
| 4 | `balanced_gb_region_excluded__baseline` | `region_excluded` | `balanced_sample_weight` | `baseline` | 0.2503 ± 0.0364 | 0.5626 ± 0.0346 | 0.2147 ± 0.0089 | 0.6191 ± 0.0230 |
| 5 | `baseline_gb_region_included__tuned` | `region_included` | `baseline` | `tuned` | 0.2397 ± 0.0604 | 0.5281 ± 0.0446 | 0.1636 ± 0.0083 | 0.5188 ± 0.0199 |
| 6 | `random_forest_region_excluded` | `region_excluded` | `baseline` | `baseline` | 0.2350 ± 0.0234 | 0.5176 ± 0.0399 | 0.1882 ± 0.0069 | 0.6041 ± 0.0407 |
| 7 | `baseline_gb_region_excluded__tuned` | `region_excluded` | `baseline` | `tuned` | 0.2302 ± 0.0521 | 0.5271 ± 0.0485 | 0.1666 ± 0.0091 | 0.5252 ± 0.0260 |
| 8 | `balanced_gb_region_excluded__tuned` | `region_excluded` | `balanced_sample_weight` | `tuned` | 0.2247 ± 0.0483 | 0.5313 ± 0.0524 | 0.2310 ± 0.0155 | 0.6552 ± 0.0350 |
| 9 | `balanced_gb_region_included__tuned` | `region_included` | `balanced_sample_weight` | `tuned` | 0.2245 ± 0.0373 | 0.5206 ± 0.0422 | 0.2279 ± 0.0167 | 0.6516 ± 0.0331 |
| 10 | `logistic_regression_region_included` | `region_included` | `baseline` | `baseline` | 0.2076 ± 0.0267 | 0.4888 ± 0.0567 | 0.1609 ± 0.0048 | 0.5059 ± 0.0145 |
| 11 | `random_forest_region_included` | `region_included` | `baseline` | `baseline` | 0.2040 ± 0.0171 | 0.4641 ± 0.0475 | 0.1851 ± 0.0089 | 0.5898 ± 0.0349 |
| 12 | `logistic_regression_region_excluded` | `region_excluded` | `baseline` | `baseline` | 0.2032 ± 0.0310 | 0.4847 ± 0.0589 | 0.1600 ± 0.0040 | 0.5027 ± 0.0118 |
| 13 | `dummy_prior` *(reference — excluded from selection)* | `region_included` | `baseline` | `baseline` | 0.1939 ± 0.0041 | 0.5000 ± 0.0000 | 0.1563 ± 0.0025 | 0.4919 ± 0.0059 |

- **Selected Candidate**: `baseline_gb_region_included__baseline` (`Baseline GB (region_included) [baseline]`)

## 3. Final Refit on Complete Training Dataset

- **Candidate**: `baseline_gb_region_included__baseline` (`model=gradient_boosting`, `scenario=region_included`, `imbalance_method=baseline`, `variant=baseline`)
- **Training Samples Used**: 660 rows (128 positives)
- **Selected Features (7)**: `region`, `segment`, `acquisition_channel`, `account_age_days_at_t0`, `subscription_tenure_days_at_t0`, `subscription_start_month`, `plan_name`
- **Selected Hyperparameters**: `{"learning_rate": 0.1, "max_depth": 3, "min_samples_leaf": 1, "n_estimators": 100}`
- **Full-Train Grid Search Best CV AP**: `N/A (fixed baseline configuration)`
- **Probability Calibration / Threshold Optimization**: None applied in this phase (`calibrated=False`, `threshold_optimized=False`).
- **Model Artifact Policy**: No production or prototype `.joblib` model artifact was saved or overwritten.

## 4. Final Account-Disjoint Test Evaluation

Evaluated once on the 710-row account-disjoint test dataset (129 positives, 18.17% positive rate):

### Probability & Fixed-Threshold Metrics

| Metric | Value | Notes |
|---|---:|---|
| **Average Precision (AP)** | **0.1952** | Primary ranking metric |
| **ROC-AUC** | **0.4927** | Discrimination metric |
| Brier Score *(uncalibrated)* | 0.1630 | Computed on uncalibrated probabilities |
| Log Loss *(uncalibrated)* | 0.5266 | Computed on uncalibrated probabilities |
| Precision (@ 0.5) | 0.1500 | Fixed unoptimized threshold = 0.5 |
| Recall (@ 0.5) | 0.0233 | Fixed unoptimized threshold = 0.5 |
| F1 (@ 0.5) | 0.0403 | Fixed unoptimized threshold = 0.5 |

### Selected Model vs. Train-Prior Dummy Reference (Test Set)

The Dummy Prior reference predicts the constant training positive rate (`0.1939`, computed strictly from the training dataset) for every test observation. It is not part of model selection, and Top-K comparison is omitted because constant probabilities tie all rows equally.

| Metric | Selected Model | Dummy Prior Reference (Train Rate) | Delta (Model - Reference) |
|---|---:|---:|---:|
| **Average Precision (AP)** | **0.1952** | 0.1817 | +0.0135 |
| **ROC-AUC** | **0.4927** | 0.5000 | -0.0073 |
| Brier Score *(uncalibrated, lower is better)* | 0.1630 | 0.1488 | +0.0142 |
| Log Loss *(uncalibrated, lower is better)* | 0.5266 | 0.4744 | +0.0522 |

### Top-K Capacity Metrics (Selected Model, Label-Independent Ranking)

| Capacity Bucket | Selected Accounts | Cutoff Probability | Precision | Recall | Precision Lift | TP / FP |
|---|---:|---:|---:|---:|---:|:---:|
| Top-5% | 35 | 0.3981 | 0.2000 | 0.0543 | 1.10x | 7 / 28 |
| Top-10% | 71 | 0.3062 | 0.1831 | 0.1008 | 1.01x | 13 / 58 |
| Top-15% | 106 | 0.2633 | 0.1981 | 0.1628 | 1.09x | 21 / 85 |
| Top-20% | 142 | 0.2335 | 0.1761 | 0.1938 | 0.97x | 25 / 117 |

## 5. Methodological Limitations

- This is an account-disjoint temporal backtest, not an untouched independent external holdout.
- The 2024 cohort was used in earlier random-CV, ablation, and model-selection experiments.
- Source event completeness through the declared cutoff remains independently unverified.
- Time invariance of `region`, `segment`, and `plan_name` is assumed due to missing historical snapshots.
- Test metrics are descriptive evidence, not proof of production readiness.
- No probability calibration or threshold optimization was performed in this phase.

## 6. Generated Outputs

- **Training CV Candidate Comparison CSV**: `ml/data/processed/temporal_validation/evaluation/training_cv_candidate_comparison.csv`
- **Training CV Fold Metrics CSV**: `ml/data/processed/temporal_validation/evaluation/training_cv_fold_metrics.csv`
- **Training OOF Predictions CSV**: `ml/data/processed/temporal_validation/evaluation/training_oof_predictions.csv`
- **Nested HPO Search Results CSV**: `ml/data/processed/temporal_validation/evaluation/nested_hpo_search_results.csv`
- **Nested HPO Fold Metrics CSV**: `ml/data/processed/temporal_validation/evaluation/nested_hpo_fold_metrics.csv`
- **Nested HPO Paired Differences CSV**: `ml/data/processed/temporal_validation/evaluation/nested_hpo_paired_differences.csv`
- **Test Predictions CSV**: `ml/data/processed/temporal_validation/evaluation/test_predictions.csv`
- **Summary JSON**: `ml/reports/modeling/temporal_validation/evaluation/temporal_backtest_summary.json`
- **Markdown Report**: `ml/reports/modeling/temporal_validation/evaluation/temporal_backtest_report.md`
