# Model Kartı — B2B Müşteri Kaybı (Churn) Prototipi (`target_churn_365d`)

> **PROTOTİP / TARİHSEL DEMO ADAYI**: Bu model, gözlem tarihi `T0=2024-12-31` ve veri seti kesim tarihi `2025-12-31`
> olan tarihsel kohort verisi üzerinde eğitilmiştir. Bağımsız bir dış tutma (hold-out) test setinde
> veya güncel canlı müşteri verileri üzerinde doğrulanmış bir **üretim (production) modeli değildir**.

## Model Özeti
- **Model Sürümü**: `1.0.0-prototype`
- **Konfigürasyon**: `balanced_gb_region_excluded`
- **Algoritma**: `gradient_boosting` (`GradientBoostingClassifier`)
- **Sınıf Dengesizliği Yöntemi**: `balanced_sample_weight` (`BalancedSampleWeightClassifier`)
- **Olasılık Kalibrasyonu**: `sigmoid` (`CalibratedClassifierCV` ile Platt ölçekleme, `ensemble=False`)
- **Hedef Değişken**: `target_churn_365d`
- **Senaryo**: `region_excluded`
- **Artifact Yolu**: `ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib`

## Hiperparametreler
- `n_estimators`: `100`
- `learning_rate`: `0.1`
- `max_depth`: `3`
- `min_samples_leaf`: `1`
- `random_state`: `42`

## Girdi Özellik Sözleşmesi (Kesin Sıra)
  1. `segment` (kategorik)
  2. `acquisition_channel` (kategorik)
  3. `account_age_days_at_t0` (sayısal)
  4. `subscription_tenure_days_at_t0` (sayısal)
  5. `subscription_start_month` (sayısal)
  6. `plan_name` (kategorik)

Kimlik sütunları (`subscription_id`, `account_id`), `region`, `region_missing_flag`
ve hedef/sızıntı sütunları model girdilerinden kesin olarak hariç tutulmuştur.

## Eğitim Verisi ve Kalibrasyon Kurulumu
- **Manifest Sürümü**: `1.1.0`
- **Veri Seti Parmak İzi (SHA-256)**: `06834bedfca4671bee5b1bcc02562cacdccc544117f99da945db77c41b8e9537`
- **Eğitim Satır Sayısı**: `1242`
- **Pozitif Sınıf Sayısı**: `182` (%14.65)
- **Kalibrasyon Çapraz Doğrulama (CV)**: `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)`, `ensemble=False`

## Çalışma Zamanı Ortamı
- **Python**: `3.12.3`
- **scikit-learn**: `1.9.1`
- **joblib**: `1.6.0`
