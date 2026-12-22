# B2B Churn Intelligence — Hesap-Ayrık Zamansal Geri Test (Account-Disjoint Temporal Backtest) Değerlendirme Raporu

> [!WARNING]
> **Metodolojik Çerçeve — Hesap-Ayrık Zamansal Geri Test (Bağımsız Dış Tutma Değildir)**:
> Bu değerlendirme, hesap-ayrık bir zamansal geri testtir (account-disjoint temporal backtest); dokunulmamış bağımsız bir dış tutma (independent external holdout) değildir. 2024 kohortu daha önceki rastgele çapraz doğrulama (random-CV), özellik eksiltme (ablation) ve model seçimi deneylerinde zaten kullanılmıştır. Test metrikleri tanımlayıcı kanıttır; üretime hazır olunduğunun kanıtı değildir.

## 1. Veri Seti Parmak İzleri, Kohort Tarihleri ve Sıfır Çakışma Doğrulaması

| Bölünme | Gözlem Tarihi ($T_0$) | Etiket Penceresi Bitişi (Dahil) | Beyan Edilen Kesim Tarihi | Satır | Pozitif | Pozitif Oran | SHA-256 Parmak İzi |
|---|:---:|:---:|:---:|---:|---:|---:|---|
| Eğitim (Train) | `2023-12-31` | `2024-12-30` | `2025-12-31` | 660 | 128 | %19.39 | `2b8c5a7db032517c6af72752af26ec5c8359bd4b5590679b9b065be6be3f1a8b` |
| Hesap-Ayrık Test | `2024-12-31` | `2025-12-31` | `2025-12-31` | 710 | 129 | %18.17 | `7429c56fa952de7ac620a7e2eaf41b972d84cbb2002735e9b55aa7355b120e7d` |

- **Seçilen Hedef**: `target_churn_365d`
- **Hesap Çakışması (`account_id`)**: `0` (0 olduğu doğrulandı; bölünme içi tekillik zorunlu tutuldu)
- **Abonelik Çakışması (`subscription_id`)**: `0` (0 olduğu doğrulandı; bölünme içi tekillik zorunlu tutuldu)
- **Yetkili Tarih Kaynağı**: Gözlem tarihleri ve etiket pencereleri yalnızca `temporal_split_summary.json` dosyasından alınmıştır (`feature_manifest.json` içindeki varsayılan 2024 tarihinden alınmamıştır).

## 2. Yalnızca Eğitim Verisine Dayalı Model Karşılaştırması ve Seçim Sıralaması

- **Dış Çapraz Doğrulama (Outer CV) Stratejisi**: Yalnızca 660 satırlık eğitim veri seti üzerinde oluşturulan `StratifiedKFold` (`n_splits=5`, `shuffle=True`, `random_state=42`).
- **Seçim Kuralı**: Birincil metrik = dış katman ortalama **Average Precision (AP)**; ilk eşitlik bozucu = daha yüksek dış katman ortalama **ROC-AUC**; ikinci eşitlik bozucu = daha düşük dış katman ortalama **Brier Score**; son deterministik eşitlik bozucu = artan `candidate_id` sırası. Referans modeller (`dummy_prior`) bağlam sunmak amacıyla gösterilir ve kazanan seçiminin dışında tutulur.
- **Dağılım Notu**: Katman standart sapması (`± Std`), dış katmanlar arasındaki ampirik değişkenliği özetler; bir güven aralığı veya istatistiksel anlamlılık testi **değildir**.
- **Test Etiketi Kullanım Politikası**: Test etiketleri modelleme öncesi girdi bütünlüğü doğrulaması (ikili/sınıf kontrolleri ve bölünme özeti doğrulaması) sırasında okunmuş ve yalnızca nihai test değerlendirmesinde bir kez kullanılmıştır; aday sıralaması, hiperparametre araması veya model eğitiminde hiçbir zaman kullanılmamıştır.

| Karşılaştırma Sırası | Aday Kimliği (`candidate_id`) | Senaryo | Dengesizlik Yöntemi | Varyant | Dış AP (Ort. ± Std) | Dış ROC-AUC (Ort. ± Std) | Dış Brier (Ort. ± Std, kalibre edilmemiş) | Dış Log Loss (Ort. ± Std, kalibre edilmemiş) |
|---:|---|---|---|---|---:|---:|---:|---:|
| 1 | `baseline_gb_region_included__baseline` | `region_included` | `baseline` | `baseline` | 0.2632 ± 0.0641 | 0.5397 ± 0.0407 | 0.1692 ± 0.0115 | 0.5347 ± 0.0288 |
| 2 | `balanced_gb_region_included__baseline` | `region_included` | `balanced_sample_weight` | `baseline` | 0.2585 ± 0.0435 | 0.5544 ± 0.0343 | 0.2152 ± 0.0121 | 0.6281 ± 0.0281 |
| 3 | `baseline_gb_region_excluded__baseline` | `region_excluded` | `baseline` | `baseline` | 0.2516 ± 0.0425 | 0.5476 ± 0.0479 | 0.1698 ± 0.0106 | 0.5305 ± 0.0277 |
| 4 | `balanced_gb_region_excluded__baseline` | `region_excluded` | `balanced_sample_weight` | `baseline` | 0.2503 ± 0.0364 | 0.5626 ± 0.0346 | 0.2147 ± 0.0089 | 0.6191 ± 0.0230 |
| 5 | `baseline_gb_region_included__tuned` | `region_included` | `baseline` | `tuned` | 0.2397 ± 0.0604 | 0.5281 ± 0.0446 | 0.1636 ± 0.0083 | 0.5188 ± 0.0199 |
| 6 | `random_forest_region_excluded` | `region_excluded` | `baseline` | `baseline` | 0.2350 ± 0.0234 | 0.5176 ± 0.0399 | 0.1882 ± 0.0069 | 0.6041 ± 0.0407 |
| 7 | `baseline_gb_region_excluded__tuned` | `region_excluded` | `baseline` | `tuned` | 0.2302 ± 0.0521 | 0.5271 ± 0.0485 | 0.1666 ± 0.0091 | 0.5252 ± 0.0260 |
| 8 | `balanced_gb_region_excluded__tuned` | `region_excluded` | `balanced_sample_weight` | `tuned` | 0.2247 ± 0.0483 | 0.5313 ± 0.0524 | 0.2310 ± 0.0155 | 0.6552 ± 0.0350 |
| 9 | `balanced_gb_region_included__tuned` | `region_included` | `balanced_sample_weight` | `tuned` | 0.2245 ± 0.0373 | 0.5206 ± 0.0422 | 0.2279 ± 0.0167 | 0.6516 ± 0.0331 |
| 10 | `logistic_regression_region_included` | `region_included` | `baseline` | `baseline` | 0.2076 ± 0.0267 | 0.4888 ± 0.0567 | 0.1609 ± 0.0048 | 0.5059 ± 0.0145 |
| 11 | `random_forest_region_included` | `region_included` | `baseline` | `baseline` | 0.2040 ± 0.0171 | 0.4641 ± 0.0475 | 0.1851 ± 0.0089 | 0.5898 ± 0.0349 |
| 12 | `logistic_regression_region_excluded` | `region_excluded` | `baseline` | `baseline` | 0.2032 ± 0.0310 | 0.4847 ± 0.0589 | 0.1600 ± 0.0040 | 0.5027 ± 0.0118 |
| 13 | `dummy_prior` *(referans — seçim dışı)* | `region_included` | `baseline` | `baseline` | 0.1939 ± 0.0041 | 0.5000 ± 0.0000 | 0.1563 ± 0.0025 | 0.4919 ± 0.0059 |

- **Seçilen Aday**: `baseline_gb_region_included__baseline` (`Baseline GB (region_included) [baseline]`)

## 3. Tüm Eğitim Veri Seti Üzerinde Nihai Yeniden Eğitim (Refit)

- **Aday**: `baseline_gb_region_included__baseline` (`model=gradient_boosting`, `scenario=region_included`, `imbalance_method=baseline`, `variant=baseline`)
- **Kullanılan Eğitim Örnekleri**: 660 satır (128 pozitif)
- **Seçilen Özellikler (7)**: `region`, `segment`, `acquisition_channel`, `account_age_days_at_t0`, `subscription_tenure_days_at_t0`, `subscription_start_month`, `plan_name`
- **Seçilen Hiperparametreler**: `{"learning_rate": 0.1, "max_depth": 3, "min_samples_leaf": 1, "n_estimators": 100}`
- **Tam Eğitim Grid Search En İyi CV AP**: `Uygulanmadı (sabit baseline konfigürasyonu)`
- **Olasılık Kalibrasyonu / Eşik Optimizasyonu**: Bu aşamada uygulanmamıştır (`calibrated=False`, `threshold_optimized=False`).
- **Model Artifact Politikası**: Herhangi bir üretim veya prototip `.joblib` model artifact'ı kaydedilmemiş veya üzerine yazılmamıştır.

## 4. Nihai Hesap-Ayrık Test Değerlendirmesi

710 satırlık hesap-ayrık test veri seti üzerinde tek seferde değerlendirilmiştir (129 pozitif, %18.17 pozitif oranı):

### Olasılık ve Sabit Eşik Metrikleri

| Metrik | Değer | Notlar |
|---|---:|---|
| **Average Precision (AP)** | **0.1952** | Birincil sıralama metriği |
| **ROC-AUC** | **0.4927** | Ayrıştırma metriği |
| Brier Score *(kalibre edilmemiş)* | 0.1630 | Kalibre edilmemiş olasılıklar üzerinden hesaplandı |
| Log Loss *(kalibre edilmemiş)* | 0.5266 | Kalibre edilmemiş olasılıklar üzerinden hesaplandı |
| Precision (@ 0.5) | 0.1500 | Optimize edilmemiş sabit eşik = 0.5 |
| Recall (@ 0.5) | 0.0233 | Optimize edilmemiş sabit eşik = 0.5 |
| F1 (@ 0.5) | 0.0403 | Optimize edilmemiş sabit eşik = 0.5 |

### Seçilen Model ile Eğitim Öncülü Dummy Referansı Karşılaştırması (Test Seti)

Dummy Prior referans modeli, her test gözlemi için sabit eğitim pozitif oranını (`0.1939`, yalnızca eğitim veri setinden hesaplanmıştır) tahmin eder. Model seçimine dahil edilmez; sabit olasılıklar tüm satırları eşit sıraladığı için Top-K karşılaştırması yapılmaz.

| Metrik | Seçilen Model | Dummy Prior Referansı (Eğitim Oranı) | Fark (Model - Referans) |
|---|---:|---:|---:|
| **Average Precision (AP)** | **0.1952** | 0.1817 | +0.0135 |
| **ROC-AUC** | **0.4927** | 0.5000 | -0.0073 |
| Brier Score *(kalibre edilmemiş, düşük daha iyi)* | 0.1630 | 0.1488 | +0.0142 |
| Log Loss *(kalibre edilmemiş, düşük daha iyi)* | 0.5266 | 0.4744 | +0.0522 |

### Top-K Kapasite Metrikleri (Seçilen Model, Etiketten Bağımsız Sıralama)

| Kapasite Dilimi | Seçilen Hesap Sayısı | Kesim Olasılığı | Precision | Recall | Precision Lift | TP / FP |
|---|---:|---:|---:|---:|---:|:---:|
| Top-%5 | 35 | 0.3981 | 0.2000 | 0.0543 | 1.10x | 7 / 28 |
| Top-%10 | 71 | 0.3062 | 0.1831 | 0.1008 | 1.01x | 13 / 58 |
| Top-%15 | 106 | 0.2633 | 0.1981 | 0.1628 | 1.09x | 21 / 85 |
| Top-%20 | 142 | 0.2335 | 0.1761 | 0.1938 | 0.97x | 25 / 117 |

## 5. Metodolojik Sınırlamalar

- Bu değerlendirme, hesap-ayrık bir zamansal geri testtir (account-disjoint temporal backtest); dokunulmamış bağımsız bir dış tutma (independent external holdout) değildir.
- 2024 kohortu daha önceki rastgele çapraz doğrulama (random-CV), özellik eksiltme (ablation) ve model seçimi deneylerinde kullanılmıştır.
- Beyan edilen kesim tarihine kadar kaynak olay bütünlüğü bağımsız olarak doğrulanmamıştır.
- Tarihsel anlık görüntüler (historical snapshot) bulunmadığından `region`, `segment` ve `plan_name` alanlarının zaman içinde sabit kaldığı varsayılmıştır.
- Test metrikleri tanımlayıcı nitelikte kanıt sunar; üretime hazır olunduğunun kanıtı değildir.
- Bu aşamada olasılık kalibrasyonu veya karar eşiği optimizasyonu uygulanmamıştır.

## 6. Üretilen Çıktılar

- **Eğitim CV Aday Karşılaştırma CSV**: `ml/data/processed/temporal_validation/evaluation/training_cv_candidate_comparison.csv`
- **Eğitim CV Katman Metrikleri CSV**: `ml/data/processed/temporal_validation/evaluation/training_cv_fold_metrics.csv`
- **Eğitim OOF Tahminleri CSV**: `ml/data/processed/temporal_validation/evaluation/training_oof_predictions.csv`
- **İç İçe (Nested) HPO Arama Sonuçları CSV**: `ml/data/processed/temporal_validation/evaluation/nested_hpo_search_results.csv`
- **İç İçe (Nested) HPO Katman Metrikleri CSV**: `ml/data/processed/temporal_validation/evaluation/nested_hpo_fold_metrics.csv`
- **İç İçe (Nested) HPO Eşleştirilmiş Farklar CSV**: `ml/data/processed/temporal_validation/evaluation/nested_hpo_paired_differences.csv`
- **Test Tahminleri CSV**: `ml/data/processed/temporal_validation/evaluation/test_predictions.csv`
- **Özet JSON**: `ml/reports/modeling/temporal_validation/evaluation/temporal_backtest_summary.json`
- **Markdown Raporu**: `ml/reports/modeling/temporal_validation/evaluation/temporal_backtest_report.md`
