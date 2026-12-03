# Olasılık Kalibrasyonu (Probability Calibration) Deney Raporu

## 1. Deneyin Amacı ve Kapsamı

- **Hedef Değişken**: `target_churn_365d`
- **Veri Seti**: `ml/data/processed/modeling/churn_modeling_dataset.csv` (Manifest Sürümü: `1.1.0`)
- **Veri Seti Parmak İzi (SHA-256)**: `06834bedfca4671bee5b1bcc02562cacdccc544117f99da945db77c41b8e9537`
- **Toplam Gözlem**: **1,242** | **Pozitif (Churn = 1)**: **182** (%14.65) | **Negatif**: **1,060**
- **Dış CV**: `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)`
- **Dış CV Split Parmak İzi**: `54bcf2c87e11fc001de1d5a7b986909c200e67b10fbd3812677c284dc3bac321`
- **İç CV (Kalibrasyon)**: `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` (`CalibratedClassifierCV(..., ensemble=False, n_jobs=1)`)
- **Karar Eşiği**: `0.5` (optimize edilmemiştir; Recall, Precision ve F1 için sabit eşik)
- **Deney Yapısı**: `4` temel model konfigürasyonu × `3` kalibrasyon yöntemi = **`12` koşul** × `5` dış fold = **`60` dış fold değerlendirmesi**

> [!NOTE]
> **Metodolojik Not (`Mean ± Std`)**: Tablolardaki `Mean ± Std` ifadeleri 5 dış CV fold'u üzerindeki ortalama ve standart sapmayı göstermektedir. Bu değerler güven aralığı veya istatistiksel anlamlılık testi değildir. Tüm 12 koşul aynı dış fold bölünmeleri üzerinde çalıştırılmış ve karar eşiği `0.5` olarak sabit tutulmuştur.

---

## 2. Nested Kalibrasyon ve Sızıntı Koruması

- Her dış CV fold'unda yalnızca outer training fold verisi (`X_train`, `y_train`) model ve kalibratör eğitimine girer; outer validation fold (`X_val`, `y_val`) hiçbir şekilde model eğitimi, kalibratör eğitimi, kalibrasyon parametresi seçimi veya ön işleme (`SimpleImputer`, `OneHotEncoder`, `StandardScaler`) fit işlemleri için kullanılmaz.
- `CalibratedClassifierCV(..., cv=StratifiedKFold(5, shuffle=True, random_state=42), ensemble=False, n_jobs=1)` kullanılarak iç CV OOF tahminleri birleştirilip tek bir kalibratör eğitilir ve ardından temel estimator outer training fold'un tamamında fit edilir.
- `balanced_gb_region_excluded` konfigürasyonunda `BalancedSampleWeightClassifier` wrapper'ı kullanılarak her iç ve dış `fit(X, y)` çağrısında örnek ağırlıkları (`compute_sample_weight('balanced', y=y)`) yalnızca o çağrıya verilen eğitim etiketlerinden hesaplanır.
- `FrozenEstimator` kullanılmamıştır; kalibratör hiçbir zaman outer validation tahminleri üzerinden manuel olarak eğitilmemiştir.

---

## 3. Koşul Bazında Sonuçlar (5-Fold Mean ± Std ve Birleştirilmiş OOF)

| Konfigürasyon | Kalibrasyon | AP (Mean ± Std) | Brier (Mean ± Std) | Log Loss (Mean ± Std) | ROC-AUC (Mean ± Std) | Recall (@0.5) | Precision (@0.5) | F1 (@0.5) | Brier (OOF) | Log Loss (OOF) |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `baseline_gb_region_included` | `none` | 0.1875 ± 0.0246 | 0.1339 ± 0.0051 | 0.4400 ± 0.0218 | 0.5844 ± 0.0522 | 0.0219 | 0.1722 | 0.0371 | 0.1340 | 0.4401 |
| `baseline_gb_region_included` | `sigmoid` | 0.1875 ± 0.0246 | 0.1246 ± 0.0026 | 0.4127 ± 0.0088 | 0.5844 ± 0.0522 | 0.0000 | 0.0000 | 0.0000 | 0.1246 | 0.4127 |
| `baseline_gb_region_included` | `isotonic` | 0.1739 ± 0.0113 | 0.1242 ± 0.0028 | 0.4363 ± 0.0584 | 0.5777 ± 0.0442 | 0.0000 | 0.0000 | 0.0000 | 0.1242 | 0.4364 |
| `baseline_gb_region_excluded` | `none` | 0.1774 ± 0.0268 | 0.1343 ± 0.0059 | 0.4380 ± 0.0233 | 0.5816 ± 0.0563 | 0.0167 | 0.0917 | 0.0281 | 0.1343 | 0.4381 |
| `baseline_gb_region_excluded` | `sigmoid` | 0.1774 ± 0.0268 | 0.1246 ± 0.0027 | 0.4122 ± 0.0090 | 0.5816 ± 0.0563 | 0.0000 | 0.0000 | 0.0000 | 0.1246 | 0.4122 |
| `baseline_gb_region_excluded` | `isotonic` | 0.1723 ± 0.0105 | 0.1237 ± 0.0029 | 0.4070 ± 0.0107 | 0.5834 ± 0.0397 | 0.0000 | 0.0000 | 0.0000 | 0.1237 | 0.4071 |
| `balanced_gb_region_excluded` | `none` | 0.1907 ± 0.0154 | 0.2093 ± 0.0071 | 0.5942 ± 0.0185 | 0.5927 ± 0.0454 | 0.4066 | 0.1696 | 0.2390 | 0.2093 | 0.5942 |
| `balanced_gb_region_excluded` | `sigmoid` | 0.1907 ± 0.0154 | 0.1234 ± 0.0025 | 0.4081 ± 0.0087 | 0.5927 ± 0.0454 | 0.0000 | 0.0000 | 0.0000 | 0.1234 | 0.4081 |
| `balanced_gb_region_excluded` | `isotonic` | 0.1691 ± 0.0151 | 0.1236 ± 0.0029 | 0.4062 ± 0.0107 | 0.5720 ± 0.0446 | 0.0000 | 0.0000 | 0.0000 | 0.1237 | 0.4062 |
| `baseline_lr_region_excluded` | `none` | 0.1805 ± 0.0175 | 0.1251 ± 0.0011 | 0.4159 ± 0.0047 | 0.5614 ± 0.0211 | 0.0000 | 0.0000 | 0.0000 | 0.1251 | 0.4159 |
| `baseline_lr_region_excluded` | `sigmoid` | 0.1805 ± 0.0175 | 0.1245 ± 0.0011 | 0.4141 ± 0.0029 | 0.5614 ± 0.0211 | 0.0000 | 0.0000 | 0.0000 | 0.1245 | 0.4141 |
| `baseline_lr_region_excluded` | `isotonic` | 0.1733 ± 0.0186 | 0.1248 ± 0.0018 | 0.4153 ± 0.0066 | 0.5668 ± 0.0275 | 0.0000 | 0.0000 | 0.0000 | 0.1248 | 0.4153 |

---

## 4. Kalibrasyonsuz Referansa Göre Paired Fold Karşılaştırmaları (`Kalibre - None`)

*(Not: Brier Score ve Log Loss için **negatif** fark iyileşmedir. AP ve ROC-AUC için **pozitif** fark iyileşmedir. Fold sayıları `iyileşen / kötüleşen / eşit` biçiminde raporlanmıştır.)*

| Konfigürasyon | Kalibrasyon | AP Farkı (Mean ± Std) | AP (İ/K/E) | Brier Farkı (Mean ± Std) | Brier (İ/K/E) | Log Loss Farkı (Mean ± Std) | Log Loss (İ/K/E) | ROC-AUC Farkı (Mean ± Std) | ROC-AUC (İ/K/E) |
|---|---|---:|:---:|---:|:---:|---:|:---:|---:|:---:|
| `baseline_gb_region_included` | `sigmoid` | +0.0000 ± 0.0000 | 0/0/5 | -0.0093 ± 0.0031 | 5/0/0 | -0.0274 ± 0.0132 | 5/0/0 | +0.0000 ± 0.0000 | 0/0/5 |
| `baseline_gb_region_excluded` | `sigmoid` | +0.0000 ± 0.0000 | 0/0/5 | -0.0097 ± 0.0037 | 5/0/0 | -0.0258 ± 0.0150 | 5/0/0 | +0.0000 ± 0.0000 | 0/0/5 |
| `balanced_gb_region_excluded` | `sigmoid` | +0.0000 ± 0.0000 | 0/0/5 | -0.0859 ± 0.0057 | 5/0/0 | -0.1861 ± 0.0134 | 5/0/0 | +0.0000 ± 0.0000 | 0/0/5 |
| `baseline_lr_region_excluded` | `sigmoid` | +0.0000 ± 0.0000 | 0/0/5 | -0.0006 ± 0.0005 | 4/1/0 | -0.0018 ± 0.0024 | 3/2/0 | +0.0000 ± 0.0000 | 0/0/5 |
| `baseline_gb_region_included` | `isotonic` | -0.0136 ± 0.0249 | 2/3/0 | -0.0098 ± 0.0033 | 5/0/0 | -0.0037 ± 0.0491 | 4/1/0 | -0.0067 ± 0.0237 | 2/3/0 |
| `baseline_gb_region_excluded` | `isotonic` | -0.0051 ± 0.0211 | 3/2/0 | -0.0106 ± 0.0041 | 5/0/0 | -0.0310 ± 0.0156 | 5/0/0 | +0.0018 ± 0.0268 | 3/2/0 |
| `balanced_gb_region_excluded` | `isotonic` | -0.0216 ± 0.0133 | 0/5/0 | -0.0856 ± 0.0047 | 5/0/0 | -0.1880 ± 0.0102 | 5/0/0 | -0.0207 ± 0.0162 | 0/5/0 |
| `baseline_lr_region_excluded` | `isotonic` | -0.0072 ± 0.0134 | 2/3/0 | -0.0003 ± 0.0014 | 2/3/0 | -0.0006 ± 0.0060 | 3/2/0 | +0.0054 ± 0.0116 | 3/2/0 |

---

## 5. Reliability Diagram

Dış CV OOF tahminlerinden 10 quantile bin kullanılarak oluşturulan 2x2 güvenilirlik diyagramı `reliability_diagram.png` dosyasına kaydedilmiştir; bin değerleri `reliability_bins.csv` içindedir.

---

## 6. Metodolojik Sınırlılıklar

1. **Isotonic Calibration ve Overfit Riski**: Isotonic regression non-parametrik ve esnek bir kalibrasyon yöntemi olduğundan, 1.242 gözlemli (outer training fold başına ~993–994 gözlem, ~145–146 pozitif örnek) sınırlı veri üzerinde aşırı uyum (overfitting) eğilimi gösterebilir. Sonuçlar parametrik Sigmoid (Platt scaling) ile karşılaştırılırken bu husus dikkate alınmalıdır.
2. **5-Fold Örneklem Büyüklüğü**: 5 fold üzerindeki `Mean ± Std` ve paired fold farkları güven aralığı veya istatistiksel anlamlılık (p-value) kanıtı sağlamaz.
3. **Sabit `0.5` Karar Eşiği ve Kalibrasyon Sonrası Recall/F1 = 0 Gözlemi**: Bu deneyde karar eşiği `0.5` olarak sabit tutulmuş; nihai model seçimi, hiperparametre optimizasyonu veya karar eşiği optimizasyonu yapılmamıştır. Kalibrasyon sonrasında tüm kalibre edilmiş koşullarda sabit `0.5` eşiğindeki Recall ve F1 değerlerinin `0.0000` olduğu gözlenmiştir. OOF tahminleri incelendiğinde, `sigmoid` yönteminde hiçbir tahminin `0.5` veya üzerine çıkmadığı, `isotonic` yönteminde ise yalnızca `baseline_gb_region_excluded` koşulunda tek bir tahminin bu eşiğe ulaştığı görülmektedir. Bu durum kalibrasyonun başarısız olduğu anlamına gelmez: pozitif sınıf oranının %14.65 olduğu veri setinde kalibrasyon olasılıkları gerçek olay oranlarıyla hizalar; karar eşiği optimizasyonu ise ayrı bir işlemdir. Karar eşiği bu deneyde optimize edilmediğinden, operasyonel sınıflandırma performansı hakkında nihai bir hüküm verilmemelidir.