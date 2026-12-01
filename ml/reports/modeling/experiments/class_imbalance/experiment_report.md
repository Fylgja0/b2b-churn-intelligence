# Sınıf Dengesizliği (Class Imbalance) Deney Raporu

## 1. Deneyin Amacı ve Veri Dağılımı

- **Hedef Değişken**: `target_churn_365d`
- **Veri Seti**: `ml/data/processed/modeling/churn_modeling_dataset.csv` (Manifest Sürümü: `1.1.0`)
- **Veri Seti Parmak İzi (SHA-256)**: `06834bedfca4671bee5b1bcc02562cacdccc544117f99da945db77c41b8e9537`
- **Toplam Gözlem**: **1,242** | **Pozitif (Churn = 1)**: **182** (%14.65) | **Negatif**: **1,060** | **Dengesizlik Oranı**: ~5.82:1
- **Çapraz Doğrulama**: `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)`
- **Paylaşılan Fold Parmak İzi**: `54bcf2c87e11fc001de1d5a7b986909c200e67b10fbd3812677c284dc3bac321`
- **Karar Eşiği**: `0.5` (optimize edilmemiştir; Recall, Precision ve F1 için sabit eşik)

> [!NOTE]
> **Metodolojik Not (`Mean ± Std`)**: Tablolardaki `Mean ± Std` ifadeleri 5 fold üzerindeki ortalama ve standart sapmayı göstermektedir. Bu değerler güven aralığı veya istatistiksel anlamlılık testi sonucu değildir. Tüm 26 koşul aynı fold bölünmeleri üzerinde çalıştırılmış ve doğrulama verisinin doğal sınıf dağılımı korunmuştur.

---

## 2. Karşılaştırılan Yöntemler ve Sızıntı Koruması

- **Baseline (Müdahale Yok)**: `dummy` (referans), `logistic_regression`, `random_forest`, `gradient_boosting` — doğal sınıf dağılımı üzerinde.
- **Balanced Sample Weighting**: Her CV fold'unda yalnızca `y_train` üzerinden `compute_sample_weight('balanced', y=y_train)` hesaplanıp `classifier__sample_weight` parametresiyle modele iletilir.
- **SMOTENC (`0.5` ve `1.0`)**: Yalnızca ilgili eğitim fold'unda kategorik eksikler `'Unknown'` ile, sayısal eksikler eğitim medyanıyla doldurulur; sayısal alanlar eğitim `StandardScaler` ile ölçeklenir; `SMOTENC(k_neighbors=5, random_state=42)` uygulanır; ardından kategorik alanlar `OneHotEncoder` ile kodlanarak mevcut baseline sınıflandırıcıları eğitilir. Doğrulama verisi hiçbir zaman yeniden örneklenmez.

---

## 3. Yöntem ve Model Sonuçları (5-Fold Mean ± Std)

### Senaryo: `region_included`

| Yöntem | Model | AP (Mean ± Std) | ROC-AUC (Mean ± Std) | Brier Score (Mean ± Std) | Recall (@0.5) | Precision (@0.5) | F1 (@0.5) |
|---|---|---:|---:|---:|---:|---:|---:|
| `baseline` | `dummy` | 0.1465 ± 0.0019 | 0.5000 ± 0.0000 | 0.1251 ± 0.0013 | 0.0000 | 0.0000 | 0.0000 |
| `baseline` | `logistic_regression` | 0.1768 ± 0.0224 | 0.5498 ± 0.0207 | 0.1258 ± 0.0010 | 0.0000 | 0.0000 | 0.0000 |
| `baseline` | `random_forest` | 0.1684 ± 0.0154 | 0.5483 ± 0.0329 | 0.1443 ± 0.0037 | 0.0387 | 0.1130 | 0.0572 |
| `baseline` | `gradient_boosting` | 0.1875 ± 0.0246 | 0.5844 ± 0.0522 | 0.1339 ± 0.0051 | 0.0219 | 0.1722 | 0.0371 |
| `balanced_sample_weight` | `logistic_regression` | 0.1752 ± 0.0264 | 0.5445 ± 0.0171 | 0.2466 ± 0.0091 | 0.5444 | 0.1677 | 0.2560 |
| `balanced_sample_weight` | `random_forest` | 0.1704 ± 0.0137 | 0.5527 ± 0.0407 | 0.1794 ± 0.0064 | 0.1483 | 0.1563 | 0.1515 |
| `balanced_sample_weight` | `gradient_boosting` | 0.1860 ± 0.0186 | 0.5777 ± 0.0417 | 0.2104 ± 0.0104 | 0.3851 | 0.1647 | 0.2304 |
| `smotenc_0_5` | `logistic_regression` | 0.1773 ± 0.0212 | 0.5303 ± 0.0257 | 0.1656 ± 0.0065 | 0.0875 | 0.1945 | 0.1152 |
| `smotenc_0_5` | `random_forest` | 0.1663 ± 0.0255 | 0.5414 ± 0.0394 | 0.1731 ± 0.0084 | 0.0994 | 0.1195 | 0.1080 |
| `smotenc_0_5` | `gradient_boosting` | 0.1771 ± 0.0262 | 0.5790 ± 0.0514 | 0.1562 ± 0.0114 | 0.0991 | 0.1602 | 0.1186 |
| `smotenc_1_0` | `logistic_regression` | 0.1793 ± 0.0308 | 0.5206 ± 0.0245 | 0.2460 ± 0.0134 | 0.4731 | 0.1586 | 0.2369 |
| `smotenc_1_0` | `random_forest` | 0.1706 ± 0.0219 | 0.5450 ± 0.0339 | 0.1912 ± 0.0110 | 0.1707 | 0.1519 | 0.1606 |
| `smotenc_1_0` | `gradient_boosting` | 0.1856 ± 0.0417 | 0.5834 ± 0.0651 | 0.1891 ± 0.0135 | 0.2812 | 0.1644 | 0.2066 |

### Senaryo: `region_excluded`

| Yöntem | Model | AP (Mean ± Std) | ROC-AUC (Mean ± Std) | Brier Score (Mean ± Std) | Recall (@0.5) | Precision (@0.5) | F1 (@0.5) |
|---|---|---:|---:|---:|---:|---:|---:|
| `baseline` | `dummy` | 0.1465 ± 0.0019 | 0.5000 ± 0.0000 | 0.1251 ± 0.0013 | 0.0000 | 0.0000 | 0.0000 |
| `baseline` | `logistic_regression` | 0.1805 ± 0.0175 | 0.5614 ± 0.0211 | 0.1251 ± 0.0011 | 0.0000 | 0.0000 | 0.0000 |
| `baseline` | `random_forest` | 0.1785 ± 0.0201 | 0.5596 ± 0.0228 | 0.1496 ± 0.0071 | 0.0548 | 0.1459 | 0.0785 |
| `baseline` | `gradient_boosting` | 0.1774 ± 0.0268 | 0.5816 ± 0.0563 | 0.1343 ± 0.0059 | 0.0167 | 0.0917 | 0.0281 |
| `balanced_sample_weight` | `logistic_regression` | 0.1812 ± 0.0289 | 0.5578 ± 0.0219 | 0.2456 ± 0.0088 | 0.5887 | 0.1764 | 0.2706 |
| `balanced_sample_weight` | `random_forest` | 0.1753 ± 0.0240 | 0.5508 ± 0.0277 | 0.1942 ± 0.0105 | 0.2143 | 0.1701 | 0.1893 |
| `balanced_sample_weight` | `gradient_boosting` | 0.1907 ± 0.0154 | 0.5927 ± 0.0454 | 0.2093 ± 0.0071 | 0.4066 | 0.1696 | 0.2390 |
| `smotenc_0_5` | `logistic_regression` | 0.1644 ± 0.0205 | 0.5320 ± 0.0254 | 0.1639 ± 0.0055 | 0.0278 | 0.0635 | 0.0386 |
| `smotenc_0_5` | `random_forest` | 0.1769 ± 0.0131 | 0.5508 ± 0.0295 | 0.1754 ± 0.0129 | 0.1755 | 0.1892 | 0.1803 |
| `smotenc_0_5` | `gradient_boosting` | 0.1738 ± 0.0210 | 0.5801 ± 0.0414 | 0.1542 ± 0.0071 | 0.0440 | 0.0933 | 0.0591 |
| `smotenc_1_0` | `logistic_regression` | 0.1695 ± 0.0292 | 0.5275 ± 0.0340 | 0.2477 ± 0.0119 | 0.5003 | 0.1637 | 0.2464 |
| `smotenc_1_0` | `random_forest` | 0.1749 ± 0.0168 | 0.5560 ± 0.0302 | 0.2007 ± 0.0162 | 0.2309 | 0.1744 | 0.1975 |
| `smotenc_1_0` | `gradient_boosting` | 0.1785 ± 0.0185 | 0.5887 ± 0.0325 | 0.1965 ± 0.0047 | 0.3631 | 0.1823 | 0.2417 |

---

## 4. Baseline'a Göre Paired Fold Karşılaştırmaları (`Yöntem - Baseline`)

*(Not: Brier Score genel olasılık tahmin hatasını ölçer; negatif fark genel olasılık tahmin hatasının azalmasını [iyileşme], pozitif fark ise genel olasılık tahmin hatasının artmasını ifade eder.)*

| Senaryo | Model | Yöntem | Ort. AP Farkı (Mean ± Std) | AP Kazanan Fold (+/- /=) | Ort. Brier Farkı (Mean ± Std) | Brier İyileşen Fold | Ort. ROC-AUC Farkı |
|---|---|---|---:|:---:|---:|:---:|---:|
| `region_included` | `logistic_regression` | `balanced_sample_weight` | -0.0016 ± 0.0104 | 2/3/0 | +0.1209 ± 0.0096 | 0/5 | -0.0053 |
| `region_included` | `random_forest` | `balanced_sample_weight` | +0.0020 ± 0.0083 | 3/2/0 | +0.0351 ± 0.0057 | 0/5 | +0.0044 |
| `region_included` | `gradient_boosting` | `balanced_sample_weight` | -0.0015 ± 0.0363 | 3/2/0 | +0.0765 ± 0.0063 | 0/5 | -0.0067 |
| `region_excluded` | `logistic_regression` | `balanced_sample_weight` | +0.0007 ± 0.0200 | 2/3/0 | +0.1206 ± 0.0095 | 0/5 | -0.0037 |
| `region_excluded` | `random_forest` | `balanced_sample_weight` | -0.0033 ± 0.0068 | 2/3/0 | +0.0446 ± 0.0048 | 0/5 | -0.0088 |
| `region_excluded` | `gradient_boosting` | `balanced_sample_weight` | +0.0133 ± 0.0232 | 3/2/0 | +0.0750 ± 0.0046 | 0/5 | +0.0111 |
| `region_included` | `logistic_regression` | `smotenc_0_5` | +0.0005 ± 0.0065 | 3/2/0 | +0.0398 ± 0.0069 | 0/5 | -0.0195 |
| `region_included` | `random_forest` | `smotenc_0_5` | -0.0021 ± 0.0129 | 2/3/0 | +0.0288 ± 0.0052 | 0/5 | -0.0069 |
| `region_included` | `gradient_boosting` | `smotenc_0_5` | -0.0104 ± 0.0263 | 1/4/0 | +0.0223 ± 0.0088 | 0/5 | -0.0054 |
| `region_excluded` | `logistic_regression` | `smotenc_0_5` | -0.0161 ± 0.0104 | 0/5/0 | +0.0389 ± 0.0064 | 0/5 | -0.0294 |
| `region_excluded` | `random_forest` | `smotenc_0_5` | -0.0016 ± 0.0163 | 3/2/0 | +0.0258 ± 0.0078 | 0/5 | -0.0089 |
| `region_excluded` | `gradient_boosting` | `smotenc_0_5` | -0.0036 ± 0.0122 | 1/4/0 | +0.0199 ± 0.0029 | 0/5 | -0.0015 |
| `region_included` | `logistic_regression` | `smotenc_1_0` | +0.0025 ± 0.0160 | 2/3/0 | +0.1202 ± 0.0139 | 0/5 | -0.0292 |
| `region_included` | `random_forest` | `smotenc_1_0` | +0.0022 ± 0.0148 | 3/2/0 | +0.0469 ± 0.0089 | 0/5 | -0.0033 |
| `region_included` | `gradient_boosting` | `smotenc_1_0` | -0.0019 ± 0.0366 | 3/2/0 | +0.0552 ± 0.0116 | 0/5 | -0.0010 |
| `region_excluded` | `logistic_regression` | `smotenc_1_0` | -0.0110 ± 0.0181 | 1/4/0 | +0.1226 ± 0.0128 | 0/5 | -0.0339 |
| `region_excluded` | `random_forest` | `smotenc_1_0` | -0.0036 ± 0.0267 | 2/3/0 | +0.0511 ± 0.0135 | 0/5 | -0.0036 |
| `region_excluded` | `gradient_boosting` | `smotenc_1_0` | +0.0011 ± 0.0318 | 3/2/0 | +0.0622 ± 0.0076 | 0/5 | +0.0071 |

---

## 5. Metodolojik Sınırlılıklar

1. Bu aşamada hiperparametre optimizasyonu, karar eşiği (threshold) optimizasyonu ve olasılık kalibrasyonu yapılmamıştır.
2. Balanced sample weighting ve SMOTENC yöntemleri tahmin edilen olasılıkları pozitif sınıf lehine kaydırabildiği için Brier Score ve sabit `0.5` eşiğindeki Precision/Recall metrikleri birlikte değerlendirilmelidir.
3. Brier Score yalnızca bir kalibrasyon metriği değildir; kalibrasyon (calibration), ayrıştırma gücü (resolution) ve belirsizlik (uncertainty) bileşenleriyle ilişkilidir. Bu nedenle Brier Score değişimleri tek başına kalibrasyon değişimi yerine genel olasılık tahmin hatasındaki değişim olarak yorumlanmalıdır.
4. Nihai model seçimi bu deney kapsamında yapılmamıştır.