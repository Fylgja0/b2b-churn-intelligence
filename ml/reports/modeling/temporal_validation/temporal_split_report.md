# B2B Churn Intelligence — Account-Disjoint Temporal Backtest Split Report

> [!WARNING]
> **Methodological Framing — Account-Disjoint Temporal Backtest (Not Independent External Holdout)**:
> This split is an account-disjoint temporal backtest, NOT an untouched independent holdout. The 2024-12-31 cohort was already used in previous random-CV experiments, so this temporal split does not establish independent external validation.

## 1. Temporal Windows & Cutoff Verification

| Split | Observation Date ($T_0$) | Selected Horizon | Label Window End (Inclusive) | Declared Cutoff | Window Valid |
|---|:---:|:---:|:---:|:---:|:---:|
| Training | `2023-12-31` | 365 days | `2024-12-30` | `2025-12-31` | Yes (`< test T0`) |
| Testing | `2024-12-31` | 365 days | `2025-12-31` | `2025-12-31` | Yes (`<= cutoff`) |

### All Target Horizons Temporal Separation Verification

| Target Column | Horizon | Train Window End (Inclusive) | Test Window End (Inclusive) | Train Ends Before Test $T_0$ | Within Declared Cutoff |
|---|:---:|:---:|:---:|:---:|:---:|
| `target_churn_90d` | 90 days | `2024-03-30` | `2025-03-31` | Yes (`< test T0`) | Yes (`<= cutoff`) |
| `target_churn_180d` | 180 days | `2024-06-28` | `2025-06-29` | Yes (`< test T0`) | Yes (`<= cutoff`) |
| `target_churn_365d` | 365 days | `2024-12-30` | `2025-12-31` | Yes (`< test T0`) | Yes (`<= cutoff`) |

- **Selected Primary Target**: `target_churn_365d`
- **All Emitted Horizons Temporally Valid**: `true`
- **Target Definition**: `1` if `T0 < ended_at <= window_end_date` else `0` (missing `ended_at` is treated as negative under the declared cutoff observability assumption; never classified as unknown).
- **Temporal Separation Check**: Every emitted training label window ends strictly before test observation date (`2024-12-31`), and every training/test window ends on or before declared cutoff (`2025-12-31`).

## 2. Cohort Construction & Account-Disjoint Exclusion

| Metric | Count |
|---|---:|
| Training Cohort Rows (`T0 = 2023-12-31`) | 660 |
| Full Test Cohort Rows Before Exclusion (`T0 = 2024-12-31`) | 1,242 |
| Shared Accounts Identified & Excluded from Test | 532 |
| Test Rows Removed via Account Exclusion | 532 |
| **Final Account-Disjoint Test Cohort Rows** | **710** |
| Remaining `account_id` Overlap Between Train and Final Test | 0 |
| Remaining `subscription_id` Overlap Between Train and Final Test | 0 |

## 3. Target Class Distributions

Selected target: `target_churn_365d`

| Split | Total Rows | Positives (Churn = 1) | Negatives (Retained = 0) | Positive Rate (%) |
|---|---:|---:|---:|---:|
| Training (`2023-12-31`) | 660 | 128 | 532 | 19.39% |
| Full Test Before Exclusion (`2024-12-31`) | 1,242 | 182 | 1,060 | 14.65% |
| **Final Account-Disjoint Test (`2024-12-31`)** | **710** | **129** | **581** | **18.17%** |

## 4. Schema & Leakage Guardrails

- **Schemas Match Across Train & Test**: `true` (13 total columns)
- **Metadata Identifiers (Never Model Features)**: `subscription_id`, `account_id`
- **Feature Columns (8)**: `region`, `region_missing_flag`, `segment`, `acquisition_channel`, `account_age_days_at_t0`, `subscription_tenure_days_at_t0`, `subscription_start_month`, `plan_name`
- **Target Columns (3)**: `target_churn_90d`, `target_churn_180d`, `target_churn_365d`
- **Status / `ended_at` Consistency**: Verified `0` logical inconsistencies in both snapshots.

## 5. Source Coverage & Label Observability Assumption

- **Declared Coverage Window**: `2023-01-01` to `2025-12-31`
- **Coverage Basis**: `declared_by_source`
- **Independently Verified**: `false`
- **Observed Max `started_at`**: `2025-10-25`
- **Observed Max `ended_at`**: `2025-12-30`

> [!IMPORTANT]
> **Observability Assumption**:
> Negative churn labels (ended_at IS NULL or ended_at > window_end_date) assume complete event capture through declared cutoff date 2025-12-31 without right-censoring unobserved cancellations. This assumption has not been independently verified.

## 6. Generated Artifacts & Reproducibility Fingerprints

- **Source Tables Directory**: `ml/data/processed/tables`
- **Training Dataset CSV**: `ml/data/processed/temporal_validation/train_dataset.csv`
  - SHA-256: `2b8c5a7db032517c6af72752af26ec5c8359bd4b5590679b9b065be6be3f1a8b`
- **Test Dataset CSV**: `ml/data/processed/temporal_validation/test_dataset.csv`
  - SHA-256: `7429c56fa952de7ac620a7e2eaf41b972d84cbb2002735e9b55aa7355b120e7d`
- **Summary JSON**: `ml/reports/modeling/temporal_validation/temporal_split_summary.json`
- **Markdown Report**: `ml/reports/modeling/temporal_validation/temporal_split_report.md`
