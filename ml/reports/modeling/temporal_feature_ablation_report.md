# Zamansal Özellik Ablation Deneyi Raporu (`account_age_days_at_t0` vs `subscription_tenure_days_at_t0`)

## 1. Deneyin Amacı

Mevcut **Feature Engineering v1.1.0 (Slim-No-Lag)** veri setinde yer alan iki zamansal sayısal özellik:
- `account_age_days_at_t0` ($T_0 - \text{created\_at}$)
- `subscription_tenure_days_at_t0` ($T_0 - \text{started\_at}$)

kohort üzerinde **Spearman $\rho = 0.998935$** düzeyinde çok yüksek sıralı korelasyon göstermektedir. Bu bağımsız deneyin amacı; bu iki yüksek korelasyonlu özelliğin birlikte kullanılmasının mı, yalnızca hesap yaşının mı, yoksa yalnızca abonelik kıdeminin mi daha iyi ve daha tutarlı model performansı ürettiğini aynı çapraz doğrulama bölünmeleri üzerinde incelemektir.

> [!NOTE]
> Bu deney yalnızca analiz amaçlıdır; kalıcı `feature_manifest.json`, `churn_modeling_dataset.csv`, `build_features.py` ve önceki baseline deney çıktıları değiştirilmemiştir.

---

## 2. Veri Seti ve Hedef Dağılımı

- **Veri Seti**: `ml/data/processed/modeling/churn_modeling_dataset.csv` (`version: 1.1.0`)
- **Veri Seti SHA-256 Parmak İzi**: `06834bedfca4671bee5b1bcc02562cacdccc544117f99da945db77c41b8e9537`
- **Gözlem Tarihi ($T_0$)**: `2024-12-31` | **Kapsam Bitiş Tarihi**: `2025-12-31`
- **Gözlem Sayısı**: **1.242** aktif abonelik (1:1 hesap-abonelik tane seviyesi)
- **Hedef Değişken**: `target_churn_365d`
  - **Pozitif (Churn = 1)**: **182** (%14,65)
  - **Negatif (Aktif = 0)**: **1.060** (%85,35)
- **Fold Dağılımları (`StratifiedKFold(n_splits=5, shuffle=True, random_state=42)`)**:
  - Fold 0 & 1: 993 eğitim (145 pozitif, %14,60) / 249 doğrulama (37 pozitif, %14,86)
  - Fold 2, 3 & 4: 994 eğitim (146 pozitif, %14,69) / 248 doğrulama (36 pozitif, %14,52)

---

## 3. Deney Varyantlarının Tanımı

Tüm varyantlar yalnızca deney sırasında bellek içinde (`temporal_feature_ablation.py`) oluşturulmuştur:

| Varyant | Kod Anahtarı | `account_age_days_at_t0` | `subscription_tenure_days_at_t0` | `region_included` Özellik Sayısı | `region_excluded` Özellik Sayısı |
|---|---|---:|---:|---:|---:|
| **Variant A – Both** | `variant_a_both` | Dahil | Dahil | 7 (4 kat, 3 say) | 6 (3 kat, 3 say) |
| **Variant B – Account Age Only** | `variant_b_account_age_only` | Dahil | Hariç | 6 (4 kat, 2 say) | 5 (3 kat, 2 say) |
| **Variant C – Subscription Tenure Only** | `variant_c_subscription_tenure_only` | Hariç | Dahil | 6 (4 kat, 2 say) | 5 (3 kat, 2 say) |

- Diğer tüm özellikler (`region` [`region_included` içinde], `segment`, `acquisition_channel`, `subscription_start_month`, `plan_name`) her üç varyantta da birebir aynıdır.

---

## 4. Deney Metodolojisi

- **Senaryolar**: `region_included` ve `region_excluded`
- **Modeller**: `dummy`, `logistic_regression`, `random_forest`, `gradient_boosting` (mevcut `ModelRegistry` varsayılan hiperparametreleri; yeni hiperparametre optimizasyonu, SMOTE, class weighting veya threshold tuning uygulanmamıştır)
- **Ön İşleme ve Sızıntı Koruması**:
  - `prepare_feature_matrix` ile metadata (`subscription_id`, `account_id`), hedef ve hariç tutulan sütunlar engellenmiştir.
  - Kategorik sütunlarda `SimpleImputer(strategy="constant", fill_value="Unknown")` + `OneHotEncoder(handle_unknown="ignore")`, sayısal sütunlarda `SimpleImputer(strategy="median")` (ve `logistic_regression` için `StandardScaler`) her fold içinde **yalnızca eğitim verisi** (`X.iloc[train_idx]`) üzerinde fit edilmiştir.
- **Paylaşılan CV Bölünmeleri**:
  - Tüm `3 varyant × 2 senaryo × 4 model = 24` koşumda aynı `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` bölünmeleri kullanılmıştır (`splits_fingerprint`: `54bcf2c87e11fc001de1d5a7b986909c200e67b10fbd3812677c284dc3bac321`).
- **Ölçümler**:
  - **Birincil metrik**: Average Precision (AP)
  - **İkincil metrikler**: ROC-AUC ve Brier Score

> [!NOTE]
> **Metodolojik Not (`Ortalama ± Değer` Gösterimi)**: Tablolardaki `Ortalama ± Değer` ifadeleri 5 fold üzerindeki aritmetik ortalama ve standart sapmayı (`mean ± std`) göstermektedir. Bu değerler **güven aralığı veya istatistiksel anlamlılık testi sonucu değildir**. İstatistiksel anlamlılık testi yapılmadığı için anlamlılık iddiasında bulunulmamıştır.

---

## 5. `region_included` Sonuçları

| Model | Varyant | Average Precision (AP) | ROC-AUC | Brier Score |
|---|---|---:|---:|---:|
| `gradient_boosting` | **Variant A – Both** | **0.1875 ± 0.0246** | **0.5844 ± 0.0522** | 0.1339 ± 0.0051 |
| `gradient_boosting` | Variant B – Account Age Only | 0.1780 ± 0.0115 | 0.5674 ± 0.0351 | **0.1335 ± 0.0040** |
| `gradient_boosting` | Variant C – Subscription Tenure Only | 0.1713 ± 0.0137 | 0.5765 ± 0.0463 | 0.1344 ± 0.0066 |
| `logistic_regression` | **Variant A – Both** | **0.1768 ± 0.0224** | 0.5498 ± 0.0207 | 0.1258 ± 0.0010 |
| `logistic_regression` | Variant B – Account Age Only | 0.1748 ± 0.0194 | 0.5482 ± 0.0202 | 0.1258 ± 0.0011 |
| `logistic_regression` | Variant C – Subscription Tenure Only | 0.1766 ± 0.0223 | **0.5500 ± 0.0206** | **0.1258 ± 0.0010** |
| `random_forest` | **Variant A – Both** | **0.1684 ± 0.0154** | **0.5483 ± 0.0329** | **0.1443 ± 0.0037** |
| `random_forest` | Variant B – Account Age Only | 0.1676 ± 0.0127 | 0.5285 ± 0.0414 | 0.1487 ± 0.0041 |
| `random_forest` | Variant C – Subscription Tenure Only | 0.1673 ± 0.0057 | 0.5297 ± 0.0385 | 0.1523 ± 0.0057 |
| `dummy` (Referans) | Tüm Varyantlar | 0.1465 ± 0.0019 | 0.5000 ± 0.0000 | 0.1251 ± 0.0013 |

---

## 6. `region_excluded` Sonuçları

| Model | Varyant | Average Precision (AP) | ROC-AUC | Brier Score |
|---|---|---:|---:|---:|
| `logistic_regression` | Variant A – Both | 0.1805 ± 0.0175 | 0.5614 ± 0.0211 | 0.1251 ± 0.0011 |
| `logistic_regression` | Variant B – Account Age Only | 0.1775 ± 0.0141 | 0.5588 ± 0.0206 | 0.1251 ± 0.0012 |
| `logistic_regression` | **Variant C – Subscription Tenure Only** | **0.1810 ± 0.0173** | **0.5623 ± 0.0211** | **0.1251 ± 0.0011** |
| `random_forest` | **Variant A – Both** | **0.1785 ± 0.0201** | **0.5596 ± 0.0228** | **0.1496 ± 0.0071** |
| `random_forest` | Variant B – Account Age Only | 0.1674 ± 0.0146 | 0.5350 ± 0.0219 | 0.1593 ± 0.0088 |
| `random_forest` | Variant C – Subscription Tenure Only | 0.1780 ± 0.0195 | 0.5442 ± 0.0462 | 0.1621 ± 0.0081 |
| `gradient_boosting` | Variant A – Both | 0.1774 ± 0.0268 | 0.5816 ± 0.0563 | 0.1343 ± 0.0059 |
| `gradient_boosting` | **Variant B – Account Age Only** | **0.1777 ± 0.0187** | 0.5790 ± 0.0410 | **0.1330 ± 0.0064** |
| `gradient_boosting` | Variant C – Subscription Tenure Only | 0.1776 ± 0.0159 | **0.5915 ± 0.0385** | 0.1343 ± 0.0083 |
| `dummy` (Referans) | Tüm Varyantlar | 0.1465 ± 0.0019 | 0.5000 ± 0.0000 | 0.1251 ± 0.0013 |

---

## 7. Fold Bazlı Karşılaştırmalar

### 7.1. Her Fold İçin Ayrı Average Precision (AP) Değerleri

| Senaryo | Model | Varyant | Fold 0 | Fold 1 | Fold 2 | Fold 3 | Fold 4 |
|---|---|---|---:|---:|---:|---:|---:|
| `region_included` | `gradient_boosting` | Variant A – Both | 0.1624 | 0.1993 | 0.1880 | 0.2219 | 0.1660 |
| `region_included` | `gradient_boosting` | Variant B – Account Age Only | 0.1754 | 0.1620 | 0.1764 | 0.1827 | 0.1937 |
| `region_included` | `gradient_boosting` | Variant C – Subscription Tenure Only | 0.1663 | 0.1553 | 0.1857 | 0.1855 | 0.1636 |
| `region_included` | `logistic_regression` | Variant A – Both | 0.1957 | 0.2063 | 0.1604 | 0.1618 | 0.1596 |
| `region_included` | `logistic_regression` | Variant B – Account Age Only | 0.1901 | 0.2011 | 0.1616 | 0.1616 | 0.1597 |
| `region_included` | `logistic_regression` | Variant C – Subscription Tenure Only | 0.1947 | 0.2065 | 0.1608 | 0.1617 | 0.1595 |
| `region_included` | `random_forest` | Variant A – Both | 0.1479 | 0.1659 | 0.1646 | 0.1732 | 0.1904 |
| `region_included` | `random_forest` | Variant B – Account Age Only | 0.1490 | 0.1705 | 0.1637 | 0.1710 | 0.1838 |
| `region_included` | `random_forest` | Variant C – Subscription Tenure Only | 0.1717 | 0.1619 | 0.1611 | 0.1737 | 0.1681 |
| `region_excluded` | `logistic_regression` | Variant A – Both | 0.1970 | 0.1983 | 0.1624 | 0.1629 | 0.1818 |
| `region_excluded` | `logistic_regression` | Variant B – Account Age Only | 0.1916 | 0.1935 | 0.1703 | 0.1630 | 0.1688 |
| `region_excluded` | `logistic_regression` | Variant C – Subscription Tenure Only | 0.1973 | 0.1987 | 0.1640 | 0.1630 | 0.1823 |
| `region_excluded` | `random_forest` | Variant A – Both | 0.1713 | 0.1683 | 0.2144 | 0.1692 | 0.1694 |
| `region_excluded` | `random_forest` | Variant B – Account Age Only | 0.1620 | 0.1552 | 0.1799 | 0.1540 | 0.1858 |
| `region_excluded` | `random_forest` | Variant C – Subscription Tenure Only | 0.1851 | 0.1834 | 0.2028 | 0.1511 | 0.1678 |
| `region_excluded` | `gradient_boosting` | Variant A – Both | 0.1562 | 0.1528 | 0.1877 | 0.2183 | 0.1719 |
| `region_excluded` | `gradient_boosting` | Variant B – Account Age Only | 0.1661 | 0.1507 | 0.1914 | 0.1868 | 0.1938 |
| `region_excluded` | `gradient_boosting` | Variant C – Subscription Tenure Only | 0.1735 | 0.1669 | 0.1844 | 0.2016 | 0.1616 |

*(Not: `dummy` modeli tüm fold'larda ve tüm varyantlarda birebir aynı tahminleri üretir; `AP` farkı tüm fold'larda `0.0000`dır.)*

### 7.2. Variant A'ya Göre Paired Fold AP Farkları (`Varyant - Variant A`)

| Senaryo | Model | Karşılaştırma | Ort. AP Farkı (Mean ± Std) | Min / Max Fark | Kazanan Fold (Pozitif / Negatif) | Ort. ROC-AUC Farkı | Ort. Brier Farkı |
|---|---|---|---:|---:|:---:|---:|---:|
| `region_included` | `gradient_boosting` | B vs A | -0.0095 ± 0.0298 | -0.0392 / +0.0277 | 2 / 3 | -0.0170 | -0.0005 |
| `region_included` | `gradient_boosting` | C vs A | -0.0163 ± 0.0222 | -0.0440 / +0.0039 | 1 / 4 | -0.0079 | +0.0005 |
| `region_included` | `logistic_regression` | B vs A | -0.0019 ± 0.0032 | -0.0055 / +0.0012 | 2 / 3 | -0.0016 | +0.0000 |
| `region_included` | `logistic_regression` | C vs A | -0.0001 ± 0.0005 | -0.0010 / +0.0004 | 2 / 3 | +0.0002 | -0.0000 |
| `region_included` | `random_forest` | B vs A | -0.0008 ± 0.0041 | -0.0067 / +0.0046 | 2 / 3 | -0.0199 | +0.0044 |
| `region_included` | `random_forest` | C vs A | -0.0011 ± 0.0165 | -0.0223 / +0.0238 | 2 / 3 | -0.0187 | +0.0081 |
| `region_excluded` | `logistic_regression` | B vs A | -0.0030 ± 0.0077 | -0.0130 / +0.0079 | 2 / 3 | -0.0027 | +0.0000 |
| `region_excluded` | `logistic_regression` | C vs A | +0.0005 ± 0.0006 | +0.0000 / +0.0016 | 5 / 0 | +0.0009 | -0.0000 |
| `region_excluded` | `random_forest` | B vs A | -0.0111 ± 0.0182 | -0.0344 / +0.0163 | 1 / 4 | -0.0246 | +0.0097 |
| `region_excluded` | `random_forest` | C vs A | -0.0005 ± 0.0148 | -0.0181 / +0.0151 | 2 / 3 | -0.0154 | +0.0125 |
| `region_excluded` | `gradient_boosting` | B vs A | +0.0003 ± 0.0200 | -0.0316 / +0.0219 | 3 / 2 | -0.0026 | -0.0013 |
| `region_excluded` | `gradient_boosting` | C vs A | +0.0002 ± 0.0150 | -0.0168 / +0.0173 | 2 / 3 | +0.0099 | +0.0000 |

---

## 8. Sonuçların Yorumu

1. **`region_included` Senaryosunda Durum**:
   - Üç gerçek modelin tamamında (`gradient_boosting`, `logistic_regression`, `random_forest`) ortalama AP açısından **Variant A – Both** en yüksek veya eşdeğer değeri almıştır.
   - `logistic_regression` ve `random_forest` için Variant B ve C kayıpları çok küçüktür (`-0.0001` ile `-0.0019` arası; fold kazançları 2/5).
   - `gradient_boosting` tarafında ise tek özelliğe düşüldüğünde AP ortalaması Variant B'de `-0.0095` (2/5 fold pozitif), Variant C'de `-0.0163` (1/5 fold pozitif) gerilemiştir; ancak fold bazlı farkların standart sapması (`0.0222–0.0298`) bu ortalama farklardan büyüktür.

2. **`region_excluded` Senaryosunda Durum**:
   - `logistic_regression` modelinde Variant C (Subscription Tenure Only), Variant A'ya göre 5 fold'un tamamında çok küçük bir artış göstermiştir (`+0.0005 ± 0.0006`, aralık `+0.0000` ile `+0.0016`).
   - `gradient_boosting` modelinde Variant A (`0.1774`), Variant B (`0.1777`) ve Variant C (`0.1776`) ortalama AP değerleri pratikte aynıdır (paired farklar `+0.0003` ve `+0.0002`, standart sapmalar `0.0150–0.0200`).
   - `random_forest` modelinde Variant B (`-0.0111`, 1/5 fold) düşüş gösterirken Variant C (`-0.0005`, 2/5 fold) Variant A'ya çok yakın kalmıştır.

3. **Modeller ve Senaryolar Arası Tutarlılık**:
   - İki özelliğin Spearman korelasyonu `0.998935` olmasına karşın, hiçbir tekli varyant (B veya C) tüm model ve bölge senaryolarında Variant A'yı tutarlı biçimde geçememiştir.
   - Tekli varyantlar arasında kıyaslama yapıldığında **Variant C (`subscription_tenure_days_at_t0`)**, `logistic_regression` (her iki senaryoda) ve `random_forest` (`region_excluded`) tarafında **Variant B (`account_age_days_at_t0`)**'ye göre daha istikrarlı görünmektedir; buna karşılık `region_included` + `gradient_boosting` kombinasyonunda Variant B (`0.1780`), Variant C'nin (`0.1713`) önünde kalmıştır.

---

## 9. Feature Seçimi Önerisi ve Metodolojik Sınırlılıklar

### Feature Seçimi Önerisi
- **Mevcut v1.1.0 (Variant A – Both) yapısının korunması önerilir**:
  - `account_age_days_at_t0` ve `subscription_tenure_days_at_t0` arasındaki fark küçük olsa da ağaç tabanlı modellerde (`gradient_boosting` ve `random_forest`) ikisinin birlikte yer alması performans kaybı yaratmamakta, `region_included` senaryosunda ise sayısal olarak en yüksek veya eşdeğer sonuçları vermektedir.
  - Lineer modelde (`logistic_regression`) `StandardScaler` ile birlikte kullanıldığında iki özelliğin birlikte bulunması AP (`region_included`: Both `0.1768` vs Tenure Only `0.1766`; `region_excluded`: Both `0.1805` vs Tenure Only `0.1810`) veya Brier Score (`region_included`: Both `0.125786` vs Tenure Only `0.125774`; `region_excluded`: Both `0.125065` vs Tenure Only `0.125053`) üzerinde belirgin bir bozulmaya yol açmamıştır; bu çok küçük sayısal farklar pratikte eşdeğer performans olarak değerlendirilmelidir.
- **İleride tekil özellik sadeleştirmesi gerekirse**:
  - Doğrusal yorumlanabilirlik veya kolinearite kısıtı nedeniyle iki özellikten yalnızca birinin seçilmesi zorunlu olursa, `subscription_tenure_days_at_t0` (**Variant C**) abonelik yaşam döngüsüyle doğrudan ilişkisi ve `region_excluded` / `logistic_regression` tutarlılığı nedeniyle öncelikli aday olarak değerlendirilebilir. Ancak mevcut veride acil bir çıkarma gereği gözlenmemektedir.

### Metodolojik Sınırlılıklar
1. **Küçük Örneklem ve Tekrarlı CV**: Kohort 1.242 satır ve 182 pozitif örnekten oluşmaktadır; 5 fold üzerindeki farkların standart sapmaları genellikle ortalama farkların üzerindedir.
2. **İstatistiksel Anlamlılık Testi Yokluğu**: Paired fold farkları raporlanmış olmakla birlikte, aynı veri üzerinde 5-fold CV bağımsız gözlem varsayımını sağlamadığı için resmi bir anlamlılık testi uygulanmamıştır.
3. **Nihai Model Seçimi Yapılmamıştır**: Bu çalışma yalnızca iki zamansal özelliğin göreceli katkısını incelemektedir; hiperparametre optimizasyonu, kalibrasyon ve nihai model seçimi sonraki aşamalara bırakılmıştır.
