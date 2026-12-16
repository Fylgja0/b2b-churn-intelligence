# ML Data Readiness & Point-in-Time Audit Report

## 1. Readiness Decisions

- **Exploratory Research Status:** `allowed_with_constraints`
- **Production Candidate Status (General Models):** `blocked`
- **Billing Feature Eligibility:** `restricted_to_subset_only` (population-wide eligible: `False`)
- **Source Coverage Independently Verified:** `False`
- **Independent External Holdout Available:** `False`

### Blocking Reasons (Production Candidate)
- source_coverage.independently_verified is false: label observability through cutoff is declared by source rather than independently verified.
- No untouched independent external holdout exists; existing 2024 cohort was reused across prior experiments.
- Model features lack independent source reliability or historical snapshot verification: region, region_missing_flag, segment, acquisition_channel, account_age_days_at_t0, subscription_tenure_days_at_t0, subscription_start_month, plan_name

### Billing Feature Eligibility Note
- Billing records cover 120/2000 (6.00%) subscriptions; they are restricted to a subset and do not support population-wide billing features, though non-billing models are not blocked by billing coverage alone.

### Exploratory Research Constraints
- Use training-only CV for feature/model exploration; do not treat 2024 cohort as an independent holdout.
- Do not generalize billing features from the covered subset to the full population.
- Distinguish T0-bounded date derivation from independent source event reliability in all reports.

## 2. Billing Coverage & Sorted-ID Rank Summary (Descriptive)

- **Invoices:** `120/2000` (`6.00%`), rank span `0`–`119`, leading-block ratio `100.00%`, heuristic ID-order concentrated: `True`
- **Payments (joined via invoices):** `118/2000` (`5.90%`), rank span `0`–`117`, leading-block ratio `100.00%`, heuristic ID-order concentrated: `True`
- *Lexicographical subscription_id ordering is not verified to represent actual source creation order; heuristic concentration is not proof of causality or selection bias.*

| Cohort T0 | Eligible Subs | Invoices <= T0 | Sub Invoice Coverage | Payments <= T0 | Sub Payment Coverage |
|---|---:|---:|---:|---:|---:|
| 2023-12-31 | 660 | 210 | 33/660 (5.00%) | 202 | 30/660 (4.55%) |
| 2024-12-31 | 1242 | 917 | 78/1242 (6.28%) | 946 | 76/1242 (6.12%) |

## 3. Feature Point-in-Time Derivation vs Source Event Reliability

| Feature | Manifest Claim | Point-in-Time Derivation | Source Event Reliability |
|---|---|---|---|
| `region` | `assumed` | `not_date_anchored_static_attribute` | `unverified_without_historical_snapshot` |
| `region_missing_flag` | `assumed` | `not_date_anchored_static_attribute` | `unverified_without_historical_snapshot` |
| `segment` | `assumed` | `not_date_anchored_static_attribute` | `unverified_without_historical_snapshot` |
| `acquisition_channel` | `verified` | `not_date_anchored_static_attribute` | `unverified_without_historical_snapshot` |
| `account_age_days_at_t0` | `verified` | `verified_from_t0_bounded_source_date` | `unverified_source_capture` |
| `subscription_tenure_days_at_t0` | `verified` | `verified_from_t0_bounded_source_date` | `unverified_source_capture` |
| `subscription_start_month` | `verified` | `verified_from_t0_bounded_source_date` | `unverified_source_capture` |
| `plan_name` | `assumed` | `not_date_anchored_static_attribute` | `unverified_without_historical_snapshot` |

## 4. Temporal Density Across Declared Coverage Window

| Date Column | Valid | Missing | Min Date | Max Date | Days Before Declared End | Trailing Zero Quarters | Interior Zero Quarters |
|---|---:|---:|---|---|---:|---|---|
| `accounts.created_at` | 1999 | 1 | 2023-01-01 | 2025-09-30 | 92 | 2025Q4 | None |
| `subscriptions.started_at` | 1999 | 1 | 2023-01-08 | 2025-10-25 | 67 | None | None |
| `subscriptions.ended_at` | 410 | 1590 | 2023-04-26 | 2025-12-30 | 1 | None | None |
| `invoices.invoice_date` | 1999 | 1 | 2023-01-21 | 2025-12-28 | 3 | None | None |
| `payments.attempted_at` | 1999 | 1 | 2023-01-24 | 2025-12-27 | 4 | None | None |
