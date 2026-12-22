# B2B Churn Intelligence — Python ML Pipeline, Modelleme ve Değerlendirme

Bu dizin, B2B Churn Intelligence platformunun **veri işleme, bütünlük doğrulama, keşifsel veri analizi (EDA), zaman noktası tabanlı özellik mühendisliği, deneysel modelleme, temporal validation/backtest ve FastAPI inference** katmanlarını içerir.

---

## 1. Mimari ve Klasör Yapısı

```text
ml/
├── README.md                           # ML pipeline, deney ve değerlendirme dokümantasyonu
├── requirements.txt                    # Geliştirme, modelleme ve test Python bağımlılıkları
├── api/                                # Bağımsız stateless FastAPI ML inference servisi
│   ├── README.md                       # FastAPI servis dokümantasyonu
│   ├── Dockerfile                      # Runtime-only container tanımı
│   ├── requirements.txt                # Sabitlenmiş inference bağımlılıkları (scikit-learn==1.9.1, joblib==1.6.0)
│   ├── main.py                         # /health ve /v1/predict endpoint'leri
│   ├── schemas.py                      # Katı 6-feature ve PredictResponse (artifact_sha256 dahil) şemaları
│   ├── dependencies.py                 # Model ve metadata yaşam döngüsü yönetimi
│   ├── probability_calibration_experiment_shim.py # Artifact yükleme uyumluluk köprüsü
│   └── tests/test_api.py               # Mock estimator tabanlı FastAPI testleri
├── data/
│   ├── raw/                            # Orijinal ham CSV veri setleri (değiştirilmez)
│   │   ├── accounts.csv
│   │   ├── invoices.csv
│   │   ├── payments.csv
│   │   ├── plans.csv
│   │   └── subscriptions.csv
│   └── processed/
│       ├── tables/                     # Temizlenmiş ve tipleri normalize edilmiş tekil tablolar
│       ├── merged/                     # Analiz amaçlı birleştirilmiş veri seti (account_level_eda_dataset.csv)
│       ├── modeling/                   # Point-in-time güvenli modelleme veri seti (T0=2024-12-31)
│       └── temporal_validation/        # Account-disjoint temporal split ve değerlendirme CSV çıktıları
├── src/
│   ├── data/
│   │   ├── preprocess.py               # Veri ön işleme, tekilleştirme, tip ve format standardizasyonu
│   │   ├── validation.py               # Güçlendirilmiş bütünlük, PK/FK, kural, tarih ve kapsam testleri (39 kontrol)
│   │   └── build_dataset.py            # Çoğalmayı önleyen 2 aşamalı birleştirme pipeline'ı
│   ├── eda/
│   │   ├── eda.py                      # İstatistiksel analiz ve 15 adet görselleştirme üretici
│   │   ├── statistics.py               # Tanımlayıcı istatistik, IQR ve korelasyon yardımcıları
│   │   ├── build_bulgu_raporu.py       # EDA bulgu raporu üreticisi
│   │   └── build_vize_dashboard.py     # Vize sunumu için EDA dashboard görsel üreticisi
│   ├── features/
│   │   ├── build_features.py           # Zaman noktası tabanlı sızıntısız özellik mühendisliği ve kohort oluşturucu
│   │   └── experimental_features.py    # Kontrollü özellik mühendisliği deneyi dönüşüm yardımcıları
│   ├── models/                         # Modelleme deneyleri, final prototip üreticisi ve inference sözleşmesi
│   │   ├── experiment_config.py        # feature_manifest.json tabanlı senaryo konfigürasyonu
│   │   ├── preprocessing.py            # Sızıntısız scikit-learn ColumnTransformer & Pipeline
│   │   ├── model_registry.py           # Genişletilebilir baseline model kayıt defteri
│   │   ├── balanced_sample_weight.py   # Fold-local dengeli örnek ağırlıklandırma sarmalayıcısı
│   │   ├── cross_validation.py         # Deterministik StratifiedKFold ve OOF tahmin motoru
│   │   ├── train.py                    # Tek ortak deney çalıştırıcı ve CLI
│   │   ├── temporal_feature_ablation.py # Zamansal özellik (age vs tenure) ablation deneyi
│   │   ├── class_imbalance_experiment.py # Sınıf dengesizliği (baseline, sample weight, SMOTENC) CV deneyi
│   │   ├── probability_calibration_experiment.py # Nested CV olasılık kalibrasyonu deneyi
│   │   ├── threshold_optimization_experiment.py # Nested CV karar eşiği ve Top-K optimizasyonu deneyi
│   │   ├── hyperparameter_optimization_experiment.py # Nested CV Gradient Boosting hiperparametre optimizasyonu
│   │   ├── build_final_model.py        # Final prototip model artifact ve metadata üreticisi
│   │   └── inference.py                # Giriş doğrulama, tekli ve batch predict_proba inference sözleşmesi
│   └── evaluation/                     # Metrikler, görseller, senaryo karşılaştırma, veri hazırlık denetimi ve temporal backtest
│       ├── metrics.py                  # Önceliklendirilmiş ikili sınıflandırma metrikleri
│       ├── plots.py                    # PR/ROC eğrileri ve senaryo karşılaştırma grafikleri
│       ├── compare_experiments.py      # region_included vs region_excluded karşılaştırıcı
│       ├── audit_data_readiness.py     # Veri hazırlık ve point-in-time güvenilirlik denetimi
│       ├── build_temporal_validation.py # Account-disjoint temporal split oluşturucu (T0=2023 vs T0=2024)
│       ├── run_feature_engineering_experiment.py # Kontrollü özellik mühendisliği deneyi (yalnızca T0=2023 eğitim split'i)
│       └── run_temporal_backtest.py    # Temporal backtest yürütücüsü ve Dummy Prior karşılaştırması
├── reports/
│   ├── cleaning/                       # Temizlik ve doğrulama JSON/Markdown raporları
│   ├── eda/                            # EDA özet raporları ve 15 grafik (figures/*.png)
│   ├── vize/                           # Vize sunumu için üretilen görsel ve özet çıktılar
│   └── modeling/                       # Kohort raporları, feature_manifest.json, özet raporlar ve deney çıktıları
│       ├── feature_manifest.json
│       ├── modeling_dataset_report.md
│       ├── modeling_dataset_summary.json
│       ├── ml_methodology_and_results_summary.md
│       ├── feature_ablation_experiment_report.md
│       ├── temporal_feature_ablation_report.md
│       ├── data_readiness/             # Veri hazırlık ve point-in-time denetim JSON/Markdown raporları
│       ├── final_model/                # Final prototip model_metadata.json ve model_card.md
│       ├── temporal_validation/        # Temporal split, feature engineering ve temporal backtest raporları
│       └── experiments/                # Baseline, ablation, imbalance, calibration, threshold, HPO çıktıları
├── artifacts/
│   └── models/                         # Eğitilen .joblib modeller için yerel alan (.gitignore ile Git dışında)
└── tests/                              # Veri, EDA, özellik, modelleme, temporal validation ve backtest pytest paketi
```

---

## 2. Kurulum ve Ortam Hazırlığı

Python 3.10+ sürümü önerilir. Sanal ortam oluşturup gerekli paketleri yükleyin:

```bash
# Sanal ortam oluşturma ve etkinleştirme
python3 -m venv .venv
source .venv/bin/activate

# Gerekli bağımlılıkları yükleme
pip install -r ml/requirements.txt
```

---

## 3. Çalıştırma Sırası ve İş Akışı

Pipeline adımları birbirini tamamlayacak şekilde tasarlanmıştır. Lütfen aşağıdaki sırayı takip edin:

### Adım 1: Veri Ön İşleme (Preprocessing)
Ham CSV dosyalarını okur, mükerrer kayıtları güvenle eler, boşluk ve büyük/küçük harf standartlarını uygular, tarihleri ISO formatına (`YYYY-MM-DD`) dönüştürür ve temizlenmiş tabloları kaydeder.

```bash
python ml/src/data/preprocess.py
# veya modül olarak:
python -m ml.src.data.preprocess
```
*Çıktılar*: `ml/data/processed/tables/*.csv`, `ml/reports/cleaning/cleaning_report.md`, `ml/reports/cleaning/cleaning_summary.json`

### Adım 2: Veri Bütünlüğü Doğrulaması (Validation)
Tablolar arası ilişkileri ve veri bütünlüğünü 39 ayrı kontrol ile doğrular:
- **Foreign Key Kontrolleri**: Hem `NULL` yabancı anahtarları hem de eşleşmeyen (yetim) kayıtları ayrı ayrı denetler.
- **Gerçek Takvim ve Tarih Eşleşme Doğrulaması**: Yalnızca regex biçimine değil, gerçek takvim geçerliliğine (`datetime.strptime`) bakar (`2025-02-31` gibi hataları yakalar). Ham ve temiz tarihin aynı takvim gününü temsil ettiğini doğrular; başlangıçta eksik olanları, geçersiz olanları ve eşleşmeyenleri ayrı sayar.
- **Kategorik Politikalar ve Eksik Sütun Denetimi**: `plans.plan_name` ("Starter", "Growth", "Scale", "Enterprise") dahil tüm kategorik alanları denetler. Zorunlu kategorik alanlarda (`subscriptions.status`, `accounts.acquisition_channel`, `plans.plan_name`) `NULL` değerleri veya tablodan sütunun tamamen silinmesini hata olarak işaretler; izinli alanlarda (`accounts.region`) ise `NULL` varlığına kontrollü onay verir.
- **Kronolojik Tutarlılık**: Abonelik ve fatura tarihlerinin mantıksal sıralamasını denetler (`started_at <= ended_at`).
- **Kapsam ve Kohort Doğrulaması (Dinamik 1:1 Kardinalite)**: 1:1 hesap-abonelik ilişkisini sabit 2.000 satır koşulu olmaksızın, dinamik küme teorisi ve sayaçlar (`missing_accounts`, `unexpected_accounts`, `duplicate_account_refs`, `duplicate_accounts_count`, `null_account_pks_count`, `row_count_diff`) ile değerlendirir. `mismatch_count` formülü mükerrer sayımlardan arındırılmış gerçek hata sayısını yansıtır.

```bash
python ml/src/data/validation.py
# veya modül olarak:
python -m ml.src.data.validation
```
*Çıktılar*: `ml/reports/cleaning/validation_report.md`, `ml/reports/cleaning/validation_report.json`

### Adım 3: Birleştirilmiş Analiz Veri Setinin Oluşturulması (Dataset Building)
Ödemeleri fatura bazında, faturaları da abonelik bazında 2 aşamalı olarak özetler. Satır çoğalmasını (fanout) önleyerek **1 Satır = 1 Hesap / Abonelik** tane seviyesinde 2,000 satırlık analiz veri setini üretir.

```bash
python ml/src/data/build_dataset.py
# veya modül olarak:
python -m ml.src.data.build_dataset
```
*Çıktılar*: `ml/data/processed/merged/account_level_eda_dataset.csv`, `ml/reports/cleaning/dataset_build_summary.json`

### Adım 4: Keşifsel Veri Analizi (EDA)
Kapsamlı tanımlayıcı istatistikler ve bağımsızlık analizleri çalıştırır; Scipy kütüphanesi ile $\chi^2$ test istatistiği, serbestlik derecesi, p-değeri (`correction=False`) ve Cochran beklenen hücre frekansı varsayımlarını dinamik olarak hesaplar. 15 adet görsel grafik ile detaylı markdown özet raporu oluşturur.

```bash
python ml/src/eda/eda.py
# veya modül olarak:
python -m ml.src.eda.eda
```
*Çıktılar*: `ml/reports/eda/figures/*.png`, `ml/reports/eda/eda_summary_report.md`, `ml/reports/eda/eda_metrics.json`

### Adım 5: Zaman Noktası Tabanlı Özellik Mühendisliği (Feature Engineering v1.1.0)
Tahminin yapıldığı an olan $T_0$ (`2024-12-31`) itibarıyla aktif olan 1.242 aboneliği kohorta dahil eder, hedef sızıntısını (target leakage) engellemek amacıyla doğrudan sızıntı alanlarını (`ended_at`, `status`, `churn`, `tenure_days`) ve gereksiz/sabit/yedekli görülen v1.0.0 alanlarını (`account_created_at_missing_flag`, `subscription_start_quarter`, `plan_monthly_price`, `plan_included_seats`) hariç tutarak 90, 180 ve 365 günlük ileriye dönük churn hedeflerini (`target_churn_90d`, `target_churn_180d`, `target_churn_365d`) ve 8 seçilmiş özniteliği (Slim-No-Lag v1.1.0) üretir; taşınabilir göreli yollarla detaylı dokümantasyon manifestini oluşturur.

```bash
python ml/src/features/build_features.py
# veya modül olarak:
python -m ml.src.features.build_features
```
*Çıktılar*: `ml/data/processed/modeling/churn_modeling_dataset.csv`, `ml/reports/modeling/modeling_dataset_report.md`, `ml/reports/modeling/modeling_dataset_summary.json`, `ml/reports/modeling/feature_manifest.json`

### Adım 6: Otomatik Testlerin Çalıştırılması (Testing)
Veri işleme, bütünlük ve birleştirme kurallarının yanı sıra EDA varsayım kontrolleri, zaman noktası tabanlı özellik mühendisliği, modelleme deneyleri, temporal validation/backtest ve FastAPI inference sözleşmesi `pytest` ile test edilir. Test paketi pozitif ve negatif kontroller, dinamik kardinalite testleri, Cochran varsayım denetimleri, kohort sınır koşulları, leakage izolasyon testleri, senaryo konfigürasyonu, CV/OOF determinizmi, account-disjoint temporal split kuralları ve mock estimator tabanlı API doğrulamalarını kapsar.

```bash
# Tüm ML ve FastAPI testleri (CI ile birebir aynı komut)
pytest ml/tests ml/api/tests -v
```

---

## 4. Temizlik ve Eksik Değer Politikası

- **Mükerrer Kayıtlar**: Her ham tabloda tam 1 adet tam mükerrer satır tespit edilmiş ve `keep='first'` prensibiyle güvenle ayıklanmıştır.
- **`accounts.region` (479 eksik)**: Coğrafi bölge verisi yapay olarak doldurulmamış, analitik tarafsızlığı korumak adına `NaN` olarak bırakılmıştır. Eksik bölgeye sahip hesapların churn oranı (%21.09), bilinen bölgelerle (APAC: %21.60, LATAM: %20.36, EMEA: %19.04) sayısal olarak benzerdir. Gözlemlenebilir değişkenlerle yapılan Ki-kare testlerinde anlamlı bir ilişki bulunamamış olmakla birlikte, gözlemlenemeyen etkenlerin eksikliği tetikleyip tetiklemediği bilinemeyeceğinden **eksikliğin kesin olarak MCAR olduğu iddia edilemez**; eksiklik mekanizması mevcut veriler ışığında **belirsiz** olarak değerlendirilmelidir.
- **`subscriptions.ended_at` (1,590 eksik)**: Bu eksiklikler veri hatası değildir; aktif aboneliklerin henüz iptal edilmediğini ifade eder. 410 iptal edilmiş aboneliğin tamamında bitiş tarihi eksiksiz mevcuttur.
- **Eksik Tarihler**: Tablolarda 1'er adet bulunan başlangıçta eksik tarihler tahmine dayalı olarak doldurulmamış, analitik şeffaflık adına `NaT` olarak korunmuştur.

---

## 5. Kritik Analitik Uyarılar ve Modelleme Sınırları

### 5.1. Fatura ve Ödeme Kapsam Kısıtı (Invoice Coverage Disparity)
> [!WARNING]
> `invoices.csv` içerisindeki 2,000 fatura kaydı ve `payments.csv` içerisindeki 2,000 ödeme denemesi **yalnızca ilk 120 abonelik (`S000001` - `S000120`)** ile ilişkilidir. Geriye kalan 1,880 abonelikte (%94.0) hiçbir fatura ve ödeme geçmişi bulunmamaktadır.
> - `account_level_eda_dataset.csv` dosyası **yalnızca keşifsel analiz (EDA) amaçlıdır**; doğrudan model eğitimine hazır kabul edilmemelidir.
> - İleride ML modelleri geliştirilirken ödeme ve fatura öznitelikleri tüm popülasyona genellenemez.

### 5.2. Tenure Değişkeni ve Hedef Sızıntısı (Target Leakage) Riski
> [!CAUTION]
> Veri setindeki `tenure_days` değişkeni:
> - İptal edilmiş müşterilerde: `ended_at - started_at`
> - Aktif müşterilerde: `2025-12-31 - started_at`
> olarak hesaplanmıştır (farklı referans noktaları kullanılmıştır).
>
> Bu hesaplama tanımlayıcı analiz (EDA) için uygundur; ancak **tahmin modelinde doğrudan girdi özniteliği olarak kullanılırsa Hedef Sızıntısına (Target Leakage) yol açar**, çünkü `ended_at` bilgisi gelecekte gerçekleşen churn olayının sonucudur. Model geliştirmeden önce bir tahmin referans zamanı ($T_0$) sabitlenmeli ve tenure yalnızca $T_0$ anına kadar geçen süre olarak türetilmelidir.

### 5.3. Aylık Churn Grafiği: Hacim vs Oran Ayrımı
> [!NOTE]
> `10_monthly_churn_trend.png` grafiği aylık churn oranını değil, aylık **iptal edilen abonelik sayısını (hacmini)** gösterir. Her ay risk altındaki müşteri tabanı tanımlanmadan bir oran türetmek yanıltıcı olacağından ve sentetik veride mevsimsellik veya nedensellik hakkında yeterli kanıt bulunmadığından kesin çıkarımlardan kaçınılmalıdır.

---

## 6. Makine Öğrenmesi Modelleme Altyapısı

> [!IMPORTANT]
> **Durum Notu – Modelleme Deneyleri, Prototip Artifact ve Temporal Backtest Tamamlandı**:
> - Gerçek veri seti (`churn_modeling_dataset.csv`) üzerinde 4 baseline algoritma ve 2 bölge senaryosu için çapraz doğrulama ve feature ablation deneyleri çalıştırılmıştır; bu deneyler sonucunda 8 öznitelikli **Slim-No-Lag (v1.1.0)** özellik seti kalıcı hale getirilmiştir (detaylar için bkz. [`feature_ablation_experiment_report.md`](reports/modeling/feature_ablation_experiment_report.md)).
> - Ek olarak, yüksek korelasyonlu iki zamansal özelliği değerlendiren bağımsız **Temporal Feature Ablation** deneyi (`3` özellik varyantı × `2` bölge senaryosu × `4` baseline modeli, `5-fold` Stratified CV) tamamlanmıştır; sonuçlar doğrultusunda `account_age_days_at_t0` ve `subscription_tenure_days_at_t0` özelliklerinin **birlikte korunmasına** karar verilmiştir (detaylar için bkz. [`temporal_feature_ablation_report.md`](reports/modeling/temporal_feature_ablation_report.md)).
> - **Class Imbalance Deneyleri** (`26` koşul, `5-fold` Stratified CV, `130` fold değerlendirmesi; baseline, balanced sample weighting ve SMOTENC `0.5`/`1.0`) tamamlanmıştır (detaylar için bkz. [`experiments/class_imbalance/experiment_report.md`](reports/modeling/experiments/class_imbalance/experiment_report.md)):
>   - `Balanced` Gradient Boosting + `region_excluded` ortalama AP değeri **0.1907** olarak gözlenmiştir (aynı baseline modelin ortalama AP değeri: **0.1774**).
>   - `Balanced` yöntemde Brier Score kötüleşmiştir (genel olasılık tahmin hatası artmıştır).
>   - `SMOTENC` (`0.5` ve `1.0`) tutarlı bir AP iyileşmesi göstermemiştir.
> - **Probability Calibration Deneyi** (`4` temel model konfigürasyonu × `3` kalibrasyon yöntemi [`none`, `sigmoid`, `isotonic`] = `12` koşul, `5-fold` dış Stratified CV × `5-fold` iç Stratified CV = `60` dış fold değerlendirmesi; `CalibratedClassifierCV(..., ensemble=False, n_jobs=1)`) tamamlanmıştır (detaylar için bkz. [`experiments/probability_calibration/experiment_report.md`](reports/modeling/experiments/probability_calibration/experiment_report.md)):
>   - Sigmoid kalibrasyonu, özellikle balanced Gradient Boosting konfigürasyonunda Brier Score ve Log Loss değerlerini önemli ölçüde iyileştirmiştir.
>   - AP ve ROC-AUC değerleri korunmuştur.
> - **Decision Threshold Optimization Deneyi** (`4` Sigmoid-kalibre model konfigürasyonu × `6` karar stratejisi [`fixed_0_5`, `f1_optimal`, `top_5_pct`, `top_10_pct`, `top_15_pct`, `top_20_pct`] = `24` özet koşul; `4` model konfigürasyonu × `6` karar stratejisi × `5` outer fold = `120` fold metrik satırı) tamamlanmıştır (detaylar için bkz. [`experiments/threshold_optimization/experiment_report.md`](reports/modeling/experiments/threshold_optimization/experiment_report.md)):
>   - Inner 5-fold CV, her outer fold'un eğitim verisinden F1-optimal eşiği öğrenmek için kullanılır; `120` fold metrik satırının hesaplama çarpanı değildir.
>   - Kalibre edilmiş olasılıklarda sabit `0.5` eşiği hiçbir gözlemi pozitif seçmezken (`Recall = 0.00`), nested `f1_optimal` eşiği yalnızca istatistiksel referans olarak Recall ve F1 değerlerini yükseltmiştir.
>   - Top-K kapasite simülasyonlarında `balanced_gb_region_excluded` Top `%5`, `%10` ve `%20` dilimlerinde Recall ve Precision Lift açısından öne çıkmaktadır; Top `%15` diliminde ise `baseline_gb_region_included` çok küçük farkla daha yüksek Recall (`0.187087` vs `0.186937`) ve Precision Lift (`1.255742` vs `1.254882`) üretmiş olup iki model bu dilimde pratik olarak birbirine çok yakındır.
> - **Nested Hyperparameter Optimization Deneyi** (`4` Gradient Boosting konfigürasyonu [`baseline_gb_region_included`, `baseline_gb_region_excluded`, `balanced_gb_region_included`, `balanced_gb_region_excluded`] × `17` aday [`1` baseline + `16` grid], `5-fold` outer CV ve `5-fold` inner CV; toplam **`340` search result satırı** ve **`40` outer fold değerlendirme satırı**) tamamlanmıştır (detaylar için bkz. [`experiments/hyperparameter_optimization/experiment_report.md`](reports/modeling/experiments/hyperparameter_optimization/experiment_report.md); çıktılar: `experiment_summary.json`, `experiment_report.md`, `search_results.csv`, `fold_metrics.csv`, `oof_predictions.csv`, `summary_metrics.csv`, `paired_comparisons.csv`, `hyperparameter_comparison.png`):
>   - Hiçbir konfigürasyonda `tuned` modelin outer-fold ortalama AP değeri `baseline` değerini aşmamıştır; deney, aranan hiperparametre uzayında AP iyileşmesi sağlamamıştır.
>   - En yüksek gözlenen baseline AP `balanced_gb_region_excluded` konfigürasyonunda **`0.1907 ± 0.0154`** olarak ölçülmüştür (`tuned` AP: **`0.1771 ± 0.0146`**, paired AP farkı: **`-0.0136 ± 0.0155`**, fold sonucu: **`1` iyileşen / `4` kötüleşen / `0` eşit**).
>   - **Karar ve Sınır**: Mevcut `balanced_gb_region_excluded` baseline konfigürasyonu korunmuştur; ancak bu sonuç bağımsız bir hold-out test seti ile doğrulanmış nihai production modeli anlamına gelmez.

### 6.1. Tek Ortak Mimari ve Manifest Kaynağı
- Tüm özellik, metadata, hedef ve hariç tutulan (leakage/unverified) sütun tanımları tek kaynak olan `ml/reports/modeling/feature_manifest.json` dosyasından dinamik olarak okunur (`ml/src/models/experiment_config.py`).
- Metadata alanları (`subscription_id`, `account_id`) ve hedef/sızıntı alanları hiçbir koşulda model girdisi olarak kullanılmaz; ID sütunları yalnızca out-of-fold (OOF) tahmin izlenebilirliği için çıktı tablolarına eklenir.
- Üç hedef değişkenin (`target_churn_90d`, `target_churn_180d`, `target_churn_365d`) tamamı ayrı ayrı modellenebilir; ana modelleme hedefi **`target_churn_365d`** olarak belirlenmiştir.

### 6.2. İki Deney Senaryosu (Bölge Özelliği Etki Karşılaştırması)
İki senaryo için kopyalanmış kod yerine tek ortak altyapı üzerinden senaryo konfigürasyonu kullanılır:
- **Senaryo A (`region_included`)**: `region` kategorik özellik olarak modele dahil edilir; 321 eksik kayıt ham CSV üzerinde değiştirilmez, pipeline içinde `Unknown` kategorisine dönüştürülür. Aynı eksiklik bilgisinin iki kez verilmesini önlemek için `region_missing_flag` bu senaryoda **hariç tutulur** (7 özellik: 4 kategorik, 3 sayısal).
- **Senaryo B (`region_excluded`)**: `region` ve `region_missing_flag` özellikleri model girdilerinden tamamen çıkarılır; hiçbir müşteri kaydı silinmez (6 özellik: 3 kategorik, 3 sayısal).
- **Adil Karşılaştırma İlkesi**: Her iki senaryoda da aynı 1.242 gözlem, aynı hedefler, aynı CV fold indeksleri, aynı algoritmalar/hiperparametreler ve aynı değerlendirme metrikleri kullanılır.

### 6.3. Baseline Model Registry (`ml/src/models/model_registry.py`)
İlk baseline aşamasında SMOTE, class weighting veya hiperparametre optimizasyonu uygulanmadan aşağıdaki 4 algoritma desteklenir (yeni algoritmalar `ModelRegistry.register(...)` ile kolayca eklenebilir):
1. **`dummy`** (*Referans Model*): `DummyClassifier(strategy="prior")`
2. **`logistic_regression`**: `LogisticRegression(max_iter=2000, solver="lbfgs", random_state=42)` (varsayılan sınıf ağırlığı)
3. **`random_forest`**: `RandomForestClassifier(n_estimators=300, random_state=42, n_jobs=-1)`
4. **`gradient_boosting`**: `GradientBoostingClassifier(n_estimators=100, learning_rate=0.1, max_depth=3, random_state=42)`

### 6.4. Sızıntısız Veri Ön İşleme (`ml/src/models/preprocessing.py`)
- Tüm dönüşümler scikit-learn `Pipeline` ve `ColumnTransformer(remainder="drop")` içinde tanımlanır ve yalnızca ilgili eğitim fold'unda fit edilir.
- **Kategorik özellikler**: `SimpleImputer(strategy="constant", fill_value="Unknown")` + `OneHotEncoder(handle_unknown="ignore")`.
- **Sayısal özellikler**: `SimpleImputer(strategy="median")`; `StandardScaler` yalnızca ölçekleme gerektiren modellerde (`logistic_regression`) uygulanır, ağaç tabanlı modellerde uygulanmaz.

### 6.5. Çapraz Doğrulama ve OOF Tahminleri (`ml/src/models/cross_validation.py`)
- `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` kullanılır. Mevcut veri setinde her müşteri için tek abonelik gözlemi bulunduğundan başlangıçta `GroupKFold` kullanılmamıştır.
- Her hedef değişken için üretilen fold indeksleri iki bölge senaryosunda da birebir aynıdır.
- Özellikle `target_churn_90d` hedefinde yalnızca 56 pozitif örnek bulunduğundan, her fold için eğitim/doğrulama sınıf dağılımları ve pozitif sayıları raporlanır.
- Her gözlem kendi doğrulama fold'undan tam olarak bir kez out-of-fold (OOF) tahmini alır (`subscription_id`, `account_id`, `target`, `model`, `y_true`, `y_probability`, `y_pred_0_5`, `fold`).

### 6.6. Değerlendirme Metrikleri ve Karşılaştırma (`ml/src/evaluation/`)
Öncelik sırası:
1. **Average Precision (AP)** (`average_precision_score` — **birincil karşılaştırma metriği**)
2. **ROC-AUC**
3. **Recall** (`0.5` karar eşiğinde — optimize edilmemiş baseline eşiği)
4. **Precision** (`0.5` karar eşiğinde — optimize edilmemiş baseline eşiği)
5. **F1-score** (`0.5` karar eşiğinde — optimize edilmemiş baseline eşiği)
6. **Brier Score** (genel olasılık tahmin hatası; düşük olması daha iyidir)

Accuracy, sınıf dengesizliği nedeniyle model seçim kriteri olarak kullanılmaz. Baseline, class imbalance, probability calibration ve decision threshold optimization deneylerini çalıştırmak için kullanılan CLI komutları:

```bash
# Tek senaryo çalıştırma
python -m ml.src.models.train --scenario region_included
python -m ml.src.models.train --scenario region_excluded

# Her iki senaryoyu birlikte çalıştırıp karşılaştırma raporu üretme
python -m ml.src.models.train --scenario all --compare

# Class imbalance deneyini çalıştırma
python -m ml.src.models.class_imbalance_experiment

# Probability calibration deneyini çalıştırma
python -m ml.src.models.probability_calibration_experiment

# Decision threshold optimization deneyini çalıştırma
python -m ml.src.models.threshold_optimization_experiment

# Nested hyperparameter optimization deneyini çalıştırma
python -m ml.src.models.hyperparameter_optimization_experiment
```

### 6.7. Final Prototip Model Artifact ve Inference Sözleşmesi (`build_final_model.py`, `inference.py`)
MVP prototip aşaması için seçilen model adayı (`target_churn_365d` hedefi) aşağıdaki yapılandırma ile paketlenmiştir:
- **Model Konfigürasyonu**: `balanced_gb_region_excluded` (`GradientBoostingClassifier`: `n_estimators=100`, `learning_rate=0.1`, `max_depth=3`, `min_samples_leaf=1`, `random_state=42`)
- **Dengesizlik Yönetimi**: `BalancedSampleWeightClassifier` (her eğitim katmanında fold-local balanced sample weighting)
- **Kalibrasyon**: `Sigmoid` (Platt scaling), 5-fold `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` OOF tahminleri üzerinden `CalibratedClassifierCV(ensemble=False)` ile eğitilir ve ardından temel estimator tüm uygun veri üzerinde fit edilir.
- **Model Version**: `1.0.0-prototype`
- **Giriş Özellikleri (6 özellik, kesin sıra)**: `feature_manifest.json` dosyası `8` aday feature tanımlar; final `balanced_gb_region_excluded` prototip artifact'ı ise `region` ve `region_missing_flag` özelliklerini dışarıda bırakarak tam olarak `6` feature kullanır: `segment`, `acquisition_channel`, `account_age_days_at_t0`, `subscription_tenure_days_at_t0`, `subscription_start_month`, `plan_name`. (`subscription_id`, `account_id`, `region`, `region_missing_flag` ve hedef sütunları model girdisinde yer almaz.)

Artifact, metadata (`ml/reports/modeling/final_model/model_metadata.json`) ve model card (`ml/reports/modeling/final_model/model_card.md`) oluşturma komutu:

```bash
python -m ml.src.models.build_final_model
```

> [!NOTE]
> Üretilen `.joblib` binary dosyası (`ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib`) `.gitignore` kuralları gereği Git dışında tutulur; yalnızca takip edilebilir `model_metadata.json` ve `model_card.md` dosyaları repoda saklanır.

- **Inference Helper (`ml/src/models/inference.py` — `FinalChurnPredictor`)**:
  - Kayıtlı `.joblib` artifact'ını ve `model_version` bilgisini yükler (`from_artifact`).
  - Giriş sütunlarını doğrular (`subscription_id`, `account_id` ve hedef sütunlarını reddeder; eksik veya beklenmeyen sütunlarda hata verir) ve 6 özelliği beklenen sıraya hizalar.
  - Hem **tekli (`predict_single`)** hem de **batch (`predict_batch` / `predict_proba`)** tahmin desteği sunar; üretilen olasılıkların finite ve `[0.0, 1.0]` aralığında olduğunu denetleyerek ham kalibre olasılık ile `model_version` bilgisini döndürür (Top-K iş kuralı uygulanmaz).

#### Modelin Sınırlılıkları (Tarihsel Prototip Uyarısı)
> [!WARNING]
> - **Tarihsel Kohort**: `T0 = 2024-12-31`, veri cutoff tarihi `2025-12-31`.
> - **Eğitim Verisi**: `1.242` eğitim gözlemi, `182` pozitif churn örneği.
> - **Doğrulama Sınırı**: Bağımsız bir hold-out test seti bulunmamaktadır; model güncel gerçek müşteri verisinde doğrulanmış bir production modeli değildir ve yalnızca tarihsel prototip / demo adayı olarak değerlendirilmelidir.

---

### 6.8. Account-Disjoint Temporal Validation ve Temporal Backtest

Rastgele Stratified CV sonuçlarını zamansal ayrım altında test etmek için PR #30 ve PR #31 ile **account-disjoint temporal validation split** (`ml/src/evaluation/build_temporal_validation.py`) ve **temporal backtest** (`ml/src/evaluation/run_temporal_backtest.py`) hatları uygulanmıştır.

```bash
# 1) Account-disjoint temporal split oluşturma
python -m ml.src.evaluation.build_temporal_validation

# 2) Temporal backtest çalıştırma
python -m ml.src.evaluation.run_temporal_backtest
```

*Çıktılar:* `ml/reports/modeling/temporal_validation/temporal_split_report.md`, `temporal_split_summary.json`, `evaluation/temporal_backtest_report.md`, `evaluation/temporal_backtest_summary.json`.

#### Veri Bölünmesi (`account_disjoint_temporal_backtest`)

- **Eğitim Kohortu (`T0 = 2023-12-31`, pencere bitişi `2024-12-30`):** `660` satır, `128` pozitif (`%19.39`).
- **Account-Disjoint Test Kohortu (`T0 = 2024-12-31`, pencere bitişi `2025-12-31`):** 2024 kohortundaki `1.242` kayıttan eğitim kohortuyla ortak `532` hesap çıkarılarak **`710` satır**, `129` pozitif (`%18.17`) elde edilmiştir (`account_id` ve `subscription_id` çakışması `0`).

#### Temporal Backtest Sonuçları (`target_churn_365d`, 710 satırlık test kohortu)

Eğitim setindeki 5-fold Stratified CV'de birinci seçilen backtest adayı **`baseline_gb_region_included__baseline`** olmuştur (`region_included`, 7 özellik, dengelenmemiş baseline Gradient Boosting, kalibrasyonsuz; eğitim CV AP: `0.2632 ± 0.0641`).

> [!NOTE]
> **Backtest Adayı ile Mevcut Prototip Artifact Ayrımı:** Burada değerlendirilen `baseline_gb_region_included__baseline`, yalnızca backtest eğitim kohortunda seçilmiş ayrı bir değerlendirme adayıdır. Depodaki mevcut `1.0.0-prototype` final artifact'ı ise `balanced_gb_region_excluded` konfigürasyonunu, sigmoid kalibrasyonunu ve `6` giriş özelliğini kullanır. Bu nedenle aşağıdaki tablodaki metrikler doğrudan mevcut final artifact'ın performans metrikleri olarak yorumlanmamalıdır; backtest çalışması mevcut `.joblib` artifact'ını değiştirmemiştir.

| Metrik | Seçilen Aday (`baseline_gb_region_included__baseline`, kalibrasyonsuz) | Dummy Prior Referans (`0.1939`) | Yorum |
| --- | ---: | ---: | --- |
| **Average Precision (AP)** | **`0.1952`** | `0.1817` | Model `+0.0135` farkla Dummy Prior'ın yalnızca hafifçe üzerindedir |
| **ROC-AUC** | **`0.4927`** | `0.5000` | Model `-0.0073` ile rastgele/Dummy Prior eşiğinin altındadır |
| **Brier Score** | **`0.1630`** | `0.1488` | Kalibrasyonsuz modelin olasılık hatası Dummy Prior'dan daha kötüdür (`+0.0142`) |
| **Log Loss** | **`0.5266`** | `0.4744` | Kalibrasyonsuz modelin Log Loss değeri Dummy Prior'dan daha kötüdür (`+0.0522`) |

Top-K test kovalarında (`Top-5%`: Precision `0.2000`, Lift `1.10x`; `Top-10%`: `0.1831`, `1.01x`; `Top-15%`: `0.1981`, `1.09x`; `Top-20%`: `0.1761`, `0.97x`) anlamlı ve istikrarlı bir üretim kazanımı görülmemiştir.

> [!CAUTION]
> **Metodolojik Sınırlar ve Üretim Uyarısı:**
> 1. **Bağımsız Dış Holdout Değildir (`is_independent_external_holdout: false`):** Test kohortu (`T0 = 2024-12-31`), önceki rastgele CV, ablation ve model seçimi deneylerinde zaten kullanılmıştır.
> 2. **Kaynak Olay Eksiksizliği Doğrulanmamıştır:** Beyan edilen `2025-12-31` cutoff tarihine kadar kaynak olayların eksiksizliği bağımsız olarak doğrulanmamıştır (`source_coverage.independently_verified: false`).
> 3. **Tarihsel Özellik Değişmezliği Varsayımı:** Geçmiş anlık görüntüler (*historical snapshots*) bulunmadığından `region`, `segment` ve `plan_name` alanlarının zaman içinde değişmediği varsayılmıştır.
> 4. **Üretim Kanıtı Değildir:** Temporal backtest sonuçları, burada değerlendirilen ayrı adayın (`baseline_gb_region_included__baseline`) üretim başarısını kanıtlamaz. Depodaki mevcut `1.0.0-prototype` artifact'ının yalnızca tarihsel prototip / demo sınırında tutulması ise bu backtest sonuçlarından değil, kendi `prototype_historical_demo_candidate` validation durumundan ve bağımsız dış doğrulamasının bulunmamasından kaynaklanır.
> 5. **Artifact Değişmezliği:** Temporal backtest aşamasında kalibrasyon veya eşik optimizasyonu yapılmamış ve üretim/prototip `.joblib` model artifact'ı değiştirilmemiş ya da üzerine yazılmamıştır.

### 6.9. Veri Hazırlığı ve Point-in-Time Güvenilirlik Denetimi (`audit_data_readiness.py`)

`ml/src/data/validation.py` içindeki 39 yapısal bütünlük kontrolünü tekrarlamadan; kaynak kapsamını, billing ID-sıralı yoğunlaşmasını, kısmi/tam dönem dağılımını, manifestin *temporal reliability* beyanlarını (`acquisition_channel`, `region_missing_flag`, `region`, `segment`, `plan_name` için T0 kohort entity kapsamasını `no_snapshot` / `partial_snapshot_coverage` / `full_cohort_snapshot_coverage` olarak ayırarak) ve bağımsız holdout eksikliğini denetleyen salt okunur bir denetim modülüdür.

```bash
python -m ml.src.evaluation.audit_data_readiness
```

*Çıktılar:* `ml/reports/modeling/data_readiness/data_readiness_audit.json`, `ml/reports/modeling/data_readiness/data_readiness_audit.md`.

- **`exploratory_research_status`**: Mevcut kısıtlar altında (`training-only CV`, betimleyici analiz) keşifsel araştırmaya izin verilir (`allowed_with_constraints`).
- **`production_candidate_status`**: `source_coverage.independently_verified=false`, bağımsız dış holdout eksikliği ve özellikler için bağımsız kaynak güvenilirliği / tarihsel snapshot kanıtı bulunmaması nedeniyle engellidir (`blocked`).
- **`billing_feature_eligibility`**: Faturalama ve ödeme kayıtlarının kapsamı tüm popülasyona genellenemediği için (`restricted_to_subset_only`), billing öznitelikleri alt-kohort dışına çıkarılmaz; ancak billing özniteliği kullanmayan modeller yalnızca bu nedenle engellenmez.

---

## 7. Güncel Sınırlamalar ve Gelecek Geliştirme Alanları

FastAPI inference servisi (`ml/api/`), .NET 10 Backend API (`backend/`), PostgreSQL/Neon şeması ve Next.js BFF frontend (`frontend/`) tamamlanarak depoya entegre edilmiştir. ML tarafında henüz yapılmamış ve gelecek aşamalara bırakılan çalışmalar şunlardır:

- Bağımsız, daha önce model seçiminde hiç kullanılmamış gerçek/canlı müşteri verisi üzerinde dış doğrulama (*true external holdout*) ve `validated` statüsüne terfi edebilecek yeni model geliştirme.
- Fatura, ödeme, ürün kullanım ve destek sinyalleri gibi tüm popülasyonu kapsayan zengin davranışsal özelliklerin toplanması.
- Ek model ailelerinin (ör. LightGBM, CatBoost, XGBoost) ve iş maliyeti tabanlı karar politikalarının doğrulanmış canlı veri üzerinde değerlendirilmesi.
- Üretim ortamında veri/kavram kayması (*data/concept drift*) izleme ve periyodik yeniden eğitim otomasyonu.

---

## 8. Orijinal Veri Seti Lisansı ve Kaynak Gösterimi

Bu veri seti **Creative Commons Attribution 4.0 International (CC BY 4.0)** lisansı altında lisanslanmıştır.

- **Lisans Metni**: [https://creativecommons.org/licenses/by/4.0/legalcode](https://creativecommons.org/licenses/by/4.0/legalcode)
- **Önerilen Kaynak Gösterimi (Attribution)**:
  > Analytics Engineering, "SaaS Subscriptions & Customer Churn Dataset v1.0.0". https://www.analyticsengineering.com/datasets/saas-subscriptions
