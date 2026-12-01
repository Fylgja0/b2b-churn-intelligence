# Feature Ablation ve Feature Engineering v1.1.0 (Slim-No-Lag) Deney Raporu

## 1. Yönetici Özeti

Bu rapor, B2B SaaS Churn Intelligence projesinde `target_churn_365d` hedefi (1.242 gözlem, 182 pozitif / %14,65 churn oranı) üzerinde gerçekleştirilen **Feature Ablation** ve **Slim-No-Lag (v1.1.0)** doğrulama deneylerinin sonuçlarını özetlemektedir.

Deneyler sonucunda:
- **v1.0.0**'da yer alan 12 öznitelikten 4'ü (`account_created_at_missing_flag`, `subscription_start_quarter`, `plan_monthly_price`, `plan_included_seats`) sıfır varyans veya birebir türetilebilirlik/kolinearite nedeniyle çıkarılmıştır; bu sadeleştirme ile baseline performansının genel olarak korunduğu gözlemlenmiştir.
- Aday özellik olarak test edilen **`account_to_subscription_lag_days`**, aynı CV bölünmeleri üzerinde **Slim-No-Lag** sürümüne kıyasla daha düşük ortalama metrikler verdiği için kalıcı pipeline'a **eklenmemiştir**.
- Kalıcı modelleme veri seti **8 öznitelikli Slim-No-Lag (v1.1.0)** yapısına (`region_included`: 7 öznitelik [4 kategorik, 3 sayısal]; `region_excluded`: 6 öznitelik [3 kategorik, 3 sayısal]) geçirilmiştir.
- **Nihai model henüz seçilmemiştir**; bu aşama yalnızca baseline feature setinin sadeleştirilmesi ve tutarlılığının kontrol edilmesini kapsamaktadır. Gözlemlenen CV farkları fold standart sapmaları dahilinde değerlendirilmeli ve ileri aşamalarda ek doğrulama ile ele alınmalıdır.

---

## 2. Karşılaştırılan Özellik Setleri

| Deney Sürümü | Toplam Öznitelik | `region_included` | `region_excluded` | Fark / Açıklama |
|---|---:|---:|---:|---|
| **v1.0.0 Baseline** (`churn-model-family-pilot`) | 12 | 11 (4 kat, 7 say) | 10 (3 kat, 7 say) | İlk tam baseline özellik seti |
| **Lag-Ablation** (`churn-feature-ablation`) | 8 | 7 (4 kat, 3 say) | 6 (3 kat, 3 say) | `account_age_days_at_t0` yerine `account_to_subscription_lag_days` |
| **v1.1.0 Slim-No-Lag** (`churn-feature-final-check`) | 8 | 7 (4 kat, 3 say) | 6 (3 kat, 3 say) | 4 yedekli/sabit sütun çıkarıldı, `account_age_days_at_t0` korundu |

### Çıkarılan 4 Özelliğin Gerekçeleri
1. `account_created_at_missing_flag`: Mevcut 1.242 kişilik kohortun tamamında `0` değerini almaktadır (sıfır varyans). Gelecekte veri kapsamı değişirse yeniden değerlendirilmelidir.
2. `subscription_start_quarter`: `subscription_start_month` değişkeninden deterministik olarak türetilebilmektedir.
3. `plan_monthly_price`: Mevcut plan kataloğunda `plan_name` tarafından birebir (1:1) belirlenmektedir.
4. `plan_included_seats`: Mevcut plan kataloğunda `plan_name` tarafından birebir (1:1) belirlenmektedir.

---

## 3. Deney Sonuçları Karşılaştırması (`target_churn_365d`, 5-Fold Stratified CV)

Tüm deneylerde aynı 1.242 gözlem, aynı 5-fold `StratifiedKFold(random_state=42)` bölünmeleri, aynı 4 baseline algoritma ve aynı değerlendirme metrikleri kullanılmıştır. Birincil karşılaştırma metriği **Average Precision (AP)**'dir.

> [!NOTE]
> **Metodolojik Not (`Ortalama ± Değer` Gösterimi)**: Tablolardaki `Ortalama ± Değer` ifadeleri 5 fold üzerindeki aritmetik ortalama ve standart sapmayı (`mean ± std`) göstermektedir. Bu değerler **güven aralığı (confidence interval) veya istatistiksel anlamlılık testi sonucu değildir**; fold'lar arası değişkenliği özetlemek amacıyla raporlanmıştır. Tüm sürümler aynı CV bölünmeleri üzerinde çalıştırıldığı için modeller arası küçük farklar tek başına anlamlılık kanıtı olarak yorumlanmamalıdır.

### 3.1. Senaryo A: `region_included`

| Model | Sürüm | Average Precision (AP) | ROC-AUC | Brier Score |
|---|---|---:|---:|---:|
| `gradient_boosting` | v1.0.0 Baseline (11 feat) | 0.1880 ± 0.0253 | 0.5820 ± 0.0452 | 0.1342 ± 0.0059 |
| `gradient_boosting` | Lag-Ablation (7 feat) | 0.1676 ± 0.0188 | 0.5594 ± 0.0508 | 0.1370 ± 0.0061 |
| `gradient_boosting` | **v1.1.0 Slim-No-Lag (7 feat)** | **0.1875 ± 0.0246** | **0.5844 ± 0.0522** | **0.1339 ± 0.0051** |
| `logistic_regression` | v1.0.0 Baseline (11 feat) | 0.1796 ± 0.0273 | 0.5559 ± 0.0203 | 0.1257 ± 0.0013 |
| `logistic_regression` | Lag-Ablation (7 feat) | 0.1744 ± 0.0276 | 0.5499 ± 0.0220 | 0.1260 ± 0.0011 |
| `logistic_regression` | **v1.1.0 Slim-No-Lag (7 feat)** | **0.1768 ± 0.0224** | **0.5498 ± 0.0207** | **0.1258 ± 0.0010** |
| `random_forest` | v1.0.0 Baseline (11 feat) | 0.1731 ± 0.0176 | 0.5487 ± 0.0378 | 0.1444 ± 0.0037 |
| `random_forest` | Lag-Ablation (7 feat) | 0.1607 ± 0.0150 | 0.5233 ± 0.0322 | 0.1392 ± 0.0043 |
| `random_forest` | **v1.1.0 Slim-No-Lag (7 feat)** | **0.1684 ± 0.0154** | **0.5483 ± 0.0329** | **0.1443 ± 0.0037** |
| `dummy` (Referans) | Tüm Sürümler | 0.1465 ± 0.0019 | 0.5000 ± 0.0000 | 0.1251 ± 0.0013 |

### 3.2. Senaryo B: `region_excluded`

| Model | Sürüm | Average Precision (AP) | ROC-AUC | Brier Score |
|---|---|---:|---:|---:|
| `logistic_regression` | v1.0.0 Baseline (10 feat) | 0.1839 ± 0.0257 | 0.5686 ± 0.0224 | 0.1250 ± 0.0012 |
| `logistic_regression` | Lag-Ablation (6 feat) | 0.1768 ± 0.0261 | 0.5621 ± 0.0239 | 0.1253 ± 0.0011 |
| `logistic_regression` | **v1.1.0 Slim-No-Lag (6 feat)** | **0.1805 ± 0.0175** | **0.5614 ± 0.0211** | **0.1251 ± 0.0011** |
| `random_forest` | v1.0.0 Baseline (10 feat) | 0.1746 ± 0.0200 | 0.5561 ± 0.0358 | 0.1495 ± 0.0090 |
| `random_forest` | Lag-Ablation (6 feat) | 0.1604 ± 0.0116 | 0.5359 ± 0.0382 | 0.1459 ± 0.0048 |
| `random_forest` | **v1.1.0 Slim-No-Lag (6 feat)** | **0.1785 ± 0.0201** | **0.5596 ± 0.0228** | **0.1496 ± 0.0071** |
| `gradient_boosting` | v1.0.0 Baseline (10 feat) | 0.1741 ± 0.0219 | 0.5723 ± 0.0551 | 0.1348 ± 0.0053 |
| `gradient_boosting` | Lag-Ablation (6 feat) | 0.1714 ± 0.0256 | 0.5666 ± 0.0403 | 0.1372 ± 0.0065 |
| `gradient_boosting` | **v1.1.0 Slim-No-Lag (6 feat)** | **0.1774 ± 0.0268** | **0.5816 ± 0.0563** | **0.1343 ± 0.0059** |
| `dummy` (Referans) | Tüm Sürümler | 0.1465 ± 0.0019 | 0.5000 ± 0.0000 | 0.1251 ± 0.0013 |

---

## 4. Slim-No-Lag (v1.1.0) Kararının Gerekçesi

1. **`account_to_subscription_lag_days` Reddedildi**:
   - `region_included` senaryosunda `gradient_boosting` AP değeri Slim-No-Lag'da **0.1875** iken Lag-Ablation'da **0.1676**'ya (-0.0199), `random_forest` AP değeri **0.1684**'ten **0.1607**'ye, `logistic_regression` AP değeri **0.1768**'den **0.1744**'e düşmüştür.
   - `region_excluded` senaryosunda da tüm gerçek modellerde (`logistic_regression`: 0.1805 -> 0.1768; `random_forest`: 0.1785 -> 0.1604; `gradient_boosting`: 0.1774 -> 0.1714) performans kaybı gözlenmiştir.
   - Bu nedenle `account_to_subscription_lag_days` kalıcı pipeline'a dahil edilmemiştir.

2. **Sadeleştirilmiş 8 Öznitelikle Korunan Performans ve Küçük Sayısal Farklar**:
   - Dört yedekli/sabit özniteliğin çıkarılmasıyla baseline performansının genel olarak korunduğu gözlemlenmiştir. `region_included` senaryosunda `gradient_boosting` AP değeri neredeyse aynı kalmış (0.1880 -> 0.1875), ROC-AUC (0.5820 -> 0.5844) ve Brier Score (0.1342 -> 0.1339) metriklerinde ise küçük sayısal iyileşmeler görülmüştür.
   - `region_excluded` senaryosunda `random_forest` (AP: 0.1746 -> 0.1785) ve `gradient_boosting` (AP: 0.1741 -> 0.1774, ROC-AUC: 0.5723 -> 0.5816) modellerinde küçük sayısal artışlar kaydedilmiştir.
   - Bu farklar 5-fold standart sapmalarıyla kıyaslandığında mütevazı düzeydedir; dolayısıyla kanıtlanmış veya istatistiksel olarak anlamlı bir genelleme artışı olarak değil, daha sade özellik setinin performansı koruduğuna işaret eden ve ek doğrulama gerektiren gözlemler olarak değerlendirilmelidir.

3. **Daha Temiz ve Bakımı Kolay Şema**:
   - `plans` tablosundan yalnızca `plan_id` ve `plan_name` alınarak gereksiz fiyat/koltuk join ve kolinearite yükü kaldırılmıştır.
   - Çıkarılan tüm alanlar `feature_manifest.json` (`version: 1.1.0`) içindeki `excluded_columns` bölümünde gerekçeleriyle belgelenmiştir.
   - Sonuç olarak, baseline performansını genel olarak koruyan ve gereksiz özellikleri azaltarak şemayı sadeleştiren **8 öznitelikli Slim-No-Lag (v1.1.0)** yapısı kalıcı baseline feature seti olarak benimsenmiş; nihai model seçimi ve olası ek doğrulama adımları sonraki modelleme fazına bırakılmıştır.
