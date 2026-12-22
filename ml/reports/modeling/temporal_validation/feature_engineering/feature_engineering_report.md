# Kontrollü Zaman-Noktası Özellik Mühendisliği Deney Raporu

## 1. Deney Amacı ve Kapsamı

Bu deney, yalnızca **`T0 = 2023-12-31`** eğitim kohortu üzerinde nokta-zaman güvenli (point-in-time-safe) aday öznitelik dönüşümlerini **5-katlı katmanlı çapraz doğrulama (StratifiedKFold)** ile karşılaştırır.

> [!IMPORTANT]
> - **2024 kohortu bu deneyde KESİNLİKLE kullanılmamıştır.**
> - **Bu sonuçlar bağımsız dış doğrulama veya üretim hazırlığı kanıtı değildir.**
> - Fold standart sapmaları (`mean ± std`) güven aralığı veya istatistiksel anlamlılık testi değildir.

## 2. Eğitim Kohortu ve Hedef Dağılımı

- **Gözlem Tarihi ($T_0$):** `2023-12-31` | **Kesim Tarihi:** `2025-12-31`
- **Hedef Değişken:** `target_churn_365d`
- **Gözlem Sayısı:** **660** (Pozitif: **128** [%19.39], Negatif: **532**)

## 3. Aday Özellik Tanımları

1. **`baseline`**: Mevcut 1.1.0 özellik seti (`region_included` / `region_excluded`).
2. **`activation_lag_added`**: `account_subscription_activation_lag_days = (started_at - created_at).days` eklenir.
3. **`cyclical_month_replacement`**: `subscription_start_month` yerine `sin`/`cos` (`angle = 2π * (month - 1) / 12`) konur.
4. **`log1p_tenure_replacement`**: `subscription_tenure_days_at_t0` yerine `log1p(subscription_tenure_days_at_t0)` konur (`account_age_days_at_t0` korunur).
5. **`combined_all`**: Üç dönüşümün tamamı uygulanır.

## 4. Çapraz Doğrulama Metodolojisi

- **Strateji:** `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)`
- **Ortak Bölünme Parmak İzi:** `b27ec0a1df5a232dc2fc80c1e2243638bd8c386690eaa29088be5706c9b60036`
- Tüm ölçekleme, eksik değer doldurma ve one-hot kodlama adımları yalnızca her eğitim fold'u içinde fit edilmiştir.

## 5. Dummy Prior Referansı

| Senaryo | AP (mean ± std) | ROC-AUC (mean ± std) | Brier Score (mean ± std) | Log Loss (mean ± std) |
|---|---:|---:|---:|---:|
| `region_included` | 0.1939 ± 0.0041 | 0.5000 ± 0.0000 | 0.1563 ± 0.0025 | 0.4919 ± 0.0053 |
| `region_excluded` | 0.1939 ± 0.0041 | 0.5000 ± 0.0000 | 0.1563 ± 0.0025 | 0.4919 ± 0.0053 |

## 6. Aday Karşılaştırma Tablosu

| Senaryo | Model | Aday | Özellik | AP (mean ± std) | ROC-AUC (mean ± std) | Brier (mean ± std) | Log Loss (mean ± std) |
|---|---|---|---:|---:|---:|---:|---:|
| `region_included` | `logistic_regression` | `baseline` | 7 | 0.2076 ± 0.0267 | 0.4888 ± 0.0567 | 0.1609 ± 0.0048 | 0.5059 ± 0.0129 |
| `region_included` | `random_forest` | `baseline` | 7 | 0.2040 ± 0.0171 | 0.4641 ± 0.0475 | 0.1851 ± 0.0089 | 0.5898 ± 0.0312 |
| `region_included` | `gradient_boosting` | `baseline` | 7 | 0.2632 ± 0.0641 | 0.5397 ± 0.0407 | 0.1692 ± 0.0115 | 0.5347 ± 0.0258 |
| `region_included` | `logistic_regression` | `activation_lag_added` | 8 | 0.1940 ± 0.0261 | 0.4808 ± 0.0692 | 0.1622 ± 0.0060 | 0.5097 ± 0.0161 |
| `region_included` | `random_forest` | `activation_lag_added` | 8 | 0.2102 ± 0.0315 | 0.4907 ± 0.0773 | 0.1758 ± 0.0119 | 0.5564 ± 0.0410 |
| `region_included` | `gradient_boosting` | `activation_lag_added` | 8 | 0.2394 ± 0.0598 | 0.5398 ± 0.0729 | 0.1734 ± 0.0151 | 0.5433 ± 0.0430 |
| `region_included` | `logistic_regression` | `cyclical_month_replacement` | 8 | 0.2035 ± 0.0254 | 0.4827 ± 0.0527 | 0.1615 ± 0.0050 | 0.5079 ± 0.0138 |
| `region_included` | `random_forest` | `cyclical_month_replacement` | 8 | 0.2091 ± 0.0219 | 0.4639 ± 0.0501 | 0.1825 ± 0.0117 | 0.5852 ± 0.0410 |
| `region_included` | `gradient_boosting` | `cyclical_month_replacement` | 8 | 0.2601 ± 0.0579 | 0.5496 ± 0.0450 | 0.1675 ± 0.0119 | 0.5299 ± 0.0301 |
| `region_included` | `logistic_regression` | `log1p_tenure_replacement` | 7 | 0.2131 ± 0.0422 | 0.4938 ± 0.0534 | 0.1608 ± 0.0046 | 0.5056 ± 0.0126 |
| `region_included` | `random_forest` | `log1p_tenure_replacement` | 7 | 0.2015 ± 0.0164 | 0.4591 ± 0.0433 | 0.1857 ± 0.0083 | 0.5912 ± 0.0292 |
| `region_included` | `gradient_boosting` | `log1p_tenure_replacement` | 7 | 0.2635 ± 0.0639 | 0.5359 ± 0.0392 | 0.1695 ± 0.0112 | 0.5357 ± 0.0241 |
| `region_included` | `logistic_regression` | `combined_all` | 9 | 0.1946 ± 0.0208 | 0.4849 ± 0.0687 | 0.1626 ± 0.0059 | 0.5102 ± 0.0165 |
| `region_included` | `random_forest` | `combined_all` | 9 | 0.1992 ± 0.0212 | 0.4744 ± 0.0484 | 0.1773 ± 0.0095 | 0.5607 ± 0.0314 |
| `region_included` | `gradient_boosting` | `combined_all` | 9 | 0.2401 ± 0.0460 | 0.5465 ± 0.0577 | 0.1738 ± 0.0129 | 0.5445 ± 0.0370 |
| `region_excluded` | `logistic_regression` | `baseline` | 6 | 0.2032 ± 0.0310 | 0.4847 ± 0.0589 | 0.1600 ± 0.0040 | 0.5027 ± 0.0105 |
| `region_excluded` | `random_forest` | `baseline` | 6 | 0.2350 ± 0.0234 | 0.5176 ± 0.0399 | 0.1882 ± 0.0069 | 0.6041 ± 0.0364 |
| `region_excluded` | `gradient_boosting` | `baseline` | 6 | 0.2516 ± 0.0425 | 0.5476 ± 0.0479 | 0.1698 ± 0.0106 | 0.5305 ± 0.0247 |
| `region_excluded` | `logistic_regression` | `activation_lag_added` | 7 | 0.1911 ± 0.0230 | 0.4746 ± 0.0632 | 0.1613 ± 0.0048 | 0.5068 ± 0.0126 |
| `region_excluded` | `random_forest` | `activation_lag_added` | 7 | 0.2289 ± 0.0154 | 0.5377 ± 0.0662 | 0.1760 ± 0.0097 | 0.5510 ± 0.0395 |
| `region_excluded` | `gradient_boosting` | `activation_lag_added` | 7 | 0.2347 ± 0.0481 | 0.5535 ± 0.0517 | 0.1740 ± 0.0135 | 0.5394 ± 0.0332 |
| `region_excluded` | `logistic_regression` | `cyclical_month_replacement` | 7 | 0.1994 ± 0.0285 | 0.4800 ± 0.0548 | 0.1605 ± 0.0041 | 0.5044 ± 0.0112 |
| `region_excluded` | `random_forest` | `cyclical_month_replacement` | 7 | 0.2314 ± 0.0236 | 0.5201 ± 0.0507 | 0.1818 ± 0.0093 | 0.5854 ± 0.0422 |
| `region_excluded` | `gradient_boosting` | `cyclical_month_replacement` | 7 | 0.2277 ± 0.0320 | 0.5426 ± 0.0453 | 0.1709 ± 0.0096 | 0.5346 ± 0.0246 |
| `region_excluded` | `logistic_regression` | `log1p_tenure_replacement` | 6 | 0.2058 ± 0.0404 | 0.4962 ± 0.0574 | 0.1598 ± 0.0043 | 0.5019 ± 0.0111 |
| `region_excluded` | `random_forest` | `log1p_tenure_replacement` | 6 | 0.2372 ± 0.0309 | 0.5156 ± 0.0380 | 0.1880 ± 0.0062 | 0.6058 ± 0.0373 |
| `region_excluded` | `gradient_boosting` | `log1p_tenure_replacement` | 6 | 0.2445 ± 0.0380 | 0.5464 ± 0.0449 | 0.1703 ± 0.0104 | 0.5314 ± 0.0225 |
| `region_excluded` | `logistic_regression` | `combined_all` | 8 | 0.1958 ± 0.0185 | 0.4909 ± 0.0589 | 0.1616 ± 0.0048 | 0.5069 ± 0.0135 |
| `region_excluded` | `random_forest` | `combined_all` | 8 | 0.2336 ± 0.0213 | 0.5329 ± 0.0705 | 0.1749 ± 0.0109 | 0.5535 ± 0.0435 |
| `region_excluded` | `gradient_boosting` | `combined_all` | 8 | 0.2334 ± 0.0601 | 0.5419 ± 0.0672 | 0.1777 ± 0.0154 | 0.5498 ± 0.0407 |

## 7. Eşleştirilmiş Fold Farkları (Aday − Baseline)

| Senaryo | Model | Aday | ΔAP (mean) | AP (+/−) | ΔROC-AUC | ΔBrier | ΔLogLoss | Olasılık Kalitesi Uyarısı |
|---|---|---|---:|:---:|---:|---:|---:|:---:|
| `region_included` | `logistic_regression` | `activation_lag_added` | -0.0136 | 3/2 | -0.0080 | +0.0013 | +0.0038 | Hayır |
| `region_included` | `logistic_regression` | `cyclical_month_replacement` | -0.0041 | 1/4 | -0.0061 | +0.0006 | +0.0021 | Hayır |
| `region_included` | `logistic_regression` | `log1p_tenure_replacement` | +0.0056 | 3/2 | +0.0050 | -0.0001 | -0.0003 | Hayır |
| `region_included` | `logistic_regression` | `combined_all` | -0.0130 | 0/5 | -0.0039 | +0.0017 | +0.0043 | Hayır |
| `region_included` | `random_forest` | `activation_lag_added` | +0.0062 | 2/3 | +0.0266 | -0.0093 | -0.0334 | Hayır |
| `region_included` | `random_forest` | `cyclical_month_replacement` | +0.0051 | 3/2 | -0.0002 | -0.0026 | -0.0046 | Hayır |
| `region_included` | `random_forest` | `log1p_tenure_replacement` | -0.0026 | 1/4 | -0.0050 | +0.0006 | +0.0014 | Hayır |
| `region_included` | `random_forest` | `combined_all` | -0.0048 | 1/4 | +0.0103 | -0.0078 | -0.0291 | Hayır |
| `region_included` | `gradient_boosting` | `activation_lag_added` | -0.0238 | 1/4 | +0.0001 | +0.0042 | +0.0085 | Hayır |
| `region_included` | `gradient_boosting` | `cyclical_month_replacement` | -0.0031 | 3/2 | +0.0099 | -0.0017 | -0.0049 | Hayır |
| `region_included` | `gradient_boosting` | `log1p_tenure_replacement` | +0.0003 | 4/1 | -0.0039 | +0.0003 | +0.0009 | Hayır |
| `region_included` | `gradient_boosting` | `combined_all` | -0.0231 | 2/3 | +0.0068 | +0.0047 | +0.0098 | Hayır |
| `region_excluded` | `logistic_regression` | `activation_lag_added` | -0.0121 | 2/3 | -0.0101 | +0.0013 | +0.0041 | Hayır |
| `region_excluded` | `logistic_regression` | `cyclical_month_replacement` | -0.0039 | 1/4 | -0.0048 | +0.0005 | +0.0017 | Hayır |
| `region_excluded` | `logistic_regression` | `log1p_tenure_replacement` | +0.0025 | 4/1 | +0.0115 | -0.0002 | -0.0007 | Hayır |
| `region_excluded` | `logistic_regression` | `combined_all` | -0.0075 | 3/2 | +0.0062 | +0.0016 | +0.0042 | Hayır |
| `region_excluded` | `random_forest` | `activation_lag_added` | -0.0061 | 2/3 | +0.0201 | -0.0122 | -0.0531 | Hayır |
| `region_excluded` | `random_forest` | `cyclical_month_replacement` | -0.0037 | 2/3 | +0.0025 | -0.0065 | -0.0186 | Hayır |
| `region_excluded` | `random_forest` | `log1p_tenure_replacement` | +0.0022 | 2/3 | -0.0020 | -0.0002 | +0.0017 | Hayır |
| `region_excluded` | `random_forest` | `combined_all` | -0.0015 | 2/3 | +0.0153 | -0.0133 | -0.0506 | Hayır |
| `region_excluded` | `gradient_boosting` | `activation_lag_added` | -0.0169 | 3/2 | +0.0059 | +0.0042 | +0.0089 | Hayır |
| `region_excluded` | `gradient_boosting` | `cyclical_month_replacement` | -0.0238 | 0/5 | -0.0051 | +0.0011 | +0.0041 | Hayır |
| `region_excluded` | `gradient_boosting` | `log1p_tenure_replacement` | -0.0071 | 1/4 | -0.0012 | +0.0004 | +0.0009 | Hayır |
| `region_excluded` | `gradient_boosting` | `combined_all` | -0.0181 | 2/3 | -0.0057 | +0.0078 | +0.0193 | Hayır |

## 8. Metodolojik Sınırlamalar

- Eğitim kohortu küçüktür (`n=660`, `128` pozitif); küçük AP değişimleri gürültüden ayırt edilemeyebilir.
- Yalnızca 6 (`region_excluded`) / 7 (`region_included`) temel statik/takvim özelliği ve bunların türevleri kullanılmıştır; ürün kullanım veya destek sinyalleri kaynak veride yoktur.
- Olasılık kalibrasyonu ve eşik optimizasyonu bu deneyde uygulanmamıştır.
