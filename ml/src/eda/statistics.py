"""
Statistical Analysis Helpers for Exploratory Data Analysis (EDA).

Provides reproducible, deterministic functions for:
1. Descriptive statistics on business-meaningful numeric variables.
2. IQR-based outlier detection (diagnostic only; never drops or clips rows).
3. Pearson and Spearman correlation analyses with strict exclusion of ID,
   target, target-leakage, billing-subset, and constant/zero-variance columns.
4. Data quality summary integrating cleaning and validation artifacts.
"""

from __future__ import annotations

import json
import math
from pathlib import Path
from typing import Any, Dict, Iterable, List, Optional

import numpy as np
import pandas as pd

DEFAULT_DESCRIPTIVE_COLUMNS: List[str] = [
    "mrr",
    "seats",
    "additional_seats",
    "monthly_price",
    "included_seats",
    "tenure_days",
]

DEFAULT_CORRELATION_FEATURE_COLUMNS: List[str] = [
    "mrr",
    "seats",
    "additional_seats",
    "monthly_price",
    "included_seats",
]

DEFAULT_TARGET_COLUMNS: List[str] = ["churn"]

DEFAULT_LEAKAGE_COLUMNS: List[str] = ["tenure_days"]

DEFAULT_BILLING_SUBSET_COLUMNS: List[str] = [
    "total_invoices",
    "paid_invoices_count",
    "open_invoices_count",
    "void_invoices_count",
    "total_amount_billed",
    "total_amount_paid",
    "total_payment_attempts",
    "total_payment_failures",
    "total_payment_successes",
    "payment_failure_rate",
]

COLUMN_LABELS_TR: Dict[str, str] = {
    "mrr": "MRR ($)",
    "seats": "Koltuk Sayısı",
    "additional_seats": "Ek Koltuk Sayısı",
    "monthly_price": "Aylık Liste Fiyatı ($)",
    "included_seats": "Dahil Koltuk Sayısı",
    "tenure_days": "Abonelik Süresi (Gün)",
    "churn": "Churn (Hedef)",
}


def is_identifier_column(column_name: str) -> bool:
    """Return True if a column name represents an identifier (e.g., id, *_id)."""
    normalized = column_name.strip().lower()
    return normalized == "id" or normalized.endswith("_id")


def _safe_float(value: Any, decimals: int = 4) -> Optional[float]:
    """Convert numeric value to a rounded JSON-safe float, or None if NaN/Inf."""
    if value is None:
        return None
    try:
        numeric = float(value)
    except (TypeError, ValueError):
        return None
    if math.isnan(numeric) or math.isinf(numeric):
        return None
    return round(numeric, decimals)


def _resolve_numeric_columns(
    df: pd.DataFrame,
    columns: Optional[Iterable[str]],
    exclude_ids: bool = True,
) -> List[str]:
    """Resolve requested columns or auto-select numeric non-boolean columns."""
    if columns is not None:
        selected = [col for col in columns if col in df.columns]
    else:
        selected = [
            col
            for col in df.columns
            if pd.api.types.is_numeric_dtype(df[col]) and not pd.api.types.is_bool_dtype(df[col])
        ]
    if exclude_ids:
        selected = [col for col in selected if not is_identifier_column(col)]
    return selected


def _to_finite_numeric(series: pd.Series) -> pd.Series:
    """Coerce a series to numeric and convert +/-inf values to NaN so statistics remain finite."""
    numeric = pd.to_numeric(series, errors="coerce")
    return numeric.replace([np.inf, -np.inf], np.nan)


def compute_descriptive_statistics(
    df: pd.DataFrame,
    columns: Optional[Iterable[str]] = None,
) -> Dict[str, Dict[str, Any]]:
    """
    Compute descriptive statistics for business-meaningful numeric variables.

    Returns a dictionary keyed by column name containing:
    count, missing_count, missing_pct, mean, median, std, min, q1, q3, max.
    Infinite values (+/-inf) are coerced to NaN before aggregation.
    """
    total_rows = int(len(df))
    target_cols = _resolve_numeric_columns(
        df,
        columns if columns is not None else [c for c in DEFAULT_DESCRIPTIVE_COLUMNS if c in df.columns],
        exclude_ids=True,
    )

    results: Dict[str, Dict[str, Any]] = {}
    for col in target_cols:
        numeric_series = _to_finite_numeric(df[col])
        valid = numeric_series.dropna()
        valid_count = int(len(valid))
        missing_count = int(total_rows - valid_count)
        missing_pct = round((missing_count / total_rows) * 100.0, 2) if total_rows > 0 else 0.0

        if valid_count == 0:
            results[col] = {
                "label_tr": COLUMN_LABELS_TR.get(col, col),
                "count": 0,
                "missing_count": missing_count,
                "missing_pct": missing_pct,
                "mean": None,
                "median": None,
                "std": None,
                "min": None,
                "q1": None,
                "q3": None,
                "max": None,
            }
            continue

        std_val = float(valid.std(ddof=1)) if valid_count >= 2 else 0.0
        results[col] = {
            "label_tr": COLUMN_LABELS_TR.get(col, col),
            "count": valid_count,
            "missing_count": missing_count,
            "missing_pct": missing_pct,
            "mean": _safe_float(valid.mean(), 2),
            "median": _safe_float(valid.median(), 2),
            "std": _safe_float(std_val, 2),
            "min": _safe_float(valid.min(), 2),
            "q1": _safe_float(valid.quantile(0.25), 2),
            "q3": _safe_float(valid.quantile(0.75), 2),
            "max": _safe_float(valid.max(), 2),
        }

    return results


def compute_iqr_outlier_analysis(
    df: pd.DataFrame,
    columns: Optional[Iterable[str]] = None,
    iqr_multiplier: float = 1.5,
) -> Dict[str, Any]:
    """
    Identify outliers using the IQR method (Q1 - 1.5*IQR, Q3 + 1.5*IQR).

    Diagnostic only: never removes, clips, or mutates data. Outliers must be
    evaluated in business context (e.g., Enterprise tier pricing and seats).
    """
    total_rows = int(len(df))
    target_cols = _resolve_numeric_columns(
        df,
        columns if columns is not None else [c for c in DEFAULT_DESCRIPTIVE_COLUMNS if c in df.columns],
        exclude_ids=True,
    )

    variables: Dict[str, Dict[str, Any]] = {}
    for col in target_cols:
        numeric_series = _to_finite_numeric(df[col])
        valid = numeric_series.dropna()
        valid_count = int(len(valid))

        if valid_count == 0:
            variables[col] = {
                "label_tr": COLUMN_LABELS_TR.get(col, col),
                "count": 0,
                "q1": None,
                "q3": None,
                "iqr": None,
                "lower_bound": None,
                "upper_bound": None,
                "lower_outlier_count": 0,
                "upper_outlier_count": 0,
                "outlier_count": 0,
                "outlier_pct": 0.0,
                "outlier_pct_of_total_rows": 0.0,
                "is_zero_iqr": False,
            }
            continue

        q1 = float(valid.quantile(0.25))
        q3 = float(valid.quantile(0.75))
        iqr = q3 - q1
        lower_bound = q1 - iqr_multiplier * iqr
        upper_bound = q3 + iqr_multiplier * iqr

        lower_outliers = int((valid < lower_bound).sum())
        upper_outliers = int((valid > upper_bound).sum())
        outlier_count = lower_outliers + upper_outliers
        outlier_pct = round((outlier_count / valid_count) * 100.0, 2) if valid_count > 0 else 0.0
        outlier_pct_total = round((outlier_count / total_rows) * 100.0, 2) if total_rows > 0 else 0.0

        variables[col] = {
            "label_tr": COLUMN_LABELS_TR.get(col, col),
            "count": valid_count,
            "q1": _safe_float(q1, 2),
            "q3": _safe_float(q3, 2),
            "iqr": _safe_float(iqr, 2),
            "lower_bound": _safe_float(lower_bound, 2),
            "upper_bound": _safe_float(upper_bound, 2),
            "lower_outlier_count": lower_outliers,
            "upper_outlier_count": upper_outliers,
            "outlier_count": outlier_count,
            "outlier_pct": outlier_pct,
            "outlier_pct_of_total_rows": outlier_pct_total,
            "is_zero_iqr": bool(iqr == 0.0),
        }

    return {
        "method": "IQR",
        "iqr_multiplier": iqr_multiplier,
        "action_taken": "diagnostic_only_no_removal_or_clipping",
        "business_context_note": (
            "IQR sınırları dışında kalan gözlemler otomatik olarak silinmemiş veya kırpılmamıştır. "
            "B2B SaaS yapısında Scale ve Enterprise paketleri ile yüksek ek koltuk talepleri "
            "doğal olarak dağılımın üst kuyruğunda yer alır; bu nedenle aykırı değerler hatalı veri "
            "olarak değil, iş bağlamı içinde değerlendirilmelidir."
        ),
        "variables": variables,
    }


def _corr_matrix_to_dict(corr_df: pd.DataFrame) -> Dict[str, Dict[str, Optional[float]]]:
    """Serialize a correlation DataFrame to a nested dict with JSON-safe floats."""
    result: Dict[str, Dict[str, Optional[float]]] = {}
    for row_col in corr_df.index:
        result[str(row_col)] = {
            str(col_name): _safe_float(corr_df.loc[row_col, col_name], 4)
            for col_name in corr_df.columns
        }
    return result


def compute_correlation_analysis(
    df: pd.DataFrame,
    feature_columns: Optional[Iterable[str]] = None,
    target_columns: Optional[Iterable[str]] = None,
    leakage_columns: Optional[Iterable[str]] = None,
    billing_subset_columns: Optional[Iterable[str]] = None,
) -> Dict[str, Any]:
    """
    Compute Pearson and Spearman correlation analyses on numeric features.

    Strictly excludes identifier columns, target columns, target-leakage columns,
    billing-subset-only columns, and constant/zero-variance columns from the
    feature-to-feature correlation matrices. Evaluates target/leakage variables
    separately with explicit leakage warnings.
    """
    target_set = set(target_columns if target_columns is not None else DEFAULT_TARGET_COLUMNS)
    leakage_set = set(leakage_columns if leakage_columns is not None else DEFAULT_LEAKAGE_COLUMNS)
    billing_set = set(billing_subset_columns if billing_subset_columns is not None else DEFAULT_BILLING_SUBSET_COLUMNS)

    id_columns_excluded = [col for col in df.columns if is_identifier_column(col)]
    target_columns_excluded = [col for col in df.columns if col in target_set]
    leakage_columns_excluded = [col for col in df.columns if col in leakage_set]
    billing_subset_excluded = [col for col in df.columns if col in billing_set]

    if feature_columns is not None:
        candidate_features = [
            col
            for col in feature_columns
            if col in df.columns
            and not is_identifier_column(col)
            and col not in target_set
            and col not in leakage_set
            and col not in billing_set
        ]
    else:
        default_present = [c for c in DEFAULT_CORRELATION_FEATURE_COLUMNS if c in df.columns]
        if default_present:
            candidate_features = [
                col
                for col in default_present
                if not is_identifier_column(col)
                and col not in target_set
                and col not in leakage_set
                and col not in billing_set
            ]
        else:
            candidate_features = [
                col
                for col in df.columns
                if pd.api.types.is_numeric_dtype(df[col])
                and not pd.api.types.is_bool_dtype(df[col])
                and not is_identifier_column(col)
                and col not in target_set
                and col not in leakage_set
                and col not in billing_set
            ]

    numeric_frame = pd.DataFrame(index=df.index)
    constant_columns_excluded: List[str] = []
    empty_columns_excluded: List[str] = []
    analyzed_features: List[str] = []

    for col in candidate_features:
        series = _to_finite_numeric(df[col])
        valid = series.dropna()
        if len(valid) == 0:
            empty_columns_excluded.append(col)
            continue
        if valid.nunique() <= 1 or float(valid.std(ddof=0)) == 0.0:
            constant_columns_excluded.append(col)
            continue
        numeric_frame[col] = series
        analyzed_features.append(col)

    missing_value_impact: Dict[str, Dict[str, Any]] = {}
    for col in analyzed_features:
        missing_cnt = int(numeric_frame[col].isna().sum())
        missing_value_impact[col] = {
            "valid_count": int(len(df) - missing_cnt),
            "missing_count": missing_cnt,
            "missing_pct": round((missing_cnt / len(df)) * 100.0, 2) if len(df) > 0 else 0.0,
        }

    pairwise_n: Dict[str, Dict[str, int]] = {}
    for col_a in analyzed_features:
        pairwise_n[col_a] = {}
        for col_b in analyzed_features:
            valid_pairs = int(numeric_frame[[col_a, col_b]].dropna().shape[0])
            pairwise_n[col_a][col_b] = valid_pairs

    if len(analyzed_features) >= 2 and len(df) >= 2:
        pearson_df = numeric_frame[analyzed_features].corr(method="pearson")
        spearman_df = numeric_frame[analyzed_features].corr(method="spearman")
        pearson_matrix = _corr_matrix_to_dict(pearson_df)
        spearman_matrix = _corr_matrix_to_dict(spearman_df)
    else:
        pearson_matrix = {col: {col: None} for col in analyzed_features}
        spearman_matrix = {col: {col: None} for col in analyzed_features}

    # Separate evaluation of target and leakage variables (explicitly NOT mixed into feature matrix)
    leakage_and_target_assessment: Dict[str, Any] = {}
    if "churn" in df.columns:
        churn_series = _to_finite_numeric(df["churn"])
        if churn_series.dropna().nunique() > 1:
            feature_vs_target: Dict[str, Dict[str, Any]] = {}
            for col in analyzed_features:
                pair_df = pd.DataFrame({"x": numeric_frame[col], "y": churn_series}).dropna()
                if len(pair_df) >= 2 and pair_df["x"].nunique() > 1 and pair_df["y"].nunique() > 1:
                    feature_vs_target[col] = {
                        "pairwise_n": int(len(pair_df)),
                        "pearson": _safe_float(pair_df["x"].corr(pair_df["y"], method="pearson"), 4),
                        "spearman": _safe_float(pair_df["x"].corr(pair_df["y"], method="spearman"), 4),
                    }
                else:
                    feature_vs_target[col] = {
                        "pairwise_n": int(len(pair_df)),
                        "pearson": None,
                        "spearman": None,
                    }
            leakage_and_target_assessment["features_vs_target_churn"] = {
                "warning": (
                    "Bu bölüm yalnızca keşifsel (EDA) amaçlı hedef değişken ilişkisini gösterir; "
                    "özellikler arası korelasyon matrisinden ayrı tutulmuştur. Korelasyon nedensellik değildir."
                ),
                "correlations": feature_vs_target,
            }

        for leak_col in leakage_columns_excluded:
            leak_series = _to_finite_numeric(df[leak_col])
            pair_df = pd.DataFrame({"x": leak_series, "y": churn_series}).dropna()
            if len(pair_df) >= 2 and pair_df["x"].nunique() > 1 and pair_df["y"].nunique() > 1:
                leak_pearson = _safe_float(pair_df["x"].corr(pair_df["y"], method="pearson"), 4)
                leak_spearman = _safe_float(pair_df["x"].corr(pair_df["y"], method="spearman"), 4)
            else:
                leak_pearson = None
                leak_spearman = None
            leakage_and_target_assessment[f"leakage_variable_{leak_col}_vs_churn"] = {
                "pairwise_n": int(len(pair_df)),
                "pearson": leak_pearson,
                "spearman": leak_spearman,
                "leakage_warning": (
                    f"'{leak_col}' değişkeni iptal edilen aboneliklerde ended_at tarihini kullandığı için "
                    "hedef sızıntısı (target leakage) içerir. Modelleme özellik korelasyon matrisinden hariç tutulmuştur."
                ),
            }

    return {
        "analyzed_features": analyzed_features,
        "excluded_columns": {
            "id_columns": id_columns_excluded,
            "target_columns": target_columns_excluded,
            "leakage_columns": leakage_columns_excluded,
            "billing_subset_columns": billing_subset_excluded,
            "constant_columns": constant_columns_excluded,
            "empty_columns": empty_columns_excluded,
        },
        "missing_value_handling": "pairwise_complete_observations",
        "missing_value_impact": missing_value_impact,
        "pairwise_n": pairwise_n,
        "pearson_matrix": pearson_matrix,
        "spearman_matrix": spearman_matrix,
        "target_and_leakage_assessment": leakage_and_target_assessment,
        "causality_disclaimer": (
            "Pearson doğrusal, Spearman ise monotonik sıra ilişkisini ölçer. "
            "Korelasyon katsayıları istatistiksel birlikteliği gösterir; hiçbir koşulda nedensellik (causation) anlamına gelmez."
        ),
    }


def summarize_data_quality(
    df: pd.DataFrame,
    tables: Dict[str, pd.DataFrame],
    cleaning_summary_path: Optional[Path] = None,
    validation_report_path: Optional[Path] = None,
) -> Dict[str, Any]:
    """
    Build a consolidated data quality summary preserving verified findings from
    cleaning, validation, and data readiness audits.
    """
    duplicates_removed_by_table: Dict[str, int] = {}
    if cleaning_summary_path is not None and cleaning_summary_path.exists():
        with open(cleaning_summary_path, "r", encoding="utf-8") as f:
            cleaning_data = json.load(f)
        for table_name, table_info in cleaning_data.items():
            if isinstance(table_info, dict) and "duplicates_removed" in table_info:
                duplicates_removed_by_table[table_name] = int(table_info["duplicates_removed"])

    validation_summary: Optional[Dict[str, Any]] = None
    if validation_report_path is not None and validation_report_path.exists():
        with open(validation_report_path, "r", encoding="utf-8") as f:
            val_data = json.load(f)
        validation_summary = {
            "all_passed": bool(val_data.get("all_passed", False)),
            "total_checks": int(val_data.get("total_checks", 0)),
            "passed_checks": int(val_data.get("passed_checks", 0)),
            "failed_checks": int(val_data.get("failed_checks", 0)),
        }

    total_rows = int(len(df))
    missing_region_count = int(df["region"].isna().sum()) if "region" in df.columns else 0
    missing_ended_at_count = int(df["ended_at"].isna().sum()) if "ended_at" in df.columns else 0
    active_count = int((df["status"] == "active").sum()) if "status" in df.columns else 0
    invoiced_count = int(df["has_billing_data"].sum()) if "has_billing_data" in df.columns else 0
    payment_count = int(df["has_payment_data"].sum()) if "has_payment_data" in df.columns else 0

    return {
        "total_rows": total_rows,
        "duplicates_removed_by_table": duplicates_removed_by_table,
        "missing_region_count": missing_region_count,
        "missing_region_pct": round((missing_region_count / total_rows) * 100.0, 2) if total_rows > 0 else 0.0,
        "active_subscriptions_count": active_count,
        "empty_ended_at_count": missing_ended_at_count,
        "empty_ended_at_meaning": (
            "Aktif aboneliklerde ended_at sütununun boş (NULL) olması eksik veri değil, "
            "aboneliğin veri kesim tarihi (2025-12-31) itibarıyla hâlâ aktif olduğunu gösteren yapısal bir durumdur."
        ),
        "invoice_covered_subscriptions": invoiced_count,
        "invoice_coverage_pct": round((invoiced_count / total_rows) * 100.0, 2) if total_rows > 0 else 0.0,
        "payment_covered_subscriptions": payment_count,
        "payment_coverage_pct": round((payment_count / total_rows) * 100.0, 2) if total_rows > 0 else 0.0,
        "validation_checks_summary": validation_summary,
        "research_vs_production_distinction": (
            "Veri seti keşifsel araştırma ve tarihsel simülasyon analizi için kısıtları belgelenerek "
            "kullanılabilir durumdadır (allowed_with_constraints); ancak bağımsız dış doğrulama seti "
            "bulunmaması, tarihsel öznitelik anlık görüntülerinin olmaması ve fatura verisinin yalnızca "
            "%6.0 kapsamda kalması nedeniyle genel üretim modeli eğitimi için yeterli değildir (blocked)."
        ),
    }
