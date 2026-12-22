"""
Reproducible Account-Disjoint Temporal Validation Split Builder.

Constructs a temporal backtest split by reusing `FeaturePipeline` directly:
  - Training snapshot anchored at `train_observation_date` (default: 2023-12-31)
  - Testing snapshot anchored at `test_observation_date` (default: 2024-12-31)
  - Prediction horizon: 365 days (within declared cutoff 2025-12-31)
  - Account-disjoint exclusion: every test row whose `account_id` appears in
    training is removed, guaranteeing zero account and subscription overlap.

Methodological framing:
  This split is an **account-disjoint temporal backtest**, NOT an untouched
  independent external holdout. The 2024 cohort was previously used in random-CV
  experiments, so this evaluation tests temporal generalization under strict
  account disjointness rather than independent external validation.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import logging
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any

import pandas as pd

from ml.src.features.build_features import (
    DATASET_CUTOFF_DATE,
    DEFAULT_PROCESSED_TABLES_DIR,
    ML_DIR,
    PREDICTION_HORIZONS_DAYS,
    FeaturePipeline,
    to_relative_path,
)

logger = logging.getLogger(__name__)

DEFAULT_TRAIN_OBSERVATION_DATE = "2023-12-31"
DEFAULT_TEST_OBSERVATION_DATE = "2024-12-31"
DEFAULT_CUTOFF_DATE = DATASET_CUTOFF_DATE
DEFAULT_HORIZON_DAYS = 365

DEFAULT_TEMPORAL_OUTPUT_DIR = ML_DIR / "data" / "processed" / "temporal_validation"
DEFAULT_TEMPORAL_REPORTS_DIR = ML_DIR / "reports" / "modeling" / "temporal_validation"

EVALUATION_TYPE = "account_disjoint_temporal_backtest"
METHODOLOGY_NOTE = (
    "This split is an account-disjoint temporal backtest, NOT an untouched independent holdout. "
    "The 2024-12-31 cohort was already used in previous random-CV experiments, so this temporal "
    "split does not establish independent external validation."
)


@dataclass(frozen=True)
class TemporalSplitConfig:
    """Configuration for building an account-disjoint temporal validation split."""

    tables_dir: Path = DEFAULT_PROCESSED_TABLES_DIR
    output_dir: Path = DEFAULT_TEMPORAL_OUTPUT_DIR
    reports_dir: Path = DEFAULT_TEMPORAL_REPORTS_DIR
    train_observation_date: str = DEFAULT_TRAIN_OBSERVATION_DATE
    test_observation_date: str = DEFAULT_TEST_OBSERVATION_DATE
    cutoff_date: str = DEFAULT_CUTOFF_DATE
    horizon_days: int = DEFAULT_HORIZON_DAYS
    horizons_days: tuple[int, ...] = tuple(PREDICTION_HORIZONS_DAYS)


@dataclass
class TemporalSplitResult:
    """In-memory and persisted result of the temporal validation split builder."""

    train_dataset: pd.DataFrame
    test_dataset: pd.DataFrame
    summary: dict[str, Any]
    report_markdown: str


def compute_file_sha256(path: Path) -> str:
    """Compute a deterministic SHA-256 hex digest of a file's raw bytes."""
    hasher = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            hasher.update(chunk)
    return hasher.hexdigest()


def _compute_dataframe_csv_sha256(df: pd.DataFrame) -> str:
    """Compute SHA-256 hex digest of a DataFrame's deterministic CSV serialization."""
    csv_bytes = df.to_csv(index=False).encode("utf-8")
    return hashlib.sha256(csv_bytes).hexdigest()


def validate_temporal_dates(
    train_observation_date: str,
    test_observation_date: str,
    cutoff_date: str,
    horizon_days: int,
) -> tuple[str, str]:
    """
    Validate temporal ordering and label window boundaries.

    Enforces:
    1. `horizon_days > 0`
    2. `train_observation_date < test_observation_date < cutoff_date`
    3. Training label window ends strictly before `test_observation_date`
    4. Both training and test label windows end on or before `cutoff_date`
    """
    if horizon_days <= 0:
        raise ValueError(f"horizon_days must be positive, got {horizon_days}.")

    train_t0_dt = pd.to_datetime(train_observation_date)
    test_t0_dt = pd.to_datetime(test_observation_date)
    cutoff_dt = pd.to_datetime(cutoff_date)

    if train_t0_dt >= test_t0_dt:
        raise ValueError(
            f"Invalid date ordering: train_observation_date ({train_observation_date}) "
            f"must be strictly before test_observation_date ({test_observation_date})."
        )

    if test_t0_dt >= cutoff_dt:
        raise ValueError(
            f"Invalid date ordering: test_observation_date ({test_observation_date}) "
            f"must be strictly before cutoff_date ({cutoff_date})."
        )

    train_window_end_dt = train_t0_dt + pd.Timedelta(days=horizon_days)
    test_window_end_dt = test_t0_dt + pd.Timedelta(days=horizon_days)

    if train_window_end_dt >= test_t0_dt:
        raise ValueError(
            f"Training {horizon_days}d label window ends at "
            f"{train_window_end_dt.strftime('%Y-%m-%d')}, which overlaps or reaches "
            f"test_observation_date ({test_observation_date}). "
            f"Training label window must end strictly before test T0."
        )

    if train_window_end_dt > cutoff_dt:
        raise ValueError(
            f"Training {horizon_days}d label window ends at "
            f"{train_window_end_dt.strftime('%Y-%m-%d')}, exceeding declared cutoff ({cutoff_date})."
        )

    if test_window_end_dt > cutoff_dt:
        raise ValueError(
            f"Test {horizon_days}d label window ends at "
            f"{test_window_end_dt.strftime('%Y-%m-%d')}, exceeding declared cutoff ({cutoff_date})."
        )

    return (
        train_window_end_dt.strftime("%Y-%m-%d"),
        test_window_end_dt.strftime("%Y-%m-%d"),
    )


def _compute_binary_class_summary(series: pd.Series) -> dict[str, Any]:
    """Compute positive count, negative count, total, and positive rate (%) for a binary target."""
    total = int(len(series))
    positive_count = int(series.sum())
    negative_count = total - positive_count
    positive_rate_pct = round(float(positive_count / total * 100.0), 2) if total > 0 else 0.0
    return {
        "total": total,
        "positive_count": positive_count,
        "negative_count": negative_count,
        "positive_rate_pct": positive_rate_pct,
    }


def _verify_both_classes_present(series: pd.Series, split_name: str, target_col: str) -> None:
    """Verify that both binary classes (0 and 1) exist in the selected target."""
    if series.empty:
        raise ValueError(f"{split_name} dataset is empty; cannot validate target '{target_col}'.")
    unique_values = set(series.dropna().astype(int).unique())
    if unique_values != {0, 1}:
        raise ValueError(
            f"{split_name} target '{target_col}' must contain both classes {{0, 1}}, "
            f"found {sorted(unique_values)}."
        )


def render_temporal_split_report(summary: dict[str, Any]) -> str:
    """Render a comprehensive Turkish Markdown report for the account-disjoint temporal backtest split."""
    train_dist = summary["train_target_distribution"]
    test_dist = summary["test_target_distribution"]
    full_test_dist = summary["full_test_target_distribution"]
    coverage = summary["source_coverage"]
    schema = summary["schema"]
    fingerprints = summary["dataset_fingerprints"]
    paths = summary["output_paths"]
    overlap = summary["overlap_checks"]
    horizon = summary["prediction_horizon_days"]
    target_col = summary["selected_target"]
    prediction_horizons = summary.get("prediction_horizons", {})

    horizon_verification_rows = []
    for h_key, h_info in prediction_horizons.items():
        train_valid = "Evet (`< test T0`)" if h_info["train_window_before_test_t0"] else "Hayır"
        cutoff_valid = "Evet (`<= kesim tarihi`)" if h_info["within_declared_cutoff"] else "Hayır"
        horizon_verification_rows.append(
            f"| `{h_info['target_column']}` | {h_info['horizon_days']} gün | "
            f"`{h_info['train_window_end_date']}` | `{h_info['test_window_end_date']}` | "
            f"{train_valid} | {cutoff_valid} |"
        )

    methodology_note_tr = (
        f"Bu bölünme, hesap-ayrık zamansal geri test (account-disjoint temporal backtest) kurgusudur; "
        f"dokunulmamış bağımsız bir dış tutma (independent external holdout) **DEĞİLDİR**. "
        f"`{summary['test_observation_date']}` kohortu daha önceki rastgele çapraz doğrulama (random-CV) "
        f"deneylerinde kullanıldığından bu zamansal bölünme bağımsız dış doğrulama sağlamaz."
    )

    observability_note_tr = (
        "Negatif müşteri kaybı (churn) etiketleri (`ended_at IS NULL` veya `ended_at > window_end_date`), "
        f"beyan edilen `{summary['dataset_cutoff_date']}` kesim tarihine kadar gözlemlenmemiş iptallerden "
        "kaynaklı sağdan sansürleme (right-censoring) olmaksızın tüm olayların eksiksiz yakalandığını "
        "varsayar. Bu varsayım bağımsız olarak doğrulanmamıştır."
    )

    lines = [
        "# B2B Churn Intelligence — Hesap-Ayrık Zamansal Geri Test (Account-Disjoint Temporal Backtest) Bölünme Raporu",
        "",
        "> [!WARNING]",
        "> **Metodolojik Çerçeve — Hesap-Ayrık Zamansal Geri Test (Bağımsız Dış Tutma Değildir)**:",
        f"> {methodology_note_tr}",
        "",
        "## 1. Zamansal Pencereler ve Kesim Tarihi Doğrulaması",
        "",
        "| Bölünme | Gözlem Tarihi ($T_0$) | Seçilen Ufuk | Etiket Penceresi Bitişi (Dahil) | Beyan Edilen Kesim Tarihi | Pencere Geçerliliği |",
        "|---|:---:|:---:|:---:|:---:|:---:|",
        f"| Eğitim (Train) | `{summary['train_observation_date']}` | {horizon} gün | `{summary['train_window_end_date']}` | `{summary['dataset_cutoff_date']}` | Evet (`< test T0`) |",
        f"| Test | `{summary['test_observation_date']}` | {horizon} gün | `{summary['test_window_end_date']}` | `{summary['dataset_cutoff_date']}` | Evet (`<= kesim tarihi`) |",
        "",
        "### Tüm Hedef Ufukları İçin Zamansal Ayrım Doğrulaması",
        "",
        "| Hedef Sütunu | Ufuk | Eğitim Penceresi Bitişi (Dahil) | Test Penceresi Bitişi (Dahil) | Eğitim, Test $T_0$ Öncesinde Bitiyor | Beyan Edilen Kesim Tarihi İçinde |",
        "|---|:---:|:---:|:---:|:---:|:---:|",
        *horizon_verification_rows,
        "",
        f"- **Seçilen Birincil Hedef**: `{target_col}`",
        f"- **Üretilen Tüm Ufuklar Zamansal Olarak Geçerli**: `{str(summary.get('all_horizons_temporally_valid', True)).lower()}`",
        "- **Hedef Tanımı**: `T0 < ended_at <= window_end_date` ise `1`, aksi hâlde `0` (eksik `ended_at` değerleri beyan edilen kesim tarihi gözlemlenebilirlik varsayımı altında negatif kabul edilir; hiçbir zaman bilinmeyen olarak sınıflandırılmaz).",
        f"- **Zamansal Ayrım Kontrolü**: Üretilen her eğitim etiket penceresi test gözlem tarihinden (`{summary['test_observation_date']}`) kesin olarak önce sona erer ve her eğitim/test penceresi beyan edilen kesim tarihinde veya öncesinde (`{summary['dataset_cutoff_date']}`) biter.",
        "",
        "## 2. Kohort Oluşturma ve Hesap-Ayrık Dışlama",
        "",
        "| Metrik | Sayı |",
        "|---|---:|",
        f"| Eğitim Kohortu Satır Sayısı (`T0 = {summary['train_observation_date']}`) | {summary['final_train_rows']:,} |",
        f"| Dışlama Öncesi Tam Test Kohortu Satır Sayısı (`T0 = {summary['test_observation_date']}`) | {summary['full_test_cohort_rows']:,} |",
        f"| Tespit Edilen ve Testten Çıkarılan Ortak Hesaplar | {summary['shared_accounts_removed']:,} |",
        f"| Hesap Dışlaması ile Testten Kaldırılan Satırlar | {summary['shared_test_rows_removed']:,} |",
        f"| **Nihai Hesap-Ayrık Test Kohortu Satır Sayısı** | **{summary['final_test_rows']:,}** |",
        f"| Eğitim ve Nihai Test Arasında Kalan `account_id` Çakışması | {overlap['account_id_overlap_count']} |",
        f"| Eğitim ve Nihai Test Arasında Kalan `subscription_id` Çakışması | {overlap['subscription_id_overlap_count']} |",
        "",
        "## 3. Hedef Sınıf Dağılımları",
        "",
        f"Seçilen hedef: `{target_col}`",
        "",
        "| Bölünme | Toplam Satır | Pozitif (Churn = 1) | Negatif (Aktif/Korunan = 0) | Pozitif Oran (%) |",
        "|---|---:|---:|---:|---:|",
        f"| Eğitim (`{summary['train_observation_date']}`) | {train_dist['total']:,} | {train_dist['positive_count']:,} | {train_dist['negative_count']:,} | %{train_dist['positive_rate_pct']:.2f} |",
        f"| Dışlama Öncesi Tam Test (`{summary['test_observation_date']}`) | {full_test_dist['total']:,} | {full_test_dist['positive_count']:,} | {full_test_dist['negative_count']:,} | %{full_test_dist['positive_rate_pct']:.2f} |",
        f"| **Nihai Hesap-Ayrık Test (`{summary['test_observation_date']}`)** | **{test_dist['total']:,}** | **{test_dist['positive_count']:,}** | **{test_dist['negative_count']:,}** | **%{test_dist['positive_rate_pct']:.2f}** |",
        "",
        "## 4. Şema ve Veri Sızıntısı Korumaları",
        "",
        f"- **Eğitim ve Test Şemaları Eşleşiyor**: `{str(schema['schemas_match']).lower()}` (toplam {len(schema['all_columns'])} sütun)",
        "- **Metadata Kimlik Alanları (Model Özelliği Değildir)**: " + ", ".join(f"`{c}`" for c in schema["metadata_columns"]),
        f"- **Özellik Sütunları ({len(schema['feature_columns'])})**: " + ", ".join(f"`{c}`" for c in schema["feature_columns"]),
        f"- **Hedef Sütunları ({len(schema['target_columns'])})**: " + ", ".join(f"`{c}`" for c in schema["target_columns"]),
        "- **`status` / `ended_at` Tutarlılığı**: Her iki anlık görüntüde de `0` mantıksal tutarsızlık doğrulandı.",
        "",
        "## 5. Kaynak Kapsamı ve Etiket Gözlemlenebilirliği Varsayımı",
        "",
        f"- **Beyan Edilen Kapsam Penceresi**: `{coverage['coverage_start_date']}` – `{coverage['coverage_end_date']}`",
        f"- **Kapsam Dayanağı**: `{coverage['coverage_basis']}`",
        f"- **Bağımsız Doğrulandı mı?**: `{str(coverage['independently_verified']).lower()}`",
        f"- **Gözlemlenen En Geç `started_at`**: `{coverage['observed_max_started_at']}`",
        f"- **Gözlemlenen En Geç `ended_at`**: `{coverage['observed_max_ended_at']}`",
        "",
        "> [!IMPORTANT]",
        "> **Gözlemlenebilirlik Varsayımı**:",
        f"> {observability_note_tr}",
        "",
        "## 6. Üretilen Çıktılar ve Tekrarlanabilirlik Parmak İzleri",
        "",
        f"- **Kaynak Tablolar Dizini**: `{paths['source_tables_dir']}`",
        f"- **Eğitim Veri Seti CSV**: `{paths['train_dataset_csv']}`",
        f"  - SHA-256: `{fingerprints['train_dataset_sha256']}`",
        f"- **Test Veri Seti CSV**: `{paths['test_dataset_csv']}`",
        f"  - SHA-256: `{fingerprints['test_dataset_sha256']}`",
        f"- **Özet JSON**: `{paths['summary_json']}`",
        f"- **Markdown Raporu**: `{paths['report_md']}`",
        "",
    ]
    return "\n".join(lines)


def build_temporal_validation_split(
    config: TemporalSplitConfig | None = None,
    tables: dict[str, pd.DataFrame] | None = None,
    write_outputs: bool = True,
) -> TemporalSplitResult:
    """
    Build a reproducible account-disjoint temporal backtest split using `FeaturePipeline`.

    Parameters
    ----------
    config:
        Split configuration (dates, horizons, and output paths). Defaults to
        2023-12-31 train / 2024-12-31 test / 2025-12-31 cutoff / 365d horizon.
    tables:
        Optional pre-loaded cleaned source tables dictionary for in-memory testing.
        If None, tables are loaded from `config.tables_dir` via `FeaturePipeline`.
    write_outputs:
        If True, persists train/test CSVs, summary JSON, and Markdown report.
    """
    cfg = config or TemporalSplitConfig()

    # Step 1: Resolve all emitted prediction horizons and validate EVERY horizon
    horizons_list = list(cfg.horizons_days)
    if cfg.horizon_days not in horizons_list:
        horizons_list = sorted(set(horizons_list + [cfg.horizon_days]))
    selected_target = f"target_churn_{cfg.horizon_days}d"

    horizon_windows: dict[int, tuple[str, str]] = {}
    for h in horizons_list:
        horizon_windows[h] = validate_temporal_dates(
            train_observation_date=cfg.train_observation_date,
            test_observation_date=cfg.test_observation_date,
            cutoff_date=cfg.cutoff_date,
            horizon_days=h,
        )

    train_window_end, test_window_end = horizon_windows[cfg.horizon_days]

    # Step 2: Instantiate FeaturePipeline for train and test snapshots
    train_pipeline = FeaturePipeline(
        tables_dir=cfg.tables_dir,
        observation_date=cfg.train_observation_date,
        cutoff_date=cfg.cutoff_date,
        horizons_days=horizons_list,
    )
    test_pipeline = FeaturePipeline(
        tables_dir=cfg.tables_dir,
        observation_date=cfg.test_observation_date,
        cutoff_date=cfg.cutoff_date,
        horizons_days=horizons_list,
    )

    # Step 3: Load processed source tables once and build both snapshots in memory
    loaded_tables = tables if tables is not None else train_pipeline.load_clean_tables()
    train_build = train_pipeline.build_dataset(tables=loaded_tables)
    test_build = test_pipeline.build_dataset(tables=loaded_tables)

    # Step 4: Verify status/ended_at consistency for both snapshots
    for snap_name, consistency in (
        ("train", train_build.status_ended_at_consistency),
        ("test", test_build.status_ended_at_consistency),
    ):
        if consistency.inconsistencies_found:
            raise ValueError(
                f"Status/ended_at logical inconsistencies detected in {snap_name} snapshot: "
                f"active_with_ended_at={consistency.active_with_ended_at_count}, "
                f"cancelled_with_null_ended_at={consistency.cancelled_with_null_ended_at_count}."
            )

    # Step 5: Verify feature, metadata, and target schemas match between snapshots
    train_manifest = train_pipeline.build_feature_manifest(
        coverage_report=train_build.source_coverage,
        horizon_end_dates=train_build.horizon_end_dates,
        account_age_missing_count=train_build.account_age_missing_count,
    )
    test_manifest = test_pipeline.build_feature_manifest(
        coverage_report=test_build.source_coverage,
        horizon_end_dates=test_build.horizon_end_dates,
        account_age_missing_count=test_build.account_age_missing_count,
    )

    train_meta_cols = [m["name"] for m in train_manifest["metadata_columns"]]
    test_meta_cols = [m["name"] for m in test_manifest["metadata_columns"]]
    train_feat_cols = [f["name"] for f in train_manifest["feature_columns"]]
    test_feat_cols = [f["name"] for f in test_manifest["feature_columns"]]
    train_target_cols = [t["name"] for t in train_manifest["target_columns"]]
    test_target_cols = [t["name"] for t in test_manifest["target_columns"]]

    if train_meta_cols != test_meta_cols:
        raise ValueError(f"Metadata schema mismatch: {train_meta_cols} vs {test_meta_cols}")
    if train_feat_cols != test_feat_cols:
        raise ValueError(f"Feature schema mismatch: {train_feat_cols} vs {test_feat_cols}")
    if train_target_cols != test_target_cols:
        raise ValueError(f"Target schema mismatch: {train_target_cols} vs {test_target_cols}")
    if set(train_meta_cols) & set(train_feat_cols):
        raise ValueError("Identifier metadata columns must never appear in feature_columns.")

    train_df = train_build.modeling_dataset.sort_values(
        by="subscription_id", ascending=True
    ).reset_index(drop=True)
    full_test_df = test_build.modeling_dataset.sort_values(
        by="subscription_id", ascending=True
    ).reset_index(drop=True)

    if list(train_df.columns) != list(full_test_df.columns):
        raise ValueError(
            f"DataFrame column mismatch between train and test snapshots: "
            f"{list(train_df.columns)} vs {list(full_test_df.columns)}"
        )

    # Step 6: Identify shared accounts and exclude them from test
    train_accounts = set(train_df["account_id"].unique())
    full_test_accounts = set(full_test_df["account_id"].unique())
    shared_accounts = train_accounts & full_test_accounts

    disjoint_test_df = (
        full_test_df[~full_test_df["account_id"].isin(train_accounts)]
        .sort_values(by="subscription_id", ascending=True)
        .reset_index(drop=True)
    )
    shared_test_rows_removed = len(full_test_df) - len(disjoint_test_df)

    # Step 7: Verify zero account_id and subscription_id overlap
    account_overlap = set(train_df["account_id"].unique()) & set(disjoint_test_df["account_id"].unique())
    if account_overlap:
        raise ValueError(
            f"Account overlap detected after exclusion: {len(account_overlap)} shared accounts remain."
        )

    subscription_overlap = set(train_df["subscription_id"].unique()) & set(
        disjoint_test_df["subscription_id"].unique()
    )
    if subscription_overlap:
        raise ValueError(
            f"Subscription overlap detected after account exclusion: "
            f"{len(subscription_overlap)} shared subscriptions remain."
        )

    # Step 8: Verify both classes exist in the selected target for train and final test
    _verify_both_classes_present(train_df[selected_target], "train", selected_target)
    _verify_both_classes_present(disjoint_test_df[selected_target], "test", selected_target)

    train_target_dist = _compute_binary_class_summary(train_df[selected_target])
    full_test_target_dist = _compute_binary_class_summary(full_test_df[selected_target])
    test_target_dist = _compute_binary_class_summary(disjoint_test_df[selected_target])

    # Step 9: Persist CSVs (if enabled) and compute deterministic SHA-256 fingerprints
    train_csv_path = cfg.output_dir / "train_dataset.csv"
    test_csv_path = cfg.output_dir / "test_dataset.csv"
    summary_json_path = cfg.reports_dir / "temporal_split_summary.json"
    report_md_path = cfg.reports_dir / "temporal_split_report.md"

    if write_outputs:
        cfg.output_dir.mkdir(parents=True, exist_ok=True)
        cfg.reports_dir.mkdir(parents=True, exist_ok=True)
        train_df.to_csv(train_csv_path, index=False)
        disjoint_test_df.to_csv(test_csv_path, index=False)
        train_sha256 = compute_file_sha256(train_csv_path)
        test_sha256 = compute_file_sha256(test_csv_path)
        logger.info(
            "Saved temporal split datasets: train=%s (%d rows), test=%s (%d rows)",
            to_relative_path(train_csv_path),
            len(train_df),
            to_relative_path(test_csv_path),
            len(disjoint_test_df),
        )
    else:
        train_sha256 = _compute_dataframe_csv_sha256(train_df)
        test_sha256 = _compute_dataframe_csv_sha256(disjoint_test_df)

    prediction_horizons_summary: dict[str, Any] = {
        f"{h}d": {
            "horizon_days": h,
            "target_column": f"target_churn_{h}d",
            "train_window_end_date": horizon_windows[h][0],
            "test_window_end_date": horizon_windows[h][1],
            "train_window_before_test_t0": True,
            "within_declared_cutoff": True,
        }
        for h in horizons_list
    }

    summary: dict[str, Any] = {
        "evaluation_type": EVALUATION_TYPE,
        "is_independent_external_holdout": False,
        "methodology_note": METHODOLOGY_NOTE,
        "train_observation_date": cfg.train_observation_date,
        "test_observation_date": cfg.test_observation_date,
        "prediction_horizon_days": cfg.horizon_days,
        "selected_target": selected_target,
        "train_window_end_date": train_window_end,
        "test_window_end_date": test_window_end,
        "dataset_cutoff_date": cfg.cutoff_date,
        "all_horizons_temporally_valid": True,
        "prediction_horizons": prediction_horizons_summary,
        "train_cohort_statistics": asdict(train_build.cohort_statistics),
        "test_cohort_statistics": asdict(test_build.cohort_statistics),
        "full_test_cohort_rows": int(len(full_test_df)),
        "shared_accounts_removed": int(len(shared_accounts)),
        "shared_test_rows_removed": int(shared_test_rows_removed),
        "final_train_rows": int(len(train_df)),
        "final_test_rows": int(len(disjoint_test_df)),
        "train_target_distribution": train_target_dist,
        "full_test_target_distribution": full_test_target_dist,
        "test_target_distribution": test_target_dist,
        "overlap_checks": {
            "account_id_overlap_count": len(account_overlap),
            "subscription_id_overlap_count": len(subscription_overlap),
        },
        "status_ended_at_consistency": {
            "train": asdict(train_build.status_ended_at_consistency),
            "test": asdict(test_build.status_ended_at_consistency),
        },
        "schema": {
            "metadata_columns": train_meta_cols,
            "feature_columns": train_feat_cols,
            "target_columns": train_target_cols,
            "all_columns": list(train_df.columns),
            "schemas_match": True,
        },
        "dataset_fingerprints": {
            "train_dataset_sha256": train_sha256,
            "test_dataset_sha256": test_sha256,
        },
        "source_coverage": asdict(test_build.source_coverage),
        "output_paths": {
            "source_tables_dir": to_relative_path(cfg.tables_dir),
            "train_dataset_csv": to_relative_path(train_csv_path),
            "test_dataset_csv": to_relative_path(test_csv_path),
            "summary_json": to_relative_path(summary_json_path),
            "report_md": to_relative_path(report_md_path),
        },
    }

    report_md = render_temporal_split_report(summary)

    if write_outputs:
        with open(summary_json_path, "w", encoding="utf-8") as f:
            json.dump(summary, f, indent=2, ensure_ascii=False)
        with open(report_md_path, "w", encoding="utf-8") as f:
            f.write(report_md)
        logger.info(
            "Saved temporal split reports: summary=%s, report=%s",
            to_relative_path(summary_json_path),
            to_relative_path(report_md_path),
        )

    return TemporalSplitResult(
        train_dataset=train_df,
        test_dataset=disjoint_test_df,
        summary=summary,
        report_markdown=report_md,
    )


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    """Parse CLI arguments for the temporal validation split builder."""
    parser = argparse.ArgumentParser(
        description=(
            "Build a reproducible account-disjoint temporal backtest split "
            "using FeaturePipeline."
        )
    )
    parser.add_argument(
        "--tables-dir",
        type=Path,
        default=DEFAULT_PROCESSED_TABLES_DIR,
        help="Directory containing cleaned source tables CSVs.",
    )
    parser.add_argument(
        "--output-dir",
        type=Path,
        default=DEFAULT_TEMPORAL_OUTPUT_DIR,
        help="Directory to write train_dataset.csv and test_dataset.csv.",
    )
    parser.add_argument(
        "--reports-dir",
        type=Path,
        default=DEFAULT_TEMPORAL_REPORTS_DIR,
        help="Directory to write temporal_split_summary.json and temporal_split_report.md.",
    )
    parser.add_argument(
        "--train-observation-date",
        type=str,
        default=DEFAULT_TRAIN_OBSERVATION_DATE,
        help="Training snapshot observation date T0 (YYYY-MM-DD).",
    )
    parser.add_argument(
        "--test-observation-date",
        type=str,
        default=DEFAULT_TEST_OBSERVATION_DATE,
        help="Test snapshot observation date T0 (YYYY-MM-DD).",
    )
    parser.add_argument(
        "--cutoff-date",
        type=str,
        default=DEFAULT_CUTOFF_DATE,
        help="Declared dataset cutoff date (YYYY-MM-DD).",
    )
    parser.add_argument(
        "--horizon-days",
        type=int,
        default=DEFAULT_HORIZON_DAYS,
        help="Prediction horizon in days for primary temporal validation target.",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> dict[str, Any]:
    """CLI entrypoint for building the temporal validation split."""
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s [%(levelname)s] %(message)s",
        datefmt="%Y-%m-%d %H:%M:%S",
    )
    args = parse_args(argv)
    config = TemporalSplitConfig(
        tables_dir=args.tables_dir,
        output_dir=args.output_dir,
        reports_dir=args.reports_dir,
        train_observation_date=args.train_observation_date,
        test_observation_date=args.test_observation_date,
        cutoff_date=args.cutoff_date,
        horizon_days=args.horizon_days,
    )
    result = build_temporal_validation_split(config=config, write_outputs=True)
    s = result.summary

    print("\n" + "=" * 74)
    print("ACCOUNT-DISJOINT TEMPORAL BACKTEST SPLIT COMPLETE")
    print(f"Evaluation Type     : {s['evaluation_type']} (independent holdout: {s['is_independent_external_holdout']})")
    print(f"Train Snapshot (T0) : {s['train_observation_date']} -> {s['train_window_end_date']} ({s['prediction_horizon_days']}d)")
    print(f"Test Snapshot  (T0) : {s['test_observation_date']} -> {s['test_window_end_date']} ({s['prediction_horizon_days']}d)")
    print(f"Declared Cutoff     : {s['dataset_cutoff_date']}")
    print(f"Train Cohort        : {s['final_train_rows']:,} rows "
          f"(pos={s['train_target_distribution']['positive_count']}, "
          f"neg={s['train_target_distribution']['negative_count']}, "
          f"rate={s['train_target_distribution']['positive_rate_pct']:.2f}%)")
    print(f"Test Cohort (Full)  : {s['full_test_cohort_rows']:,} rows "
          f"| Shared Accounts Removed: {s['shared_accounts_removed']:,}")
    print(f"Test Cohort (Final) : {s['final_test_rows']:,} rows "
          f"(pos={s['test_target_distribution']['positive_count']}, "
          f"neg={s['test_target_distribution']['negative_count']}, "
          f"rate={s['test_target_distribution']['positive_rate_pct']:.2f}%)")
    print(f"Overlap Checks      : account_id={s['overlap_checks']['account_id_overlap_count']}, "
          f"subscription_id={s['overlap_checks']['subscription_id_overlap_count']}")
    print(f"Train CSV           : {s['output_paths']['train_dataset_csv']}")
    print(f"Test CSV            : {s['output_paths']['test_dataset_csv']}")
    print(f"Summary JSON        : {s['output_paths']['summary_json']}")
    print(f"Markdown Report     : {s['output_paths']['report_md']}")
    print("=" * 74 + "\n")

    return s


if __name__ == "__main__":
    main()
