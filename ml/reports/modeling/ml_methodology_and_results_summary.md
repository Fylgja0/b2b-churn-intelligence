# B2B Churn Intelligence — Dondurulmuş ML Metodolojisi ve Sonuç Özeti

> [!WARNING]
> **Üretim Hazırlığı ve Doğrulama Statüsü**: Bu projedeki makine öğrenmesi modeli `1.0.0-prototype` sürümünde bir **tarihsel prototip / demo adayı** (`prototype_historical_demo_candidate`) olarak dondurulmuştur. Veri hazırlık denetimi (`data_readiness_audit.md`) sonucunda genel üretim modeli adaylığı **`blocked`** statüsündedir. Bu model gerçek zamanlı churn tahmini yapmaz ve bağımsız dış doğrulama (untouched external holdout) üzerinde doğrulanmamıştır.

## 1. Veri Kesim Tarihleri, Hedef Değişkenler ve Veri Sızıntısı Koruması

- **Veri Kaynağı**: Analytics Engineering — *SaaS Subscriptions & Customer Churn Dataset v1.0.0* (sentetik B2B SaaS, CC BY 4.0)
- **Beyan Edilen Kapsam**: `2023-01-01` – `2025-12-31` (`coverage_basis = declared_by_source`, `independently_verified = false`)
- **Birincil Prototip Gözlem Tarihi ($T_0$)**: `2024-12-31` | **Veri Kesim Tarihi**: `2025-12-31`
- **Tahmin Ufukları**:
  - `target_churn_90d`: `2024-12-31 < ended_at <= 2025-03-31` (56 pozitif / 1,242 — %4.51)
  - `target_churn_180d`: `2024-12-31 < ended_at <= 2025-06-29` (108 pozitif / 1,242 — %8.70)
  - `target_churn_365d` (birincil): `2024-12-31 < ended_at <= 2025-12-31` (182 pozitif / 1,242 — %14.65)
- **Veri Sızıntısı Koruması**:
  - `ended_at`, `status`, `churn`, `tenure_days` (post-$T_0$ bilgisi taşır) model girdisinden kesinlikle çıkarılmıştır.
  - `mrr`, `seats`, `additional_seats` alanlarının $T_0$ anındaki tarihsel anlık görüntüsü (historical snapshot) bulunmadığından model girdisinden çıkarılmıştır.
  - Fatura ve ödeme özellikleri tüm popülasyonun yalnızca %6.0'ını (120/2,000; 2024 kohortunda 78/1,242 = %6.28) kapsadığından genel model özelliklerine dahil edilmemiştir.
  - Tüm ön işleme (`SimpleImputer`, `OneHotEncoder`, `StandardScaler`), örnek ağırlıklandırma (`BalancedSampleWeightClassifier`), kalibrasyon (`CalibratedClassifierCV`) ve eşik/hiperparametre aramaları yalnızca ilgili eğitim fold'u içinde fit edilmiştir.

## 2. Kritik Metodolojik Ayrım: Final Prototip Artifact vs. Temporal Backtest Modeli

Aşağıdaki iki yapılandırma **aynı model değildir** ve raporlamada kesinlikle birbirinden ayrılmalıdır:

| Özellik | Final Prototip Artifact (`model_metadata.json`) | Temporal Backtest Seçilen Model (`temporal_backtest_report.md`) |
|---|---|---|
| **Konfigürasyon** | `balanced_gb_region_excluded` | `baseline_gb_region_included__baseline` |
| **Algoritma** | `GradientBoostingClassifier` (`n_estimators=100, lr=0.1, max_depth=3, min_samples_leaf=1`) | `GradientBoostingClassifier` (`n_estimators=100, lr=0.1, max_depth=3, min_samples_leaf=1`) |
| **Dengesizlik Yöntemi** | `balanced_sample_weight` (`BalancedSampleWeightClassifier`) | `baseline` (doğal sınıf ağırlığı) |
| **Kalibrasyon** | `sigmoid` (Platt Scaling, 5-fold OOF `CalibratedClassifierCV`, `ensemble=False`) | Yok (`calibrated=False`) |
| **Özellik Seti** | `region_excluded` (6 özellik: `segment`, `acquisition_channel`, `account_age_days_at_t0`, `subscription_tenure_days_at_t0`, `subscription_start_month`, `plan_name`) | `region_included` (7 özellik: yukarıdaki 6 özellik + `region`) |
| **Eğitim Kohortu** | `T0 = 2024-12-31` (1,242 satır, 182 pozitif, %14.65) | `T0 = 2023-12-31` (660 satır, 128 pozitif, %19.39) |
| **Değerlendirme Protokolü** | 2024 kohortu üzerinde 5-fold Stratified CV (random CV) | Hesap-ayrık zamansal geri test (`T0 = 2024-12-31`, 710 satır, 0 ortak hesap) |
| **Doğrulama Statüsü** | `prototype_historical_demo_candidate` | Tanısal geri test kanıtı (bağımsız dış holdout değil; `.joblib` üretilmedi) |

## 3. 2024 Kohortu Üzerinde 5-Fold Stratified CV Model Karşılaştırması (v1.1.0, n = 1,242)

Tüm deneyler aynı 5-fold `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` bölünmesi (`54bcf2c87e11fc001de1d5a7b986909c200e67b10fbd3812677c284dc3bac321`) ve `target_churn_365d` hedefi üzerinde yürütülmüştür. `Mean ± Std` değerleri fold'lar arası dağılımı özetler; güven aralığı veya anlamlılık testi değildir.

### 3.1. Baseline Algoritma Karşılaştırması (`region_included` vs `region_excluded`)

| Senaryo | Model | AP (Mean ± Std) | ROC-AUC (Mean ± Std) | Brier Score (Mean ± Std) |
|---|---|---:|---:|---:|
| `region_included` | `dummy` (Referans) | 0.1465 ± 0.0019 | 0.5000 ± 0.0000 | 0.1251 ± 0.0013 |
| `region_included` | `logistic_regression` | 0.1768 ± 0.0224 | 0.5498 ± 0.0207 | 0.1258 ± 0.0010 |
| `region_included` | `random_forest` | 0.1684 ± 0.0154 | 0.5483 ± 0.0329 | 0.1443 ± 0.0037 |
| `region_included` | `gradient_boosting` | 0.1875 ± 0.0246 | 0.5844 ± 0.0522 | 0.1339 ± 0.0051 |
| `region_excluded` | `dummy` (Referans) | 0.1465 ± 0.0019 | 0.5000 ± 0.0000 | 0.1251 ± 0.0013 |
| `region_excluded` | `logistic_regression` | 0.1805 ± 0.0175 | 0.5614 ± 0.0211 | 0.1251 ± 0.0011 |
| `region_excluded` | `random_forest` | 0.1785 ± 0.0201 | 0.5596 ± 0.0228 | 0.1496 ± 0.0071 |
| `region_excluded` | `gradient_boosting` | 0.1774 ± 0.0268 | 0.5816 ± 0.0563 | 0.1343 ± 0.0059 |

### 3.2. Dengesizlik ve Sigmoid Kalibrasyon Özeti (2024 Kohortu 5-Fold CV)

| Konfigürasyon | Kalibrasyon | AP (Mean ± Std) | ROC-AUC (Mean ± Std) | Brier (Mean ± Std) | Log Loss (Mean ± Std) |
|---|---|---:|---:|---:|---:|
| `balanced_gb_region_excluded` | `none` | 0.1907 ± 0.0154 | 0.5927 ± 0.0454 | 0.2093 ± 0.0071 | 0.5942 ± 0.0185 |
| `balanced_gb_region_excluded` | **`sigmoid` (Final Prototip)** | **0.1907 ± 0.0154** | **0.5927 ± 0.0454** | **0.1234 ± 0.0025** | **0.4081 ± 0.0087** |
| `baseline_gb_region_included` | `sigmoid` | 0.1875 ± 0.0246 | 0.5844 ± 0.0522 | 0.1246 ± 0.0026 | 0.4127 ± 0.0088 |
| `baseline_lr_region_excluded` | `sigmoid` | 0.1805 ± 0.0175 | 0.5614 ± 0.0211 | 0.1245 ± 0.0011 | 0.4141 ± 0.0029 |

- **Nested Hiperparametre Optimizasyonu Sonucu**: 4 Gradient Boosting konfigürasyonunun hiçbirinde tuned varyant, dış 5-fold CV AP açısından sabit baseline parametrelere üstünlük sağlayamamıştır (`balanced_gb_region_excluded`: baseline `0.1907` vs tuned `0.1771`, ΔAP = `-0.0136`). Bu nedenle sabit baseline hiperparametreler korunmuştur.
- **Karar Stratejisi Notu**: Sigmoid kalibrasyon sonrası olasılıklar gerçek baz oran (%14.65) etrafında toplandığından sabit `0.5` eşiğinde Recall/F1 = `0.0000` olmaktadır; operasyonel önceliklendirme için Top-K kapasite sıralaması (`top_5_pct` – `top_20_pct`) incelenmiştir.

## 4. Hesap-Ayrık Zamansal Geri Test (Account-Disjoint Temporal Backtest) Sonuçları

- **Eğitim Seti**: `T0 = 2023-12-31` (660 satır, 128 pozitif / %19.39; etiket penceresi bitişi `2024-12-30 < 2024-12-31`)
- **Hesap-Ayrık Test Seti**: `T0 = 2024-12-31` (532 ortak hesap çıkarıldıktan sonra **710 satır**, 129 pozitif / %18.17; 0 ortak `account_id` ve `subscription_id`)
- **Seçilen Model (Yalnızca 2023 Eğitim CV'siyle)**: `baseline_gb_region_included__baseline` (kalibrasyonsuz)

| Metrik | Seçilen Model (`baseline_gb_region_included__baseline`) | Dummy Prior Referansı (Eğitim Oranı: 0.1939) | Fark (Model − Referans) | Yorum |
|---|---:|---:|---:|---|
| **Average Precision (AP)** | **0.1952** | 0.1817 | +0.0135 | Sınırlı iyileşme |
| **ROC-AUC** | **0.4927** | 0.5000 | -0.0073 | Rastgele tahmin düzeyinin altında |
| **Brier Score** *(kalibrasyonsuz, düşük iyi)* | 0.1630 | 0.1488 | +0.0142 | Sabit baz orandan daha kötü |
| **Log Loss** *(kalibrasyonsuz, düşük iyi)* | 0.5266 | 0.4744 | +0.0522 | Sabit baz orandan daha kötü |

- **Top-K Test Sonuçları**: Top-5% (35 hesap) Precision = `0.2000` (1.10x lift), Top-10% (71 hesap) Precision = `0.1831` (1.01x lift), Top-15% (106 hesap) Precision = `0.1981` (1.09x lift), Top-20% (142 hesap) Precision = `0.1761` (0.97x lift).
- **Eğitim-İçi Kontrollü Özellik Mühendisliği (`T0 = 2023-12-31`)**: `activation_lag_added`, `cyclical_month_replacement`, `log1p_tenure_replacement` ve `combined_all` dönüşümleri 660 satırlık eğitim CV'sinde baseline'a göre tutarlı bir iyileşme sağlamamıştır.

## 5. Temel Metodolojik Sonuç

Zamansal geri test sonuçları güçlü bir churn tahmin başarısını **desteklememektedir**. Bunun temel nedeni algoritma yetersizliği değil, kaynak veri setinin yapısal sınırlılıklarıdır: ürün kullanım telemetrisi, destek talepleri, sözleşme yenileme etkileşimleri ve tam kapsamlı ödeme geçmişi (yalnızca %6 kapsam) bulunmadığından, yalnızca 6–7 statik/takvim özelliğinden yüksek ayırt edicilik elde edilememektedir. Bu nedenle model **yalnızca tarihsel simülasyon ve karar destek mimarisi prototipi** olarak sunulmakta, üretim adayı olarak işaretlenmemektedir.
