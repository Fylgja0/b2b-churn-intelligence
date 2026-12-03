# Karar Eşiği Optimizasyonu (Decision Threshold Optimization) Deney Raporu

## 1. Deney Amacı ve Kapsamı

Bu deney, olasılık kalibrasyonu aşamasında Sigmoid (Platt Scaling) ile kalibre edilen dört model konfigürasyonu üzerinde altı farklı karar stratejisini (`fixed_0_5`, `f1_optimal`, `top_5_pct`, `top_10_pct`, `top_15_pct`, `top_20_pct`) sızıntısız iç içe (nested) çapraz doğrulama düzeninde karşılaştırmak amacıyla gerçekleştirilmiştir.

- **Hedef Değişken**: `target_churn_365d`
- **Kalibrasyon Yöntemi**: Yalnızca **Sigmoid (Platt Scaling)** (`ensemble=False`, `n_jobs=1`). Önceki kalibrasyon deneyinde Sigmoid kalibrasyonu AP ve ROC-AUC sıralamasını korurken Brier Score ve Log Loss metriklerini iyileştirdiği için seçilmiştir; Isotonic kalibrasyon bu aşamanın kapsamı dışındadır.
- **Deney Kapsamı**: `4` model konfigürasyonu × `5` dış fold = **`20` dış fold model değerlendirmesi**; `4` konfigürasyon × `6` karar stratejisi = **`24` özet satırı** ve **`120` fold metrik satırı**.
- **Kapsam Sınırı**: Yeni hiperparametre optimizasyonu yapılmamış, mevcut model parametreleri korunmuş ve full-cohort `.joblib` model dosyası üretilmemiştir.

---

## 2. Veri Seti ve CV Yapılandırması

- **Veri Seti**: `ml/data/processed/modeling/churn_modeling_dataset.csv`
- **Feature Manifest**: `ml/reports/modeling/feature_manifest.json` (Sürüm: `1.1.0` — Slim-No-Lag)
- **Veri Seti Parmak İzi (SHA-256)**: `06834bedfca4671bee5b1bcc02562cacdccc544117f99da945db77c41b8e9537`
- **Toplam Gözlem**: **1,242** | **Pozitif (Churn = 1)**: **182** (%14.65) | **Negatif**: **1,060**
- **Dış CV**: `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)`
- **Dış CV Split Parmak İzi**: `54bcf2c87e11fc001de1d5a7b986909c200e67b10fbd3812677c284dc3bac321`
- **Eşik Seçimi İç CV**: Her dış eğitim fold'u içinde `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` (`cross_val_predict(..., n_jobs=1)`)
- **Kalibrasyon İç CV**: `CalibratedClassifierCV(..., method='sigmoid', cv=StratifiedKFold(5, shuffle=True, random_state=42), ensemble=False, n_jobs=1)`

---

## 3. Nested Threshold Optimization Yöntemi

Her dış fold (`0..4`) için karar eşiği optimizasyonu aşağıdaki adımlarla tamamen bağımsız ve iç içe (nested) biçimde yürütülmüştür:

1. **Dış Eğitim/Doğrulama Ayrımı**: Paylaşılan dış CV split'leri kullanılarak outer training (`X_train`, `y_train`) ve outer validation (`X_val`, `y_val`) ayrılır.
2. **İç OOF Olasılık Üretimi**: Yalnızca outer training verisi üzerinde yeni bir 5-fold `StratifiedKFold(shuffle=True, random_state=42)` oluşturulur. Sigmoid `CalibratedClassifierCV` estimator'ı doğrudan `cross_val_predict(..., method='predict_proba', n_jobs=1)` içine verilir. Böylece her iç fold'da temel estimator yalnızca iç eğitim verisiyle eğitilir, Sigmoid kalibrasyonu da yalnızca o iç eğitim verisinin kendi iç CV'sinde öğrenilir ve tahmin ilgili iç doğrulama parçasına üretilir.
3. **Deterministik F1-Optimal Eşik Seçimi**: Yalnızca outer training OOF olasılıkları ve `y_train` etiketleri kullanılarak `probability >= threshold` kuralı altında F1 skorunu maksimize eden aday eşik seçilir. Aday eşikler iç OOF olasılıklarının tekil değerlerinden türetilir; eşit F1 durumunda daha az müdahale tetikleyen **daha yüksek eşik** seçilir.
4. **Final Dış Model Eğitimi ve Değerlendirme**: Eşik belirlendikten sonra aynı Sigmoid `CalibratedClassifierCV` estimator'ı yalnızca outer training verisinin tamamıyla yeniden eğitilir, outer validation olasılıkları üretilir ve seçilen eşik bu olasılıklara uygulanır.
5. **Bağımsız 5 Eşik**: Beş dış fold'un her biri kendi F1-optimal eşiğini öğrenir. Tüm veri seti üzerinde tek seferde eşik seçip aynı OOF tahminlerinde değerlendirme yapılmamıştır.

*(Not: Eşik seçimi için üretilen iç OOF tahminleri yalnızca eşik belirleme amacıyla kullanılmış; bağımsız model genelleme performansı olarak raporlanmamıştır.)*

---

## 4. Leakage Kontrolleri

- **Outer Validation İzolasyonu**: Outer validation verisi (`X_val`, `y_val`) model eğitimi, ön işleme (`SimpleImputer`, `OneHotEncoder`, `StandardScaler`), örnek ağırlığı hesaplama (`BalancedSampleWeightClassifier`), Sigmoid kalibratör eğitimi ve F1-optimal eşik seçimi süreçlerinin hiçbirine dahil edilmez.
- **Etiketten Bağımsız Top-K Seçimi**: Top-K stratejilerinde müşteriler yalnızca tahmin edilen olasılıklara göre azalan sırada (`np.argsort(-y_prob, kind='stable')`) sıralanır; eşit olasılıklarda yalnızca mevcut satır sırası kullanılır, `y_true` hiçbir aşamada sıralama veya seçime girmez.
- **Metadata ve Sızıntı Sütunu Koruması**: `subscription_id` ve `account_id` yalnızca çıktı tablolarında izlenebilirlik amacıyla taşınır; model matrisine (`X`) hiçbir koşulda girmez.
- **Parmak İzi Doğrulaması**: Veri seti SHA-256 parmak izi, gözlem/pozitif sayısı ve dış CV split parmak izi deney başında otomatik olarak doğrulanır.

---

## 5. Model Konfigürasyonları

Olasılık ve sıralama metrikleri (`AP`, `ROC-AUC`, `Brier Score`, `Log Loss`) yalnızca kalibre edilmiş olasılıklara bağlıdır; karar stratejisi değiştiğinde bu metrikler **değişmez**. Dört Sigmoid-kalibre model konfigürasyonunun dış 5-fold olasılık performansı aşağıdadır:

| Konfigürasyon | Model | Senaryo | Dengesizlik Yöntemi | AP (Mean ± Std) | ROC-AUC (Mean ± Std) | Brier (Mean ± Std) | Log Loss (Mean ± Std) | AP (OOF) | Brier (OOF) | Log Loss (OOF) |
|---|---|---|---|---:|---:|---:|---:|---:|---:|---:|
| `baseline_gb_region_included` | `gradient_boosting` | `region_included` | `baseline` | 0.1875 ± 0.0246 | 0.5844 ± 0.0522 | 0.1246 ± 0.0026 | 0.4127 ± 0.0088 | 0.1702 | 0.1246 | 0.4127 |
| `baseline_gb_region_excluded` | `gradient_boosting` | `region_excluded` | `baseline` | 0.1774 ± 0.0268 | 0.5816 ± 0.0563 | 0.1246 ± 0.0027 | 0.4122 ± 0.0090 | 0.1638 | 0.1246 | 0.4122 |
| `balanced_gb_region_excluded` | `gradient_boosting` | `region_excluded` | `balanced_sample_weight` | 0.1907 ± 0.0154 | 0.5927 ± 0.0454 | 0.1234 ± 0.0025 | 0.4081 ± 0.0087 | 0.1748 | 0.1234 | 0.4081 |
| `baseline_lr_region_excluded` | `logistic_regression` | `region_excluded` | `baseline` | 0.1805 ± 0.0175 | 0.5614 ± 0.0211 | 0.1245 ± 0.0011 | 0.4141 ± 0.0029 | 0.1681 | 0.1245 | 0.4141 |

---

## 6. Karar Stratejilerinin Tanımları

| Strateji | Tür | Tanım |
|---|---|---|
| `fixed_0_5` | Sabit Eşik | Kalibre edilmiş olasılık >= 0.5 kuralını uygulayan sabit referans karar eşiği. |
| `f1_optimal` | Nested İstatistiksel Eşik | Her dış eğitim fold'unda 5-fold iç OOF olasılıkları üzerinden F1 skorunu maksimize eden (eşitlikte daha yüksek eşiği seçen) istatistiksel referans eşiği. |
| `top_5_pct` | Sıralama / Kapasite Politikası | Her dış doğrulama fold'unda en yüksek olasılıklı ilk %5 müşteriyi seçen sıralama politikası. |
| `top_10_pct` | Sıralama / Kapasite Politikası | Her dış doğrulama fold'unda en yüksek olasılıklı ilk %10 müşteriyi seçen sıralama politikası. |
| `top_15_pct` | Sıralama / Kapasite Politikası | Her dış doğrulama fold'unda en yüksek olasılıklı ilk %15 müşteriyi seçen sıralama politikası. |
| `top_20_pct` | Sıralama / Kapasite Politikası | Her dış doğrulama fold'unda en yüksek olasılıklı ilk %20 müşteriyi seçen sıralama politikası. |

> [!IMPORTANT]
> **Top-K Politikası ve Cutoff Olasılığı Notu**: `top_5_pct`, `top_10_pct`, `top_15_pct` ve `top_20_pct` stratejileri sabit bir global olasılık eşiği değildir; her dış doğrulama grubunda `max(1, floor(n_samples * capacity_fraction))` sayıda müşteriyi olasılık sırasına göre seçen bir müdahale kapasitesi politikasıdır. Eşit olasılıklar (tie) durumunda deterministik satır sırası tie-break uygulandığından, kaydedilen `cutoff_probability` değeri tek başına seçilen müşteri sayısını benzersiz biçimde ifade etmeyebilir.

---

## 7. Fold Bazlı Sonuçlar

Tüm `4 × 6 × 5 = 120` fold değerlendirmesinin tam tablosu `fold_metrics.csv` dosyasında yer almaktadır. Aşağıda her konfigürasyon için `fixed_0_5`, `f1_optimal` ve `top_15_pct` stratejilerinin fold bazlı özet görünümü sunulmuştur:

| Konfigürasyon | Strateji | Fold | Cutoff / Eşik | Seçilen | Precision | Recall | F1 | Specificity | Bal. Acc | Lift | TP | FP | TN | FN |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `baseline_gb_region_included` | `fixed_0_5` | 0 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 37 |
| `baseline_gb_region_included` | `f1_optimal` | 0 | 0.1315 | 192 | 0.1719 | 0.8919 | 0.2882 | 0.2500 | 0.5709 | 1.16x | 33 | 159 | 53 | 4 |
| `baseline_gb_region_included` | `top_15_pct` | 0 | 0.1675 | 37 | 0.1351 | 0.1351 | 0.1351 | 0.8491 | 0.4921 | 0.91x | 5 | 32 | 180 | 32 |
| `baseline_gb_region_included` | `fixed_0_5` | 1 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 37 |
| `baseline_gb_region_included` | `f1_optimal` | 1 | 0.1332 | 169 | 0.1657 | 0.7568 | 0.2718 | 0.3349 | 0.5458 | 1.11x | 28 | 141 | 71 | 9 |
| `baseline_gb_region_included` | `top_15_pct` | 1 | 0.1825 | 37 | 0.1892 | 0.1892 | 0.1892 | 0.8585 | 0.5238 | 1.27x | 7 | 30 | 182 | 30 |
| `baseline_gb_region_included` | `fixed_0_5` | 2 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `baseline_gb_region_included` | `f1_optimal` | 2 | 0.1495 | 122 | 0.2131 | 0.7222 | 0.3291 | 0.5472 | 0.6347 | 1.47x | 26 | 96 | 116 | 10 |
| `baseline_gb_region_included` | `top_15_pct` | 2 | 0.1873 | 37 | 0.1622 | 0.1667 | 0.1644 | 0.8538 | 0.5102 | 1.12x | 6 | 31 | 181 | 30 |
| `baseline_gb_region_included` | `fixed_0_5` | 3 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `baseline_gb_region_included` | `f1_optimal` | 3 | 0.1360 | 181 | 0.1768 | 0.8889 | 0.2949 | 0.2972 | 0.5930 | 1.22x | 32 | 149 | 63 | 4 |
| `baseline_gb_region_included` | `top_15_pct` | 3 | 0.1648 | 37 | 0.2703 | 0.2778 | 0.2740 | 0.8726 | 0.5752 | 1.86x | 10 | 27 | 185 | 26 |
| `baseline_gb_region_included` | `fixed_0_5` | 4 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `baseline_gb_region_included` | `f1_optimal` | 4 | 0.1428 | 148 | 0.1622 | 0.6667 | 0.2609 | 0.4151 | 0.5409 | 1.12x | 24 | 124 | 88 | 12 |
| `baseline_gb_region_included` | `top_15_pct` | 4 | 0.2132 | 37 | 0.1622 | 0.1667 | 0.1644 | 0.8538 | 0.5102 | 1.12x | 6 | 31 | 181 | 30 |
| `baseline_gb_region_excluded` | `fixed_0_5` | 0 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 37 |
| `baseline_gb_region_excluded` | `f1_optimal` | 0 | 0.1211 | 205 | 0.1707 | 0.9459 | 0.2893 | 0.1981 | 0.5720 | 1.15x | 35 | 170 | 42 | 2 |
| `baseline_gb_region_excluded` | `top_15_pct` | 0 | 0.1677 | 37 | 0.1351 | 0.1351 | 0.1351 | 0.8491 | 0.4921 | 0.91x | 5 | 32 | 180 | 32 |
| `baseline_gb_region_excluded` | `fixed_0_5` | 1 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 37 |
| `baseline_gb_region_excluded` | `f1_optimal` | 1 | 0.1357 | 155 | 0.1677 | 0.7027 | 0.2708 | 0.3915 | 0.5471 | 1.13x | 26 | 129 | 83 | 11 |
| `baseline_gb_region_excluded` | `top_15_pct` | 1 | 0.1973 | 37 | 0.1351 | 0.1351 | 0.1351 | 0.8491 | 0.4921 | 0.91x | 5 | 32 | 180 | 32 |
| `baseline_gb_region_excluded` | `fixed_0_5` | 2 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `baseline_gb_region_excluded` | `f1_optimal` | 2 | 0.1394 | 150 | 0.1933 | 0.8056 | 0.3118 | 0.4292 | 0.6174 | 1.33x | 29 | 121 | 91 | 7 |
| `baseline_gb_region_excluded` | `top_15_pct` | 2 | 0.1929 | 37 | 0.1622 | 0.1667 | 0.1644 | 0.8538 | 0.5102 | 1.12x | 6 | 31 | 181 | 30 |
| `baseline_gb_region_excluded` | `fixed_0_5` | 3 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `baseline_gb_region_excluded` | `f1_optimal` | 3 | 0.1224 | 208 | 0.1635 | 0.9444 | 0.2787 | 0.1792 | 0.5618 | 1.13x | 34 | 174 | 38 | 2 |
| `baseline_gb_region_excluded` | `top_15_pct` | 3 | 0.1630 | 37 | 0.2162 | 0.2222 | 0.2192 | 0.8632 | 0.5427 | 1.49x | 8 | 29 | 183 | 28 |
| `baseline_gb_region_excluded` | `fixed_0_5` | 4 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `baseline_gb_region_excluded` | `f1_optimal` | 4 | 0.1400 | 150 | 0.1667 | 0.6944 | 0.2688 | 0.4104 | 0.5524 | 1.15x | 25 | 125 | 87 | 11 |
| `baseline_gb_region_excluded` | `top_15_pct` | 4 | 0.2099 | 37 | 0.1081 | 0.1111 | 0.1096 | 0.8443 | 0.4777 | 0.74x | 4 | 33 | 179 | 32 |
| `balanced_gb_region_excluded` | `fixed_0_5` | 0 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 37 |
| `balanced_gb_region_excluded` | `f1_optimal` | 0 | 0.1179 | 203 | 0.1675 | 0.9189 | 0.2833 | 0.2028 | 0.5609 | 1.13x | 34 | 169 | 43 | 3 |
| `balanced_gb_region_excluded` | `top_15_pct` | 0 | 0.1772 | 37 | 0.1892 | 0.1892 | 0.1892 | 0.8585 | 0.5238 | 1.27x | 7 | 30 | 182 | 30 |
| `balanced_gb_region_excluded` | `fixed_0_5` | 1 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 37 |
| `balanced_gb_region_excluded` | `f1_optimal` | 1 | 0.1308 | 170 | 0.1647 | 0.7568 | 0.2705 | 0.3302 | 0.5435 | 1.11x | 28 | 142 | 70 | 9 |
| `balanced_gb_region_excluded` | `top_15_pct` | 1 | 0.1896 | 37 | 0.1622 | 0.1622 | 0.1622 | 0.8538 | 0.5080 | 1.09x | 6 | 31 | 181 | 31 |
| `balanced_gb_region_excluded` | `fixed_0_5` | 2 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `balanced_gb_region_excluded` | `f1_optimal` | 2 | 0.1405 | 142 | 0.1831 | 0.7222 | 0.2921 | 0.4528 | 0.5875 | 1.26x | 26 | 116 | 96 | 10 |
| `balanced_gb_region_excluded` | `top_15_pct` | 2 | 0.2021 | 37 | 0.2162 | 0.2222 | 0.2192 | 0.8632 | 0.5427 | 1.49x | 8 | 29 | 183 | 28 |
| `balanced_gb_region_excluded` | `fixed_0_5` | 3 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `balanced_gb_region_excluded` | `f1_optimal` | 3 | 0.1122 | 201 | 0.1692 | 0.9444 | 0.2869 | 0.2123 | 0.5784 | 1.17x | 34 | 167 | 45 | 2 |
| `balanced_gb_region_excluded` | `top_15_pct` | 3 | 0.1773 | 37 | 0.2432 | 0.2500 | 0.2466 | 0.8679 | 0.5590 | 1.68x | 9 | 28 | 184 | 27 |
| `balanced_gb_region_excluded` | `fixed_0_5` | 4 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `balanced_gb_region_excluded` | `f1_optimal` | 4 | 0.1523 | 138 | 0.1594 | 0.6111 | 0.2529 | 0.4528 | 0.5320 | 1.10x | 22 | 116 | 96 | 14 |
| `balanced_gb_region_excluded` | `top_15_pct` | 4 | 0.2072 | 37 | 0.1081 | 0.1111 | 0.1096 | 0.8443 | 0.4777 | 0.74x | 4 | 33 | 179 | 32 |
| `baseline_lr_region_excluded` | `fixed_0_5` | 0 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 37 |
| `baseline_lr_region_excluded` | `f1_optimal` | 0 | 0.1224 | 182 | 0.1538 | 0.7568 | 0.2557 | 0.2736 | 0.5152 | 1.04x | 28 | 154 | 58 | 9 |
| `baseline_lr_region_excluded` | `top_15_pct` | 0 | 0.1689 | 37 | 0.1892 | 0.1892 | 0.1892 | 0.8585 | 0.5238 | 1.27x | 7 | 30 | 182 | 30 |
| `baseline_lr_region_excluded` | `fixed_0_5` | 1 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 37 |
| `baseline_lr_region_excluded` | `f1_optimal` | 1 | 0.1405 | 146 | 0.1849 | 0.7297 | 0.2951 | 0.4387 | 0.5842 | 1.24x | 27 | 119 | 93 | 10 |
| `baseline_lr_region_excluded` | `top_15_pct` | 1 | 0.1787 | 37 | 0.1892 | 0.1892 | 0.1892 | 0.8585 | 0.5238 | 1.27x | 7 | 30 | 182 | 30 |
| `baseline_lr_region_excluded` | `fixed_0_5` | 2 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `baseline_lr_region_excluded` | `f1_optimal` | 2 | 0.1485 | 138 | 0.1522 | 0.5833 | 0.2414 | 0.4481 | 0.5157 | 1.05x | 21 | 117 | 95 | 15 |
| `baseline_lr_region_excluded` | `top_15_pct` | 2 | 0.2001 | 37 | 0.1351 | 0.1389 | 0.1370 | 0.8491 | 0.4940 | 0.93x | 5 | 32 | 180 | 31 |
| `baseline_lr_region_excluded` | `fixed_0_5` | 3 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `baseline_lr_region_excluded` | `f1_optimal` | 3 | 0.1337 | 199 | 0.1709 | 0.9444 | 0.2894 | 0.2217 | 0.5831 | 1.18x | 34 | 165 | 47 | 2 |
| `baseline_lr_region_excluded` | `top_15_pct` | 3 | 0.1618 | 37 | 0.0811 | 0.0833 | 0.0822 | 0.8396 | 0.4615 | 0.56x | 3 | 34 | 178 | 33 |
| `baseline_lr_region_excluded` | `fixed_0_5` | 4 | 0.5000 | 0 | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0.00x | 0 | 0 | 212 | 36 |
| `baseline_lr_region_excluded` | `f1_optimal` | 4 | 0.1434 | 154 | 0.1818 | 0.7778 | 0.2947 | 0.4057 | 0.5917 | 1.25x | 28 | 126 | 86 | 8 |
| `baseline_lr_region_excluded` | `top_15_pct` | 4 | 0.1760 | 37 | 0.1081 | 0.1111 | 0.1096 | 0.8443 | 0.4777 | 0.74x | 4 | 33 | 179 | 32 |

---

## 8. Mean ± Std Sonuçları (5 Dış Fold)

> [!NOTE]
> **Metodolojik Not (`Mean ± Std`)**: Aşağıdaki `Mean ± Std` değerleri yalnızca beş dış CV fold'unun aritmetik ortalamasını ve örneklem standart sapmasını (`ddof=1`) gösterir. Bu değerler güven aralığı (confidence interval) veya istatistiksel anlamlılık kanıtı değildir.

| Konfigürasyon | Strateji | Precision (Mean ± Std) | Recall (Mean ± Std) | F1 (Mean ± Std) | Specificity (Mean ± Std) | Balanced Acc (Mean ± Std) | Seçim Oranı | Precision Lift (Mean ± Std) | Cutoff (Mean ± Std) |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `baseline_gb_region_included` | `fixed_0_5` | 0.0000 ± 0.0000 | 0.0000 ± 0.0000 | 0.0000 ± 0.0000 | 1.0000 ± 0.0000 | 0.5000 ± 0.0000 | %0.00 | 0.00x ± 0.00 | 0.5000 ± 0.0000 |
| `baseline_gb_region_included` | `f1_optimal` | 0.1779 ± 0.0205 | 0.7853 ± 0.1012 | 0.2890 ± 0.0261 | 0.3689 ± 0.1166 | 0.5771 ± 0.0384 | %65.37 | 1.21x ± 0.15 | 0.1386 ± 0.0075 |
| `baseline_gb_region_included` | `top_5_pct` | 0.1333 ± 0.0950 | 0.0438 ± 0.0311 | 0.0660 ± 0.0468 | 0.9509 ± 0.0054 | 0.4974 ± 0.0182 | %4.83 | 0.91x ± 0.64 | 0.2191 ± 0.0383 |
| `baseline_gb_region_included` | `top_10_pct` | 0.1750 ± 0.0745 | 0.1155 ± 0.0491 | 0.1391 ± 0.0592 | 0.9066 ± 0.0084 | 0.5110 ± 0.0287 | %9.66 | 1.19x ± 0.51 | 0.1953 ± 0.0279 |
| `baseline_gb_region_included` | `top_15_pct` | 0.1838 ± 0.0520 | 0.1871 ± 0.0542 | 0.1854 ± 0.0531 | 0.8575 ± 0.0091 | 0.5223 ± 0.0316 | %14.90 | 1.26x ± 0.36 | 0.1831 ± 0.0194 |
| `baseline_gb_region_included` | `top_20_pct` | 0.1755 ± 0.0532 | 0.2368 ± 0.0741 | 0.2016 ± 0.0620 | 0.8094 ± 0.0123 | 0.5231 ± 0.0432 | %19.73 | 1.20x ± 0.37 | 0.1787 ± 0.0174 |
| `baseline_gb_region_excluded` | `fixed_0_5` | 0.0000 ± 0.0000 | 0.0000 ± 0.0000 | 0.0000 ± 0.0000 | 1.0000 ± 0.0000 | 0.5000 ± 0.0000 | %0.00 | 0.00x ± 0.00 | 0.5000 ± 0.0000 |
| `baseline_gb_region_excluded` | `f1_optimal` | 0.1724 ± 0.0120 | 0.8186 ± 0.1236 | 0.2839 ± 0.0176 | 0.3217 ± 0.1223 | 0.5702 ± 0.0281 | %69.88 | 1.18x ± 0.09 | 0.1317 ± 0.0092 |
| `baseline_gb_region_excluded` | `top_5_pct` | 0.1167 ± 0.0456 | 0.0384 ± 0.0150 | 0.0578 ± 0.0225 | 0.9500 ± 0.0026 | 0.4942 ± 0.0088 | %4.83 | 0.80x ± 0.31 | 0.2168 ± 0.0387 |
| `baseline_gb_region_excluded` | `top_10_pct` | 0.1667 ± 0.0659 | 0.1101 ± 0.0443 | 0.1326 ± 0.0530 | 0.9057 ± 0.0075 | 0.5079 ± 0.0259 | %9.66 | 1.14x ± 0.46 | 0.1964 ± 0.0282 |
| `baseline_gb_region_excluded` | `top_15_pct` | 0.1514 ± 0.0410 | 0.1541 ± 0.0429 | 0.1527 ± 0.0419 | 0.8519 ± 0.0072 | 0.5030 ± 0.0250 | %14.90 | 1.03x ± 0.29 | 0.1861 ± 0.0201 |
| `baseline_gb_region_excluded` | `top_20_pct` | 0.1755 ± 0.0423 | 0.2368 ± 0.0597 | 0.2016 ± 0.0495 | 0.8094 ± 0.0098 | 0.5231 ± 0.0347 | %19.73 | 1.20x ± 0.30 | 0.1778 ± 0.0156 |
| `balanced_gb_region_excluded` | `fixed_0_5` | 0.0000 ± 0.0000 | 0.0000 ± 0.0000 | 0.0000 ± 0.0000 | 1.0000 ± 0.0000 | 0.5000 ± 0.0000 | %0.00 | 0.00x ± 0.00 | 0.5000 ± 0.0000 |
| `balanced_gb_region_excluded` | `f1_optimal` | 0.1688 ± 0.0088 | 0.7907 ± 0.1398 | 0.2772 ± 0.0157 | 0.3302 ± 0.1227 | 0.5604 ± 0.0232 | %68.75 | 1.15x ± 0.07 | 0.1307 ± 0.0163 |
| `balanced_gb_region_excluded` | `top_5_pct` | 0.2000 ± 0.0950 | 0.0656 ± 0.0303 | 0.0988 ± 0.0460 | 0.9547 ± 0.0054 | 0.5102 ± 0.0179 | %4.83 | 1.36x ± 0.63 | 0.2060 ± 0.0212 |
| `balanced_gb_region_excluded` | `top_10_pct` | 0.1833 ± 0.0373 | 0.1207 ± 0.0236 | 0.1456 ± 0.0289 | 0.9075 ± 0.0042 | 0.5141 ± 0.0139 | %9.66 | 1.25x ± 0.25 | 0.1964 ± 0.0171 |
| `balanced_gb_region_excluded` | `top_15_pct` | 0.1838 ± 0.0520 | 0.1869 ± 0.0538 | 0.1853 ± 0.0529 | 0.8575 ± 0.0091 | 0.5222 ± 0.0314 | %14.90 | 1.25x ± 0.36 | 0.1907 ± 0.0138 |
| `balanced_gb_region_excluded` | `top_20_pct` | 0.1796 ± 0.0442 | 0.2422 ± 0.0616 | 0.2062 ± 0.0515 | 0.8104 ± 0.0102 | 0.5263 ± 0.0359 | %19.73 | 1.23x ± 0.31 | 0.1851 ± 0.0111 |
| `baseline_lr_region_excluded` | `fixed_0_5` | 0.0000 ± 0.0000 | 0.0000 ± 0.0000 | 0.0000 ± 0.0000 | 1.0000 ± 0.0000 | 0.5000 ± 0.0000 | %0.00 | 0.00x ± 0.00 | 0.5000 ± 0.0000 |
| `baseline_lr_region_excluded` | `f1_optimal` | 0.1687 ± 0.0153 | 0.7584 ± 0.1289 | 0.2753 ± 0.0250 | 0.3575 ± 0.1032 | 0.5580 ± 0.0390 | %65.94 | 1.15x ± 0.10 | 0.1377 ± 0.0101 |
| `baseline_lr_region_excluded` | `top_5_pct` | 0.1667 ± 0.1179 | 0.0547 ± 0.0382 | 0.0823 ± 0.0577 | 0.9528 ± 0.0067 | 0.5037 ± 0.0225 | %4.83 | 1.13x ± 0.79 | 0.1915 ± 0.0207 |
| `baseline_lr_region_excluded` | `top_10_pct` | 0.1750 ± 0.0685 | 0.1149 ± 0.0432 | 0.1387 ± 0.0530 | 0.9066 ± 0.0078 | 0.5107 ± 0.0255 | %9.66 | 1.19x ± 0.45 | 0.1826 ± 0.0180 |
| `baseline_lr_region_excluded` | `top_15_pct` | 0.1405 ± 0.0483 | 0.1423 ± 0.0471 | 0.1414 ± 0.0477 | 0.8500 ± 0.0084 | 0.4962 ± 0.0277 | %14.90 | 0.96x ± 0.32 | 0.1771 ± 0.0144 |
| `baseline_lr_region_excluded` | `top_20_pct` | 0.1633 ± 0.0408 | 0.2192 ± 0.0516 | 0.1871 ± 0.0456 | 0.8066 ± 0.0094 | 0.5129 ± 0.0305 | %19.73 | 1.11x ± 0.26 | 0.1732 ± 0.0130 |

Karar stratejileri genelinde Precision ve Recall karşılaştırması `decision_strategy_comparison.png` grafiğinde görselleştirilmiştir.

---

## 9. Birleştirilmiş OOF Sonuçları

Her gözlemin yalnızca kendi dış doğrulama fold'undan aldığı karar etiketleri (`decision_predictions.csv`) birleştirilerek hesaplanan tüm kohort OOF metrikleri aşağıdadır:

| Konfigürasyon | Strateji | Precision (OOF) | Recall (OOF) | F1 (OOF) | Specificity (OOF) | Bal. Acc (OOF) | Seçilen | Seçim Oranı | Lift (OOF) | TP | FP | TN | FN |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `baseline_gb_region_included` | `fixed_0_5` | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0 | %0.00 | 0.00x | 0 | 0 | 1060 | 182 |
| `baseline_gb_region_included` | `f1_optimal` | 0.1761 | 0.7857 | 0.2877 | 0.3689 | 0.5773 | 812 | %65.38 | 1.20x | 143 | 669 | 391 | 39 |
| `baseline_gb_region_included` | `top_5_pct` | 0.1333 | 0.0440 | 0.0661 | 0.9509 | 0.4974 | 60 | %4.83 | 0.91x | 8 | 52 | 1008 | 174 |
| `baseline_gb_region_included` | `top_10_pct` | 0.1750 | 0.1154 | 0.1391 | 0.9066 | 0.5110 | 120 | %9.66 | 1.19x | 21 | 99 | 961 | 161 |
| `baseline_gb_region_included` | `top_15_pct` | 0.1838 | 0.1868 | 0.1853 | 0.8575 | 0.5222 | 185 | %14.90 | 1.25x | 34 | 151 | 909 | 148 |
| `baseline_gb_region_included` | `top_20_pct` | 0.1755 | 0.2363 | 0.2014 | 0.8094 | 0.5228 | 245 | %19.73 | 1.20x | 43 | 202 | 858 | 139 |
| `baseline_gb_region_excluded` | `fixed_0_5` | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0 | %0.00 | 0.00x | 0 | 0 | 1060 | 182 |
| `baseline_gb_region_excluded` | `f1_optimal` | 0.1717 | 0.8187 | 0.2838 | 0.3217 | 0.5702 | 868 | %69.89 | 1.17x | 149 | 719 | 341 | 33 |
| `baseline_gb_region_excluded` | `top_5_pct` | 0.1167 | 0.0385 | 0.0579 | 0.9500 | 0.4942 | 60 | %4.83 | 0.80x | 7 | 53 | 1007 | 175 |
| `baseline_gb_region_excluded` | `top_10_pct` | 0.1667 | 0.1099 | 0.1325 | 0.9057 | 0.5078 | 120 | %9.66 | 1.14x | 20 | 100 | 960 | 162 |
| `baseline_gb_region_excluded` | `top_15_pct` | 0.1514 | 0.1538 | 0.1526 | 0.8519 | 0.5029 | 185 | %14.90 | 1.03x | 28 | 157 | 903 | 154 |
| `baseline_gb_region_excluded` | `top_20_pct` | 0.1755 | 0.2363 | 0.2014 | 0.8094 | 0.5228 | 245 | %19.73 | 1.20x | 43 | 202 | 858 | 139 |
| `balanced_gb_region_excluded` | `fixed_0_5` | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0 | %0.00 | 0.00x | 0 | 0 | 1060 | 182 |
| `balanced_gb_region_excluded` | `f1_optimal` | 0.1686 | 0.7912 | 0.2780 | 0.3302 | 0.5607 | 854 | %68.76 | 1.15x | 144 | 710 | 350 | 38 |
| `balanced_gb_region_excluded` | `top_5_pct` | 0.2000 | 0.0659 | 0.0992 | 0.9547 | 0.5103 | 60 | %4.83 | 1.36x | 12 | 48 | 1012 | 170 |
| `balanced_gb_region_excluded` | `top_10_pct` | 0.1833 | 0.1209 | 0.1457 | 0.9075 | 0.5142 | 120 | %9.66 | 1.25x | 22 | 98 | 962 | 160 |
| `balanced_gb_region_excluded` | `top_15_pct` | 0.1838 | 0.1868 | 0.1853 | 0.8575 | 0.5222 | 185 | %14.90 | 1.25x | 34 | 151 | 909 | 148 |
| `balanced_gb_region_excluded` | `top_20_pct` | 0.1796 | 0.2418 | 0.2061 | 0.8104 | 0.5261 | 245 | %19.73 | 1.23x | 44 | 201 | 859 | 138 |
| `baseline_lr_region_excluded` | `fixed_0_5` | 0.0000 | 0.0000 | 0.0000 | 1.0000 | 0.5000 | 0 | %0.00 | 0.00x | 0 | 0 | 1060 | 182 |
| `baseline_lr_region_excluded` | `f1_optimal` | 0.1685 | 0.7582 | 0.2757 | 0.3575 | 0.5579 | 819 | %65.94 | 1.15x | 138 | 681 | 379 | 44 |
| `baseline_lr_region_excluded` | `top_5_pct` | 0.1667 | 0.0549 | 0.0826 | 0.9528 | 0.5039 | 60 | %4.83 | 1.14x | 10 | 50 | 1010 | 172 |
| `baseline_lr_region_excluded` | `top_10_pct` | 0.1750 | 0.1154 | 0.1391 | 0.9066 | 0.5110 | 120 | %9.66 | 1.19x | 21 | 99 | 961 | 161 |
| `baseline_lr_region_excluded` | `top_15_pct` | 0.1405 | 0.1429 | 0.1417 | 0.8500 | 0.4964 | 185 | %14.90 | 0.96x | 26 | 159 | 901 | 156 |
| `baseline_lr_region_excluded` | `top_20_pct` | 0.1633 | 0.2198 | 0.1874 | 0.8066 | 0.5132 | 245 | %19.73 | 1.11x | 40 | 205 | 855 | 142 |

---

## 10. F1 Threshold Değerlerinin Fold Bazlı Dağılımı

Her dış fold'da yalnızca outer training iç OOF tahminlerinden seçilen F1-optimal eşikler ve iç OOF F1 değerleri aşağıdadır (ayrıntılar `threshold_selection.csv` dosyasındadır):

| Konfigürasyon | Fold | Seçilen Eşik | İç OOF F1 | İç OOF Gözlem | İç OOF Pozitif |
|---|---:|---:|---:|---:|---:|
| `baseline_gb_region_included` | 0 | 0.1315 | 0.2977 | 993 | 145 |
| `baseline_gb_region_included` | 1 | 0.1332 | 0.2896 | 993 | 145 |
| `baseline_gb_region_included` | 2 | 0.1495 | 0.2875 | 994 | 146 |
| `baseline_gb_region_included` | 3 | 0.1360 | 0.2904 | 994 | 146 |
| `baseline_gb_region_included` | 4 | 0.1428 | 0.3115 | 994 | 146 |
| `baseline_gb_region_excluded` | 0 | 0.1211 | 0.2914 | 993 | 145 |
| `baseline_gb_region_excluded` | 1 | 0.1357 | 0.3014 | 993 | 145 |
| `baseline_gb_region_excluded` | 2 | 0.1394 | 0.2938 | 994 | 146 |
| `baseline_gb_region_excluded` | 3 | 0.1224 | 0.2890 | 994 | 146 |
| `baseline_gb_region_excluded` | 4 | 0.1400 | 0.3104 | 994 | 146 |
| `balanced_gb_region_excluded` | 0 | 0.1179 | 0.2893 | 993 | 145 |
| `balanced_gb_region_excluded` | 1 | 0.1308 | 0.2893 | 993 | 145 |
| `balanced_gb_region_excluded` | 2 | 0.1405 | 0.2945 | 994 | 146 |
| `balanced_gb_region_excluded` | 3 | 0.1122 | 0.2883 | 994 | 146 |
| `balanced_gb_region_excluded` | 4 | 0.1523 | 0.2978 | 994 | 146 |
| `baseline_lr_region_excluded` | 0 | 0.1224 | 0.2723 | 993 | 145 |
| `baseline_lr_region_excluded` | 1 | 0.1405 | 0.2842 | 993 | 145 |
| `baseline_lr_region_excluded` | 2 | 0.1485 | 0.2941 | 994 | 146 |
| `baseline_lr_region_excluded` | 3 | 0.1337 | 0.2662 | 994 | 146 |
| `baseline_lr_region_excluded` | 4 | 0.1434 | 0.2834 | 994 | 146 |

### Konfigürasyon Bazında Öğrenilen F1-Optimal Eşik Özeti

| Konfigürasyon | Ortalama Eşik ± Std | Min Eşik | Max Eşik | Ortalama İç OOF F1 ± Std |
|---|---:|---:|---:|---:|
| `baseline_gb_region_included` | 0.1386 ± 0.0075 | 0.1315 | 0.1495 | 0.2954 ± 0.0098 |
| `baseline_gb_region_excluded` | 0.1317 ± 0.0092 | 0.1211 | 0.1400 | 0.2972 ± 0.0087 |
| `balanced_gb_region_excluded` | 0.1307 ± 0.0163 | 0.1122 | 0.1523 | 0.2919 ± 0.0041 |
| `baseline_lr_region_excluded` | 0.1377 ± 0.0101 | 0.1224 | 0.1485 | 0.2800 ± 0.0109 |

---

## 11. Top-K Kapasite Karşılaştırması

Aşağıdaki tablo, dört kapasite diliminde (`%5`, `%10`, `%15`, `%20`) tüm modellerin 5-fold ortalama Precision, Recall, Precision Lift ve birleştirilmiş OOF yakalanan churn (`TP`) sayılarını karşılaştırmaktadır:

| Kapasite | Konfigürasyon | Precision (Mean ± Std) | Recall (Mean ± Std) | Lift (Mean ± Std) | Yakalanan Churn (OOF TP) | Toplam Seçilen (OOF) |
|---|---|---:|---:|---:|---:|---:|
| `top_5_pct` | `baseline_gb_region_included` | 0.1333 ± 0.0950 | 0.0438 ± 0.0311 | 0.91x ± 0.64 | 8 / 182 | 60 |
| `top_5_pct` | `baseline_gb_region_excluded` | 0.1167 ± 0.0456 | 0.0384 ± 0.0150 | 0.80x ± 0.31 | 7 / 182 | 60 |
| `top_5_pct` | `balanced_gb_region_excluded` | 0.2000 ± 0.0950 | 0.0656 ± 0.0303 | 1.36x ± 0.63 | 12 / 182 | 60 |
| `top_5_pct` | `baseline_lr_region_excluded` | 0.1667 ± 0.1179 | 0.0547 ± 0.0382 | 1.13x ± 0.79 | 10 / 182 | 60 |
| `top_10_pct` | `baseline_gb_region_included` | 0.1750 ± 0.0745 | 0.1155 ± 0.0491 | 1.19x ± 0.51 | 21 / 182 | 120 |
| `top_10_pct` | `baseline_gb_region_excluded` | 0.1667 ± 0.0659 | 0.1101 ± 0.0443 | 1.14x ± 0.46 | 20 / 182 | 120 |
| `top_10_pct` | `balanced_gb_region_excluded` | 0.1833 ± 0.0373 | 0.1207 ± 0.0236 | 1.25x ± 0.25 | 22 / 182 | 120 |
| `top_10_pct` | `baseline_lr_region_excluded` | 0.1750 ± 0.0685 | 0.1149 ± 0.0432 | 1.19x ± 0.45 | 21 / 182 | 120 |
| `top_15_pct` | `baseline_gb_region_included` | 0.1838 ± 0.0520 | 0.1871 ± 0.0542 | 1.26x ± 0.36 | 34 / 182 | 185 |
| `top_15_pct` | `baseline_gb_region_excluded` | 0.1514 ± 0.0410 | 0.1541 ± 0.0429 | 1.03x ± 0.29 | 28 / 182 | 185 |
| `top_15_pct` | `balanced_gb_region_excluded` | 0.1838 ± 0.0520 | 0.1869 ± 0.0538 | 1.25x ± 0.36 | 34 / 182 | 185 |
| `top_15_pct` | `baseline_lr_region_excluded` | 0.1405 ± 0.0483 | 0.1423 ± 0.0471 | 0.96x ± 0.32 | 26 / 182 | 185 |
| `top_20_pct` | `baseline_gb_region_included` | 0.1755 ± 0.0532 | 0.2368 ± 0.0741 | 1.20x ± 0.37 | 43 / 182 | 245 |
| `top_20_pct` | `baseline_gb_region_excluded` | 0.1755 ± 0.0423 | 0.2368 ± 0.0597 | 1.20x ± 0.30 | 43 / 182 | 245 |
| `top_20_pct` | `balanced_gb_region_excluded` | 0.1796 ± 0.0442 | 0.2422 ± 0.0616 | 1.23x ± 0.31 | 44 / 182 | 245 |
| `top_20_pct` | `baseline_lr_region_excluded` | 0.1633 ± 0.0408 | 0.2192 ± 0.0516 | 1.11x ± 0.26 | 40 / 182 | 245 |

---

## 12. Model ve Strateji Yorumları

- **Sabit `0.5` Eşiği Davranışı**: Pozitif sınıf oranı %14.65 olan bu veri setinde Sigmoid kalibrasyonu olasılıkları doğal sınıf oranına çektiği için sabit `0.5` eşiğinde hiçbir gözlem `0.5` eşiğini geçmemektedir (ortalama seçim oranı: %0.00). Bu durum, kalibre edilmiş olasılıklar üzerinde varsayılan `0.5` eşiğinin operasyonel Recall açısından yetersiz kaldığını göstermektedir.
- **F1-Optimal Eşik (İstatistiksel Referans)**: Nested F1 optimizasyonu, tüm modellerde eşiği doğal pozitif oranına yakın seviyelere çekerek Recall ve F1 değerlerini belirgin biçimde yükseltmiştir. En yüksek 5-fold ortalama F1 skoru `baseline_gb_region_included` konfigürasyonunda **0.2890 ± 0.0261** (Precision: 0.1779, Recall: 0.7853, seçim oranı: %65.37) olarak gözlenmiştir. Ancak F1-optimal eşik, Precision ve Recall'u eşit ağırlıklandıran yalnızca **istatistiksel bir optimizasyon referansıdır**; nihai iş kararı olarak kabul edilmemelidir.
- **Top-K Kapasite Stratejileri (İş Kapasitesi Simülasyonu)**: Kapasite `%5`'ten `%20`'ye genişledikçe Recall tüm modellerde sistematik olarak artarken, Precision ve Lift değerleri model ve kapasite dilimine göre değişkenlik göstermektedir. `top_10_pct` diliminde en yüksek ortalama Precision `balanced_gb_region_excluded` ile **0.1833** (Lift: **1.25x**), `top_20_pct` diliminde en yüksek ortalama Recall `balanced_gb_region_excluded` ile **0.2422** olarak gözlenmiştir.
- **İki Yaklaşımın Ayrımı**: `f1_optimal` stratejisi olasılık eşiğine dayalı istatistiksel bir referans noktası sunarken, `top_k` stratejileri her değerlendirme grubunda sabit oranda müşteriyi sıralayarak seçen bir müdahale kapasitesi simülasyonudur. İki yaklaşım farklı operasyonel varsayımlara dayanır ve birbirinin yerine kullanılmamalıdır.

---

## 13. Metodolojik Sınırlılıklar

1. **Gerçek İş Kapasitesi Verisinin Yokluğu**: Top-K stratejileri (`%5`, `%10`, `%15`, `%20`) gerçek bir şirketin müşteri başarı / elde tutma ekibi kapasite verisine değil, varsayımsal bir iş kapasitesi simülasyonuna dayanmaktadır.
2. **Ekonomik ve Maliyet Verilerinin Eksikliği**: Gerçek müdahale maliyeti, elde tutma kampanyasının başarı oranı veya müşteri başına ekonomik değer (LTV / kurtarılabilir MRR) bilgisi bulunmadığından finansal açıdan optimal karar eşiği iddiasında bulunulamaz.
3. **F1-Optimal Eşiğin Rolü**: `f1_optimal` stratejisi yalnızca istatistiksel bir referans olarak değerlendirilmelidir; yanlış pozitif ve yanlış negatif maliyetlerinin eşit olmadığı B2B SaaS ortamında nihai iş kararı yerine geçmez.
4. **5-Fold Örneklem Büyüklüğü ve Varyans**: 1.242 gözlem (182 pozitif; fold başına ~36–37 pozitif) üzerinde 5 dış fold ile hesaplanan `Mean ± Std` değerleri güven aralığı veya istatistiksel anlamlılık kanıtı değildir. Fold'lar arasında seçilen F1 eşiklerinin değişkenlik göstermesi bu sınırlı örneklem yapısının doğal sonucudur.
5. **Tek Kalibrasyon Yöntemi ve Sabit Model Parametreleri**: Bu deney yalnızca Sigmoid kalibrasyonu ve mevcut sabit model parametreleri üzerinde yürütülmüştür; hiperparametre optimizasyonu ve nihai model seçimi bu aşamanın kapsamı dışındadır.
6. **Top-K Politikalarının Fold Bazlı Uygulanması**: Top-K politikaları her outer validation fold'unda bağımsız olarak uygulanmıştır. Birleştirilmiş OOF sonuçları, her fold'da ayrı kapasite kotası uygulanmasının toplamını temsil eder; tek bir nihai modelin tüm 1.242 müşteriyi tek seferde sıralayarak oluşturduğu global müdahale listesiyle birebir eşdeğer değildir. Üretim ortamındaki tek bir müşteri portföyünde kapasite politikası ayrıca değerlendirilmelidir.
