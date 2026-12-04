# İç İçe (Nested) Hiperparametre Optimizasyonu Deney Raporu

## 1. Deney Amacı ve Kapsamı

Bu deney, mevcut Gradient Boosting modelinin hiperparametrelerini sızıntısız iç içe (nested) çapraz doğrulama düzeninde optimize ederek, hiperparametre aramasının genelleme performansını (`Average Precision`) baseline sabit parametrelere kıyasla gerçekten iyileştirip iyileştirmediğini ölçmek amacıyla tasarlanmıştır.

- **Hedef Değişken**: `target_churn_365d`
- **Başlangıç Referansı (Önceki Kalibrasyon Deneyi)**: `balanced_gb_region_excluded` + Sigmoid kalibrasyon sonrası ortalama AP ≈ `0.1907`, ROC-AUC ≈ `0.5927`.
- **Dört Konfigürasyon**: `baseline_gb_region_included`, `baseline_gb_region_excluded`, `balanced_gb_region_included`, `balanced_gb_region_excluded`.
- **Arama Sonucu Satır Sayısı**: `4` konfigürasyon × `17` aday × `5` dış fold (`5` iç fold) = **`340` iç CV arama satırı**.
- **Dış Fold Değerlendirme Satır Sayısı**: `4` konfigürasyon × `2` varyant (`baseline`, `tuned`) × `5` dış fold = **`40` dış fold değerlendirme satırı**.
- **Kapsam Dışı**: Logistic Regression, ek model aileleri (XGBoost/LightGBM/CatBoost), olasılık kalibrasyonu (Sigmoid/Isotonic) ve F1-optimal eşik optimizasyonu bu aşamanın kapsamı dışındadır. Full-cohort `.joblib` dosyası üretilmemiştir.

---

## 2. Veri Seti ve CV Yapılandırması

- **Veri Seti**: `ml/data/processed/modeling/churn_modeling_dataset.csv`
- **Feature Manifest**: `ml/reports/modeling/feature_manifest.json` (Sürüm: `1.1.0` — Slim-No-Lag)
- **Veri Seti Parmak İzi (SHA-256)**: `06834bedfca4671bee5b1bcc02562cacdccc544117f99da945db77c41b8e9537`
- **Toplam Gözlem**: **1,242** | **Pozitif (Churn = 1)**: **182** (%14.65) | **Negatif**: **1,060**
- **Dış CV**: `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)`
- **Dış CV Split Parmak İzi**: `54bcf2c87e11fc001de1d5a7b986909c200e67b10fbd3812677c284dc3bac321`
- **İç CV (GridSearchCV)**: Her dış eğitim fold'u içinde `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` (`scoring='average_precision'`, `refit=True`, `n_jobs=1`, `pre_dispatch=1`, `return_train_score=False`, `error_score='raise'`)

---

## 3. Nested CV Yapısı ve Veri Sızıntısı Koruması

Her dış fold (`0..4`) için aşağıdaki izole akış uygulanmıştır:
1. Paylaşılan dış split'ler ile outer training (`X_train`, `y_train`) ve outer validation (`X_val`, `y_val`) ayrılır.
2. Sabit baseline parametreli model (`baseline`) yalnızca `X_train`, `y_train` üzerinde eğitilip `X_val` üzerinde değerlendirilir.
3. Yalnızca `X_train`, `y_train` üzerinde 5-fold iç `GridSearchCV` çalıştırılarak `average_precision` skoruna göre en iyi hiperparametreler seçilir ve `refit=True` ile outer training verisinin tamamına yeniden eğitilir.
4. `balanced_sample_weight` konfigürasyonlarında `BalancedSampleWeightClassifier` kullanılır; böylece hem her iç fold'da hem de dış fit çağrılarında `compute_sample_weight('balanced', y=y)` yalnızca o fit çağrısına verilen eğitim etiketlerinden hesaplanır.
5. Outer validation verisi (`X_val`, `y_val`) hiçbir şekilde ön işleme fit işlemine, hiperparametre seçimine veya model eğitimine dahil edilmez.

---

## 4. Hiperparametre Arama Uzayı ve Kalibrasyon Kararı

- **Baseline Referansı (1 aday)**: `n_estimators=100`, `learning_rate=0.1`, `max_depth=3`, `min_samples_leaf=1`
- **Alternatif Arama Uzayı (16 aday)**: `n_estimators=[100, 150]`, `learning_rate=[0.05, 0.1]`, `max_depth=[1, 2]`, `min_samples_leaf=[5, 10]`
- **Toplam Aday Sayısı**: Her konfigürasyon için **17 aday** (normal pipeline için `classifier__*`, balanced wrapper için `estimator__classifier__*`).
- **Kalibrasyon Kararı**: Bu deneyde birincil hedef olan `Average Precision` (sıralama kalitesi) optimize edildiği için Sigmoid veya Isotonic kalibrasyon **uygulanmamıştır**. Raporlanan `Brier Score` ve `Log Loss` değerleri **kalibre edilmemiş olasılıklar** üzerinden hesaplanmıştır ve tek başına nihai model seçme kriteri olarak kullanılmamalıdır.

---

## 5. Konfigürasyon Sonuçları: Baseline vs. Tuned (Ana Ölçüt: Dış Fold Mean ± Std)

> [!NOTE]
> **Metodolojik Not (`Mean ± Std` ve Tanısal OOF)**: Bu deneyde **ana değerlendirme ölçütleri** 5 dış CV fold'u üzerindeki `Mean ± Std` (`ddof=1`) sonuçlarıdır; `Mean ± Std` değerleri güven aralığı veya istatistiksel anlamlılık kanıtı değildir. Tablodaki `Tanısal OOF` (`*_oof_diagnostic`) AP ve ROC-AUC sütunları ise yalnızca yardımcı/tanısal amaçlıdır.

| Konfigürasyon | Varyant | AP (Mean ± Std) | ROC-AUC (Mean ± Std) | Brier* (Mean ± Std) | Log Loss* (Mean ± Std) | AP (Tanısal OOF) | ROC-AUC (Tanısal OOF) |
|---|---|---:|---:|---:|---:|---:|---:|
| `baseline_gb_region_included` | `baseline` | 0.1875 ± 0.0246 | 0.5844 ± 0.0522 | 0.1339 ± 0.0051 | 0.4400 ± 0.0218 | 0.1711 | 0.5819 |
| `baseline_gb_region_included` | `tuned` | 0.1740 ± 0.0179 | 0.5858 ± 0.0474 | 0.1257 ± 0.0037 | 0.4141 ± 0.0152 | 0.1649 | 0.5825 |
| `baseline_gb_region_excluded` | `baseline` | 0.1774 ± 0.0268 | 0.5816 ± 0.0563 | 0.1343 ± 0.0059 | 0.4380 ± 0.0233 | 0.1659 | 0.5778 |
| `baseline_gb_region_excluded` | `tuned` | 0.1763 ± 0.0149 | 0.5888 ± 0.0353 | 0.1274 ± 0.0066 | 0.4184 ± 0.0221 | 0.1686 | 0.5835 |
| `balanced_gb_region_included` | `baseline` | 0.1860 ± 0.0186 | 0.5777 ± 0.0417 | 0.2104 ± 0.0104 | 0.5977 ± 0.0263 | 0.1673 | 0.5756 |
| `balanced_gb_region_included` | `tuned` | 0.1806 ± 0.0237 | 0.5883 ± 0.0441 | 0.2339 ± 0.0044 | 0.6506 ± 0.0117 | 0.1677 | 0.5877 |
| `balanced_gb_region_excluded` | `baseline` | 0.1907 ± 0.0154 | 0.5927 ± 0.0454 | 0.2093 ± 0.0071 | 0.5942 ± 0.0185 | 0.1772 | 0.5898 |
| `balanced_gb_region_excluded` | `tuned` | 0.1771 ± 0.0146 | 0.5820 ± 0.0426 | 0.2305 ± 0.0052 | 0.6415 ± 0.0113 | 0.1652 | 0.5742 |

*(*) Brier Score ve Log Loss kalibre edilmemiş olasılıklar üzerinden hesaplanmıştır.*

---

## 6. Paired Fold Değerlendirmeleri (`Tuned - Baseline`)

| Konfigürasyon | AP Farkı (Mean ± Std) | AP (İ/K/E) | ROC-AUC Farkı (Mean ± Std) | ROC-AUC (İ/K/E) | Brier* Farkı (Mean ± Std) | Log Loss* Farkı (Mean ± Std) |
|---|---:|:---:|---:|:---:|---:|---:|
| `baseline_gb_region_included` | -0.0135 ± 0.0244 | 1/4/0 | +0.0014 ± 0.0429 | 3/2/0 | -0.0082 ± 0.0032 | -0.0260 ± 0.0117 |
| `baseline_gb_region_excluded` | -0.0011 ± 0.0242 | 2/2/1 | +0.0072 ± 0.0408 | 2/2/1 | -0.0069 ± 0.0052 | -0.0197 ± 0.0162 |
| `balanced_gb_region_included` | -0.0054 ± 0.0272 | 2/3/0 | +0.0106 ± 0.0522 | 3/2/0 | +0.0235 ± 0.0085 | +0.0529 ± 0.0212 |
| `balanced_gb_region_excluded` | -0.0136 ± 0.0155 | 1/4/0 | -0.0107 ± 0.0292 | 2/3/0 | +0.0212 ± 0.0069 | +0.0473 ± 0.0178 |

### Fold Bazında Seçilen Hiperparametreler (`Tuned`)

| Konfigürasyon | Fold | İç CV En İyi AP | Dış Validation AP | n_estimators | learning_rate | max_depth | min_samples_leaf |
|---|---:|---:|---:|---:|---:|---:|---:|
| `baseline_gb_region_included` | 0 | 0.1853 | 0.1895 | 150 | 0.05 | 2 | 5 |
| `baseline_gb_region_included` | 1 | 0.2256 | 0.1662 | 100 | 0.05 | 2 | 10 |
| `baseline_gb_region_included` | 2 | 0.2356 | 0.1607 | 100 | 0.10 | 1 | 10 |
| `baseline_gb_region_included` | 3 | 0.1752 | 0.1967 | 100 | 0.05 | 2 | 5 |
| `baseline_gb_region_included` | 4 | 0.2364 | 0.1569 | 100 | 0.10 | 2 | 5 |
| `baseline_gb_region_excluded` | 0 | 0.1892 | 0.1876 | 150 | 0.05 | 2 | 5 |
| `baseline_gb_region_excluded` | 1 | 0.2240 | 0.1649 | 150 | 0.10 | 2 | 10 |
| `baseline_gb_region_excluded` | 2 | 0.2366 | 0.1613 | 100 | 0.10 | 1 | 10 |
| `baseline_gb_region_excluded` | 3 | 0.1785 | 0.1958 | 100 | 0.05 | 1 | 5 |
| `baseline_gb_region_excluded` | 4 | 0.2382 | 0.1719 | 100 | 0.10 | 3 | 1 |
| `balanced_gb_region_included` | 0 | 0.1828 | 0.1912 | 150 | 0.05 | 1 | 5 |
| `balanced_gb_region_included` | 1 | 0.2234 | 0.2061 | 100 | 0.10 | 1 | 10 |
| `balanced_gb_region_included` | 2 | 0.2317 | 0.1600 | 150 | 0.05 | 1 | 10 |
| `balanced_gb_region_included` | 3 | 0.1765 | 0.1948 | 100 | 0.05 | 2 | 5 |
| `balanced_gb_region_included` | 4 | 0.2188 | 0.1513 | 150 | 0.10 | 2 | 5 |
| `balanced_gb_region_excluded` | 0 | 0.1878 | 0.1860 | 100 | 0.05 | 2 | 5 |
| `balanced_gb_region_excluded` | 1 | 0.2188 | 0.1670 | 150 | 0.10 | 2 | 10 |
| `balanced_gb_region_excluded` | 2 | 0.2379 | 0.1611 | 150 | 0.05 | 1 | 10 |
| `balanced_gb_region_excluded` | 3 | 0.1826 | 0.1973 | 100 | 0.05 | 2 | 5 |
| `balanced_gb_region_excluded` | 4 | 0.2205 | 0.1743 | 150 | 0.05 | 2 | 5 |

---

## 7. Top-K Kapasite Sonuçları (Outer Validation, Fold Mean ± Std)

> [!IMPORTANT]
> **Top-K Değerlendirme Kuralı**: Aşağıdaki değerler her outer validation fold'unda ayrı ayrı hesaplanan Top-K metriklerinin `Mean ± Std` özetidir. Farklı fold modellerinin ürettiği olasılıkları tek bir global Top-K listesinde birleştirip sıralamak üretim operasyonunu temsil etmez; bu nedenle pooled Top-K sonuçları ana model seçimi veya üretim kapasitesi kararı için kullanılmamıştır.

| Konfigürasyon | Varyant | Top %5 Prec / Lift | Top %10 Prec / Lift | Top %15 Prec / Lift | Top %20 Prec / Lift | Top %20 Recall |
|---|---|---|---|---|---|---|
| `baseline_gb_region_included` | `baseline` | 0.1333 (0.91x) | 0.1750 (1.19x) | 0.1838 (1.26x) | 0.1755 (1.20x) | 0.2368 ± 0.0741 |
| `baseline_gb_region_included` | `tuned` | 0.0500 (0.34x) | 0.1417 (0.96x) | 0.1676 (1.14x) | 0.1755 (1.20x) | 0.2360 ± 0.0446 |
| `baseline_gb_region_excluded` | `baseline` | 0.1167 (0.80x) | 0.1667 (1.14x) | 0.1514 (1.03x) | 0.1755 (1.20x) | 0.2368 ± 0.0597 |
| `baseline_gb_region_excluded` | `tuned` | 0.1500 (1.03x) | 0.1500 (1.03x) | 0.1784 (1.22x) | 0.1918 (1.31x) | 0.2586 ± 0.0808 |
| `balanced_gb_region_included` | `baseline` | 0.1333 (0.91x) | 0.1583 (1.08x) | 0.1514 (1.03x) | 0.1592 (1.09x) | 0.2144 ± 0.0458 |
| `balanced_gb_region_included` | `tuned` | 0.1000 (0.67x) | 0.1333 (0.91x) | 0.1405 (0.96x) | 0.1714 (1.17x) | 0.2305 ± 0.0623 |
| `balanced_gb_region_excluded` | `baseline` | 0.2000 (1.36x) | 0.1833 (1.25x) | 0.1838 (1.25x) | 0.1796 (1.23x) | 0.2422 ± 0.0616 |
| `balanced_gb_region_excluded` | `tuned` | 0.1000 (0.68x) | 0.1167 (0.79x) | 0.1568 (1.07x) | 0.1551 (1.06x) | 0.2090 ± 0.0577 |

---

## 8. Grafik ve Yorumlar

Dört konfigürasyonun baseline ve tuned Average Precision karşılaştırması `hyperparameter_comparison.png` dosyasına kaydedilmiştir.

---

## 9. Metodolojik Sınırlılıklar

1. **Veri Seti Büyüklüğü**: Veri seti toplam 1,242 gözlem, 182 pozitif (%14.65) ve 1,060 negatif örnek içermektedir.
2. **Fold Başına Pozitif Örnek Sayısı**: 5-fold outer CV düzeninde her fold başına yaklaşık 36.4 pozitif örnek düşmektedir.
3. **Mean ± Std Yorumu**: Raporlanan `Mean ± Std` değerleri güven aralığı veya istatistiksel anlamlılık kanıtı değildir.
4. **Nested CV ve Seçim Yanlılığı**: Nested CV, hiperparametre seçiminden kaynaklı outer validation sızıntısını önler; ancak önceki deneylerde aynı veri seti ve split yapısının tekrar kullanılmış olması nedeniyle tüm deney geçmişi açısından seçim yanlılığı riski tamamen ortadan kalkmış sayılmaz.
5. **Çoklu Konfigürasyon Seçimi Yanlılığı ve Bağımsız Test Seti Yokluğu**: Tamamen bağımsız (hold-out) bir dış test seti mevcut değildir. Dört konfigürasyonun aynı outer CV bölmeleri üzerinde karşılaştırılması ve bu sonuçlardan bir kazanan seçilmesi, seçilen modelin bağımsız veri üzerindeki performansını tarafsız biçimde ölçmez; nihai performans iddiası için bağımsız bir test veri seti veya ayrıca tasarlanmış dış değerlendirme gerekir.
6. **İyileşme Garantisi Olmaması**: Hiperparametre optimizasyonunun baseline modele kıyasla genelleme performansı artışı sağlaması garanti değildir.
7. **Kalibrasyonsuz Olasılıklar**: Bu deneyde olasılık kalibrasyonu uygulanmamıştır; Brier Score ve Log Loss kalibre edilmemiş olasılıklar üzerinden hesaplanmıştır.
8. **Birleştirilmiş OOF ve Top-K Sınırlılığı**: Birleştirilmiş OOF AP ve ROC-AUC değerleri yalnızca tanısal/yardımcı amaçlıdır; farklı fold modellerinin olasılıklarını tek bir global Top-K listesinde sıralamak üretim operasyonunu temsil etmez ve üretim kapasitesi kararı için kullanılmamalıdır.

---

## 10. Sonuç ve Öneriler

- **Hiperparametre Optimizasyonu Bulgusu**: Dört konfigürasyonun **hiçbirinde** (`0/4`) `tuned` modelin outer-fold ortalama Average Precision (AP) değeri `baseline` değerini aşmamıştır. Hiperparametre optimizasyonu bu arama uzayında baseline modele karşı AP iyileşmesi sağlamadığı için mevcut sabit `baseline` estimator yapısının korunması daha makuldür.
- **En Yüksek Gözlenen Baseline AP**: `balanced_gb_region_excluded` konfigürasyonunda **0.1907 ± 0.0154** olarak gözlenmiştir (aynı konfigürasyonun `tuned` AP değeri: **0.1771 ± 0.0146**; paired AP farkı: **-0.0136 ± 0.0155**; paired fold sonuçları: **1 iyileşen / 4 kötüleşen / 0 eşit**).
- **İkincil Metrikler (Brier, Log Loss ve Top-K)**: Bu deneyde olasılık kalibrasyonu uygulanmadığı için `Brier Score` ve `Log Loss` değerleri kalibre edilmemiş olasılıkları yansıtır ve ana model seçme ölçütü değildir (ana ölçüt **AP** olarak korunmuştur). Outer-fold Top-K sıralamasında `top_10_precision` açısından en yüksek ortalama `balanced_gb_region_excluded` (`baseline`) ile **0.1833** (Lift: **1.25x**) olarak gözlenmiştir.
- **Önceki Kalibrasyon Deneyiyle İlişki**: Önceki olasılık kalibrasyonu deneyinde `balanced_gb_region_excluded` baseline konfigürasyonu için Sigmoid kalibrasyonu olumlu sonuç vermişti (referans benchmark AP ≈ `0.1907`, ROC-AUC ≈ `0.5927`). Mevcut baseline aday değişmediği için aynı kalibrasyon çalışmasının gereksiz yere yeniden tekrarlanmasına gerek yoktur; önceki Sigmoid kalibrasyon sonucu bu baseline aday için referans olarak korunabilir. Bununla birlikte farklı veri veya pipeline koşullarında kalibrasyonun yeniden doğrulanması gerekebilir.
- **Metodolojik Uyarı**: En yüksek CV ortalamasına sahip baseline konfigürasyonu kesin ve bağımsız olarak kanıtlanmış bir production modeli değildir. Dört konfigürasyon aynı outer CV split'leri üzerinde karşılaştırılmıştır, bağımsız bir hold-out test seti bulunmamaktadır ve ulaşılan sonuç yalnızca gözlenen CV performansına dayanmaktadır.
