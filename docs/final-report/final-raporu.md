# B2B Müşteri Terk (Churn) ve Müdahale Öneri Platformu — Churn Intelligence SaaS

- **Proje Türü:** Akademik Final Raporu ve Karar Destek MVP Tasarımı
- **Depo:** `Fylgja0/b2b-churn-intelligence`
- **Teslim Tarihi:** 28 Aralık 2026

---

## 1. Giriş

Abonelik tabanlı B2B (Business-to-Business) yazılım (SaaS) şirketlerinde gelir sürekliliğinin temel belirleyicisi mevcut müşterilerin elde tutulmasıdır. Yeni bir kurumsal müşteri kazanmanın satış, pazarlama ve devreye alma (onboarding) maliyeti, mevcut bir müşteriyi elde tutma maliyetinden belirgin biçimde yüksektir. Buna karşın müşteri başarı (Customer Success) ekipleri sınırlı operasyonel kapasiteye sahiptir ve tüm müşteri portföyüne eş zamanlı proaktif müdahale uygulayamaz.

Bu çalışma, B2B SaaS müşteri kaybı (*customer churn*) problemini yalnızca bir sınıflandırma modeli olarak değil; veri hazırlama, keşifsel veri analizi (EDA), zaman noktasına duyarlı (*point-in-time*) özellik mühendisliği, metodolojik doğrulama, model yönetişimi (*model governance*) ve insan denetimli (*human-in-the-loop*) müdahale iş akışını bir araya getiren uçtan uca bir karar destek platformu olarak ele almaktadır.

Bu çalışmada başarının ölçütü yalnızca tek bir model skoru değildir. Veri setinin yapısal sınırlarını doğru teşhis etmek, veri sızıntısını (*target leakage*) önlemek, çapraz doğrulama ile zamansal geri test sonuçlarını dürüst biçimde ayrıştırmak ve mevcut verinin üretim ortamı için neden yetersiz olduğunu kanıtlarıyla belgelemek projenin temel bilimsel katkıları arasındadır.

---

## 2. Problem Tanımı

### 2.1. B2B Churn Kavramı ve İş Açısından Önemi

B2B SaaS bağlamında müşteri terki (*churn*), aktif bir abonelik sözleşmesinin belirli bir ileri zaman ufku (örneğin 90, 180 veya 365 gün) içinde iptal edilmesi olarak tanımlanır. Özellikle orta ölçekli (*mid-market*) ve kurumsal (*Enterprise*) segmentlerde tek bir hesabın kaybı, yüksek Aylık Yinelenen Gelir (*Monthly Recurring Revenue — MRR*) kaybına yol açar.

Müşteri kaybının operasyonel yönetimi iki temel soruyu yanıtlamayı gerektirir:
1. Belirli bir gözlem tarihinde ($T_0$) aktif olan müşteriler arasından hangileri önümüzdeki dönem içinde iptal riski taşımaktadır?
2. Sınırlı ekip kapasitesi (örneğin portföyün en riskli ilk %5, %10, %15 veya %20'si — Top-K) hangi müşterilere önceliklendirilmeli ve alınan müdahale kararları denetlenebilir biçimde nasıl izlenmelidir?

### 2.2. Veri Seti Seçimi, Güçlü ve Zayıf Yönleri

Projede kamuya açık, ilişkisel çok tablolu yapısı nedeniyle *Analytics Engineering — SaaS Subscriptions & Customer Churn Dataset v1.0.0* (Creative Commons Attribution 4.0 International — CC BY 4.0) veri seti seçilmiştir. Veri seti 2023-01-01 ile 2025-12-31 dönemini kapsayan 5 ilişkisel CSV tablosundan (`plans`, `accounts`, `subscriptions`, `invoices`, `payments`) oluşmaktadır.

**Güçlü Yönleri:**
- Çok tablolu gerçekçi SaaS ilişkisel şeması (planlar, hesaplar, abonelikler, faturalar, ödemeler) sunar.
- Abonelik başlangıç (`started_at`) ve bitiş (`ended_at`) tarihleri sayesinde zaman noktasına duyarlı ($T_0$) kohort ve çoklu tahmin ufku (90/180/365 gün) tasarımına olanak tanır.
- Mükerrer kayıtlar, eksik `region` değerleri, kısmi fatura kapsamı gibi gerçek dünya veri kalitesi problemlerini içerir.

**Zayıf Yönleri ve Sınırlılıkları:**
- Sentetik bir veri setidir; gerçek müşteri davranışını temsil etmez.
- Ürün kullanım telemetrisi (aktif kullanıcı sayısı, oturum sıklığı, özellik benimseme), destek talepleri (ticket) ve NPS/CSAT gibi güçlü davranışsal sinyaller veri setinde **bulunmamaktadır**.
- `invoices.csv` ve `payments.csv` kayıtları toplam 2.000 aboneliğin yalnızca ilk 120'sini (%6,00 fatura, %5,90 ödeme kapsamı) kapsamaktadır.
- `region`, `segment`, `plan_name`, `mrr` ve `seats` alanları için tarihsel değişiklik geçmişi (historical snapshot / SCD Type 2) bulunmamaktadır.
- Veri kapsamının `2025-12-31` tarihine kadar eksiksiz yakalandığı kaynak tarafından beyan edilmiş olup (`declared_by_source`) bağımsız bir dış sistemle doğrulanmamıştır (`independently_verified = false`).

---

## 3. Veri Ön İşleme ve Keşifsel Veri Analizi (EDA)

### 3.1. Veri Temizleme, Mükerrer Kayıtlar ve Otomatik Doğrulama

Ham tablolar `ml/src/data/preprocess.py` akışıyla deterministik olarak temizlenmiş ve `ml/src/data/validation.py` ile 39 otomatik doğrulama kontrolünden geçirilmiştir (39/39 başarılı, 0 başarısız):

**Tablo 3.1. Kaynak Tabloların Temizleme ve Mükerrer Kayıt Özeti**

| Tablo | Ham Satır | Temiz Satır | Silinen Mükerrer | Birincil Anahtar | Boşluk / Büyük-Küçük Harf / Tarih Düzeltmesi |
|---|---:|---:|---:|---|---|
| `plans` | 5 | 4 | 1 | `plan_id` (tekil) | 0 boşluk, 0 harf, 0 tarih |
| `accounts` | 2.001 | 2.000 | 1 | `account_id` (tekil) | 1 boşluk, 0 harf, 1 ISO-dışı tarih |
| `subscriptions` | 2.001 | 2.000 | 1 | `subscription_id` (tekil) | 1 boşluk, 1 harf, 1 ISO-dışı tarih |
| `invoices` | 2.001 | 2.000 | 1 | `invoice_id` (tekil) | 1 boşluk, 1 harf, 1 ISO-dışı tarih |
| `payments` | 2.001 | 2.000 | 1 | `payment_id` (tekil) | 1 boşluk, 1 harf, 1 ISO-dışı tarih |

- **Birebir İlişki Doğrulaması:** Temizlenmiş `accounts` (2.000) ve `subscriptions` (2.000) tabloları arasında tam 1:1 ilişki vardır (0 yetim yabancı anahtar).
- **Eksik Değer Politikası:**
  - `accounts.region`: **479 kayıt (%23,95)** eksiktir. Ki-kare ($\chi^2$) bağımsızlık testlerinde eksik bölge durumu ile `churn` ($p = 0.7158$), `segment` ($p = 0.9229$), `acquisition_channel` ($p = 0.7571$) ve `plan_name` ($p = 0.7111$) arasında $\alpha = 0.05$ düzeyinde anlamlı ilişki bulunmamıştır (tüm Cochran beklenen frekans varsayımları karşılanmıştır; min. beklenen frekans `24.91`). Ancak bu bulgu MCAR kanıtı olmadığından eksik `region` değerleri yapay olarak doldurulmamış, `NULL` korunmuştur.
  - `subscriptions.ended_at`: **1.590 kayıt** boştur (`NULL`). Bu durum eksik veri değildir; aktif 1.590 aboneliğin veri kesim tarihi (`2025-12-31`) itibarıyla henüz iptal edilmediğini gösteren yapısal bir durumdur.
  - Tarih alanlarında tekil eksikler (`accounts.created_at`: 1, `subscriptions.started_at`: 1, `invoices.invoice_date`: 1, `payments.attempted_at`: 1) korunmuştur.

### 3.2. Tanımlayıcı İstatistikler

Birleştirilmiş 2.000 hesap/abonelik düzeyindeki EDA veri seti (`ml/data/processed/merged/account_level_eda_dataset.csv`) üzerinde iş açısından anlamlı sayısal değişkenler için hesaplanan tanımlayıcı istatistikler (mod ve aralık / range = maks − min dahil) Tablo 3.2'de sunulmuştur:

**Tablo 3.2. Sayısal Değişkenler İçin Tanımlayıcı İstatistikler ($n = 2.000$)**

| Değişken | Gözlem ($n$) | Eksik | Ortalama | Medyan | Mod | Std. Sapma | Min | Q1 (%25) | Q3 (%75) | Maks | Aralık (Range) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `mrr` (MRR, \$) | 2.000 | 0 | 337,38 | 199,00 | 49,00 | 568,67 | 49,00 | 49,00 | 223,00 | 2.595,00 | 2.546,00 |
| `seats` (Koltuk Sayısı) | 2.000 | 0 | 36,90 | 8,00 | 4,00 | 81,61 | 1,00 | 4,00 | 23,00 | 524,00 | 523,00 |
| `additional_seats` (Ek Koltuk) | 2.000 | 0 | 1,32 | 0,00 | 0,00 | 4,50 | 0,00 | 0,00 | 0,00 | 33,00 | 33,00 |
| `monthly_price` (Liste Fiyatı, \$) | 2.000 | 0 | 328,57 | 199,00 | 49,00 | 564,05 | 49,00 | 49,00 | 199,00 | 2.499,00 | 2.450,00 |
| `included_seats` (Dahil Koltuk) | 2.000 | 0 | 48,68 | 20,00 | 5,00 | 110,19 | 5,00 | 5,00 | 20,00 | 500,00 | 495,00 |
| `tenure_days` (Süre, Gün)* | 1.999 | 1 | 500,03 | 464,00 | 132,00 | 279,57 | 67,00 | 258,00 | 718,00 | 1.088,00 | 1.021,00 |

*\*Not: `tenure_days` değişkenindeki 1 eksik gözlem, `started_at` alanı boş olan tek kayıttan kaynaklanır. `mrr`, `seats` ve `additional_seats` değişkenleri güçlü biçimde sağa çarpıktır; ortalamanın medyandan ve moddan belirgin biçimde büyük olması Scale (\$799) ve Enterprise (\$2.499) paketlerinin etkisini göstermektedir.*

### 3.3. IQR Yöntemiyle Aykırı Değer Analizi

Sayısal değişkenlerde Çeyrekler Arası Açıklık ($IQR = Q_3 - Q_1$) yöntemiyle alt sınır ($Q_1 - 1.5 \times IQR$) ve üst sınır ($Q_3 + 1.5 \times IQR$) hesaplanmıştır (Tablo 3.3):

**Tablo 3.3. IQR Yöntemiyle Aykırı Değer Analizi Sonuçları**

| Değişken | Q1 | Q3 | IQR | Alt Sınır | Üst Sınır | Aykırı Sayısı | Aykırı Değer Oranı (%) |
|---|---:|---:|---:|---:|---:|---:|---:|
| `mrr` | 49,00 | 223,00 | 174,00 | -212,00 | 484,00 | 376 | %18,80 |
| `seats` | 4,00 | 23,00 | 19,00 | -24,50 | 51,50 | 338 | %16,90 |
| `additional_seats` | 0,00 | 0,00 | 0,00 | 0,00 | 0,00 | 456 | %22,80 |
| `monthly_price` | 49,00 | 199,00 | 150,00 | -176,00 | 424,00 | 376 | %18,80 |
| `included_seats` | 5,00 | 20,00 | 15,00 | -17,50 | 42,50 | 376 | %18,80 |
| `tenure_days` | 258,00 | 718,00 | 460,00 | -432,00 | 1.408,00 | 0 | %0,00 |

**İş Bağlamı Değerlendirmesi:** Aykırı olarak işaretlenen hiçbir gözlem otomatik olarak silinmemiş veya kırpılmamıştır. Bir gözlemin IQR sınırının dışında kalması tek başına hatalı veri anlamına gelmez:
- `mrr`, `monthly_price` ve `included_seats` değişkenlerinde üst sınır üzerindeki 376 kayıt, tam olarak `Scale` (272) ve `Enterprise` (104) planlarındaki geçerli B2B müşterileridir.
- `additional_seats` değişkeninde müşterilerin %77,20'si ek koltuk almadığı için $Q_1 = Q_3 = 0$ ($IQR = 0$) oluşmuş, ek koltuk alan 456 müşterinin tamamı istatistiksel olarak üst sınırın dışında kalmıştır. Bu kayıtlar büyüme/genişleme davranışını temsil eden geçerli iş verisidir.
- Görsel doğrulama `ml/reports/eda/figures/13_numeric_boxplots_iqr.png` kutu grafiklerinde sunulmuştur.

### 3.4. Pearson ve Spearman Korelasyon Analizi

Korelasyon analizinde metodolojik hijyen gereği tanımlayıcı ID sütunları (`subscription_id`, `account_id`, `plan_id`), hedef değişken (`churn`), veri sızıntısı içeren `tenure_days` ve yalnızca %6,0 kapsama sahip fatura/ödeme sütunları özellik matrisinden **hariç tutulmuştur**. Sabit/sıfır varyanslı sütun saptanmamış, analize giren 5 özellikte eksik değer bulunmadığından tüm çiftler $n = 2.000$ tam gözlem üzerinden hesaplanmıştır.

**Tablo 3.4. Sayısal Özellikler Pearson Doğrusal Korelasyon Matrisi ($n = 2.000$)**

| Değişken | `mrr` | `seats` | `additional_seats` | `monthly_price` | `included_seats` |
|---|---:|---:|---:|---:|---:|
| `mrr` | 1,0000 | 0,9456 | 0,2218 | 0,9989 | 0,9825 |
| `seats` | 0,9456 | 1,0000 | 0,2515 | 0,9429 | 0,9457 |
| `additional_seats` | 0,2218 | 0,2515 | 1,0000 | 0,1757 | 0,1107 |
| `monthly_price` | 0,9989 | 0,9429 | 0,1757 | 1,0000 | 0,9867 |
| `included_seats` | 0,9825 | 0,9457 | 0,1107 | 0,9867 | 1,0000 |

**Tablo 3.5. Sayısal Özellikler Spearman Monotonik Sıra Korelasyon Matrisi ($n = 2.000$)**

| Değişken | `mrr` | `seats` | `additional_seats` | `monthly_price` | `included_seats` |
|---|---:|---:|---:|---:|---:|
| `mrr` | 1,0000 | 0,9618 | 0,4130 | 0,9611 | 0,9611 |
| `seats` | 0,9618 | 1,0000 | 0,3973 | 0,9244 | 0,9244 |
| `additional_seats` | 0,4130 | 0,3973 | 1,0000 | 0,1809 | 0,1809 |
| `monthly_price` | 0,9611 | 0,9244 | 0,1809 | 1,0000 | 1,0000 |
| `included_seats` | 0,9611 | 0,9244 | 0,1809 | 1,0000 | 1,0000 |

**Hedef ve Veri Sızıntısı Değişkenlerinin Ayrı Değerlendirmesi:**
- Sayısal sözleşme özellikleri ile `churn` arasındaki keşifsel korelasyonlar sıfıra çok yakındır (`mrr`: Pearson `0.0183` / Spearman `0.0132`; `seats`: `0.0139` / `0.0091`; `additional_seats`: `-0.0186` / `0.0100`; `monthly_price`: `0.0193` / `0.0064`; `included_seats`: `0.0222` / `0.0064`). Bu durum, statik sözleşme özelliklerinin churn açısından zayıf sinyal taşıdığını doğrulamaktadır.
- `tenure_days` ile `churn` arasında Pearson `-0.2632`, Spearman `-0.2492` ($n = 1.999$) negatif korelasyon görünmektedir; ancak bu ilişki **hedef sızıntısından** kaynaklanır çünkü iptal edilen aboneliklerde süre `ended_at - started_at`, aktiflerde ise `2025-12-31 - started_at` olarak hesaplanmıştır.
- **Nedensellik Uyarısı:** Pearson doğrusal, Spearman ise monotonik sıra ilişkisini ölçer; korelasyon hiçbir koşulda nedensellik (*causation*) anlamına gelmez. Isı haritaları `14_pearson_correlation_heatmap.png` ve `15_spearman_correlation_heatmap.png` dosyalarında üretilmiştir.

### 3.5. Temel EDA Grafikleri ve Fatura Kapsam Bulgusu

Genel veri setinde 2.000 aboneliğin **1.590'ı aktif (%79,50)**, **410'u iptal edilmiştir (%20,50)**. Plan bazında en yüksek churn oranı `Enterprise` (%25,00, 26/104), segment bazında en düşük churn `mid_market` (%17,16, 81/472), edinme kanalında ise en düşük churn `partner` (%18,00) ve `referral` (%18,48) kanallarında gözlenmiştir.

En kritik veri kalitesi bulgusu **Fatura Kapsam Dengesizliği**dir (`12_invoice_coverage_breakdown.png`): 2.000 fatura kaydı yalnızca ilk 120 aboneliğe (`S000001`–`S000120`, %6,00) aittir; kalan 1.880 abonelikte (%94,00) fatura ve ödeme geçmişi yoktur. Bu nedenle fatura/ödeme değişkenleri genel model özelliklerine dahil edilmemiştir.

---

## 4. Modelleme

### 4.1. Zaman Noktasına Duyarlı ($T_0$) Modelleme Veri Seti ve Özellik Seti (v1.1.0)

Hedef sızıntısını önlemek için `ml/src/features/build_features.py` ile gözlem tarihi `T0 = 2024-12-31` ve veri kesim tarihi `2025-12-31` olarak sabitlenmiştir. Bu tarihte aktif olan **1.242 abonelik** kohorta alınmıştır (`target_churn_90d`: 56 pozitif [%4,51]; `target_churn_180d`: 108 pozitif [%8,70]; birincil hedef `target_churn_365d`: 182 pozitif [%14,65]).

Feature ablation deneyleri sonucunda 4 yedekli/sabit öznitelik çıkarılarak **Slim-No-Lag v1.1.0** şeması benimsenmiştir:
- **Kullanılan 6 Özellik (`region_excluded`):** `segment`, `acquisition_channel`, `plan_name` (kategorik); `account_age_days_at_t0`, `subscription_tenure_days_at_t0`, `subscription_start_month` (sayısal).
- **`region_included` Senaryosu (7 Özellik):** Yukarıdaki 6 özelliğe ek olarak `region`.
- **Hariç Tutulanlar:** `ended_at`, `status`, `churn`, `tenure_days` (hedef sızıntısı); `mrr`, `seats`, `additional_seats` ($T_0$ tarihsel anlık görüntüsü doğrulanamadı); fatura/ödeme sütunları (%6 kapsam); ID sütunları.

### 4.2. Kullanılan Algoritmalar ve Değerlendirme Metrikleri

Dört model ailesi aynı `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` bölünmeleri üzerinde karşılaştırılmıştır:
1. **Dummy Classifier (Prior Referansı):** Her gözlem için eğitim setindeki pozitif sınıf oranını tahmin eder.
2. **Logistic Regression:** L2 düzenlileştirmeli doğrusal taban model (`StandardScaler` + `OneHotEncoder` pipeline).
3. **Random Forest:** Ağaç topluluğu taban modeli.
4. **Gradient Boosting (`GradientBoostingClassifier`):** Varsayılan hiperparametreler `n_estimators=100`, `learning_rate=0.1`, `max_depth=3`, `min_samples_leaf=1`, `random_state=42`. Ayrıca sınıf dengesizliği için `BalancedSampleWeightClassifier` ve olasılık kalibrasyonu için 5-fold OOF Sigmoid (Platt Scaling, `CalibratedClassifierCV(..., ensemble=False)`) değerlendirilmiştir.

**Metriklerin Anlamı:**
- **Average Precision (AP / PR-AUC):** Dengesiz sınıflarda pozitif sınıfı üst sıralara taşıma başarısını ölçen birincil sıralama metriğidir (referans değer pozitif sınıf oranıdır).
- **ROC-AUC:** Rastgele seçilen bir pozitif örneğin bir negatif örnekten yüksek skor alma olasılığını ölçer (`0.50` = rastgele tahmin).
- **Brier Score ve Log Loss:** Tahmin edilen olasılıkların gerçekleşen sonuçlara yakınlığını ölçer (düşük değer daha iyidir).
- **Top-K Precision / Lift:** En yüksek riskli ilk %K müşteri seçildiğinde elde edilen isabet oranı ve baz orana göre kaldıraç katsayısıdır.

### 4.3. Model Karşılaştırma Tablosu (Tablo 1 — 2024 Kohortu 5-Fold CV, $n = 1.242$)

*(Not: Tablo 1'deki `Mean ± Std` değerleri 5 fold üzerindeki dağılımı özetler; güven aralığı veya istatistiksel anlamlılık testi değildir.)*

**Tablo 1. Farklı Modellerin Performans Karşılaştırması (2024 Kohortu 5-Fold Stratified CV, `target_churn_365d`)**

| Senaryo | Model / Konfigürasyon | Kalibrasyon | AP (Mean ± Std) | ROC-AUC (Mean ± Std) | Brier (Mean ± Std) | Log Loss (Mean ± Std) |
|---|---|---|---:|---:|---:|---:|
| `region_included` | `dummy` (Referans) | Yok | 0,1465 ± 0,0019 | 0,5000 ± 0,0000 | 0,1251 ± 0,0013 | — |
| `region_included` | `logistic_regression` (baseline) | Yok | 0,1768 ± 0,0224 | 0,5498 ± 0,0207 | 0,1258 ± 0,0010 | — |
| `region_included` | `random_forest` (baseline) | Yok | 0,1684 ± 0,0154 | 0,5483 ± 0,0329 | 0,1443 ± 0,0037 | — |
| `region_included` | `gradient_boosting` (baseline) | Yok | 0,1875 ± 0,0246 | 0,5844 ± 0,0522 | 0,1339 ± 0,0051 | 0,4400 ± 0,0218 |
| `region_excluded` | `logistic_regression` (baseline) | Yok | 0,1805 ± 0,0175 | 0,5614 ± 0,0211 | 0,1251 ± 0,0011 | 0,4159 ± 0,0047 |
| `region_excluded` | `random_forest` (baseline) | Yok | 0,1785 ± 0,0201 | 0,5596 ± 0,0228 | 0,1496 ± 0,0071 | — |
| `region_excluded` | `gradient_boosting` (baseline) | Yok | 0,1774 ± 0,0268 | 0,5816 ± 0,0563 | 0,1343 ± 0,0059 | 0,4380 ± 0,0233 |
| `region_excluded` | `balanced_gb_region_excluded` | Yok | 0,1907 ± 0,0154 | 0,5927 ± 0,0454 | 0,2093 ± 0,0071 | 0,5942 ± 0,0185 |
| `region_excluded` | **`balanced_gb_region_excluded` (Final Prototip)** | **Sigmoid** | **0,1907 ± 0,0154** | **0,5927 ± 0,0454** | **0,1234 ± 0,0025** | **0,4081 ± 0,0087** |

Nested hiperparametre optimizasyonunda 17 adaylı ızgara araması, 4 Gradient Boosting konfigürasyonunun hiçbirinde dış CV AP skorunu sabit baseline parametrelere kıyasla iyileştirememiştir (`balanced_gb_region_excluded`: baseline `0.1907` vs tuned `0.1771`).

### 4.4. Hesap-Ayrık Zamansal Geri Test (Temporal Backtest) ve Metodolojik Ayrım

**Kritik Metodolojik Ayrım:** Final prototip artifact (`1.0.0-prototype`, `balanced_gb_region_excluded`, Sigmoid kalibrasyonlu, 2024 kohortu ile eğitilmiş) ile zamansal geri testte seçilen model (`baseline_gb_region_included__baseline`, kalibrasyonsuz, 2023 kohortu ile eğitilmiş) **farklı model konfigürasyonlarıdır**.

Zamansal geri testte eğitim kohortu `T0 = 2023-12-31` (660 satır, 128 pozitif / %19,39; etiket penceresi bitişi `2024-12-30 < 2024-12-31`), hesap-ayrık test kohortu ise `T0 = 2024-12-31` (532 ortak hesap çıkarıldıktan sonra **710 satır**, 129 pozitif / %18,17; 0 ortak hesap) olarak kurulmuştur. 2024 kohortu önceki CV deneylerinde zaten kullanıldığından bu test **dokunulmamış bağımsız dış holdout değildir** (Tablo 2).

**Tablo 2. Hesap-Ayrık Zamansal Geri Test Sonuçları ($n = 710$, 129 Pozitif / %18,17)**

| Metrik (710 Satırlık Hesap-Ayrık Test) | Seçilen Model (`baseline_gb_region_included__baseline`) | Dummy Prior Referansı (Eğitim Oranı: 0,1939) | Fark (Model − Referans) |
|---|---:|---:|---:|
| **Average Precision (AP)** | **0,1952** | 0,1817 | +0,0135 |
| **ROC-AUC** | **0,4927** | 0,5000 | -0,0073 |
| **Brier Score** *(kalibrasyonsuz, düşük iyi)* | 0,1630 | 0,1488 | +0,0142 |
| **Log Loss** *(kalibrasyonsuz, düşük iyi)* | 0,5266 | 0,4744 | +0,0522 |

Top-K kapasite değerlendirmesinde Top-5% (35 hesap) Precision `0.2000` (1.10x lift), Top-10% (71 hesap) `0.1831` (1.01x lift), Top-15% (106 hesap) `0.1981` (1.09x lift) ve Top-20% (142 hesap) `0.1761` (0.97x lift) elde edilmiştir.

### 4.5. Uygulamada Tarihsel Prototip Tahmin Çalıştırması (Ekran Görüntüsü)

Geliştirilen **Churn Intelligence SaaS** yerel demo ortamında (`compose.demo.yaml`), `1.0.0-prototype` modeliyle `T0 = 2024-12-31` gözlem tarihi ve `2025-12-31` veri kesim tarihi için çalıştırılan başarılı tarihsel tahmin simülasyonu (**1.242** skorlanan abonelik) `docs/final-report/figures/historical_demo_prediction_run.png` ekran görüntüsünde sunulmuştur. Bu ekran görüntüsü uçtan uca yazılım-model entegrasyonunu kanıtlamakta olup, arayüzdeki uyarı etiketlerinde de açıkça belirtildiği gibi **canlı üretim tahmini veya doğrulanmış üretim başarısı değildir**.

---

## 5. Sonuçlar, Karar Destek Mimarisi ve Yorumlar

### 5.1. Veri Setinin Üretim Kullanımı İçin Neden Yeterli Olmadığı

`ml/reports/modeling/data_readiness/data_readiness_audit.md` denetimi sonucunda genel üretim modeli adaylığı **`blocked`** olarak belirlenmiştir:
1. Zamansal geri testte ROC-AUC (`0.4927`), Brier (`0.1630`) ve Log Loss (`0.5266`) değerleri sabit baz oran referansını geçememektedir; AP artışı (`+0.0135`) sınırlıdır.
2. Davranışsal ürün kullanım verileri, destek talepleri ve tam kapsamlı fatura/ödeme verileri (yalnızca %6 kapsam) eksiktir.
3. Statik alanlar (`region`, `segment`, `plan_name`) için tarihsel anlık görüntü doğrulaması yoktur ve kaynak kapsamı bağımsız olarak doğrulanmamıştır.
4. Dokunulmamış bağımsız dış test seti bulunmamaktadır.

Bu nedenle `1.0.0-prototype` modeli **yalnızca tarihsel simülasyon/demo adayı** (`prototype_historical_demo_candidate`) olarak dondurulmuştur.

### 5.2. Karar Destek Platformu Mimarisi ve Kullanıcı Akışı

Geliştirilen **Churn Intelligence SaaS** MVP platformu dört katmanlı güvenli mimari üzerine kuruludur:
- **Next.js Frontend + BFF Katmanı:** `HttpOnly` cookie tabanlı oturum yönetimi (`ci_access_token`, `ci_refresh_token`, `ci_refresh_idempotency_key`, `ci_active_tenant`), istemci oturum izleme/aktivite yenileme/oturum geri yükleme, `Origin`/CSRF koruması ve rol duyarlı Türkçe kullanıcı arayüzü. Tarihsel demo çalıştırmalarında `T0 = 2024-12-31`, kesim tarihi `2025-12-31` ve "üretim doğrulaması yapılmamış tarihsel prototip" etiketleri açıkça gösterilir.
- **ASP.NET Core (.NET 10) Backend API:** 15 dakikalık `sid` claim'li access JWT + PostgreSQL tabanlı sunucu taraflı oturum yönetimi (`2 saat` idle, `12 saat` absolute, 256-bit opaque refresh token rotasyonu, 15 sn idempotency penceresi, reuse detection ve logout/logout-all/parola sıfırlama anında oturum iptali), PostgreSQL DataProtection key ring kalıcılığı, çok kiracılı (*multi-tenant*) izolasyon (`TenantResolutionMiddleware`, EF Core global query filter, yazma izolasyonu), 4 seviyeli rol yetkilendirmesi (`Owner`, `Admin`, `Analyst`, `Viewer`), yapılandırılabilir açık kayıt kontrolü ve ayrıştırılmış auth/refresh hız sınırlaması.
- **PostgreSQL Veritabanı:** Toplam 20 uygulama tablosu (10 domain, 7 Identity, 3 platform altyapı: `data_protection_keys`, `user_sessions`, `user_session_refresh_tokens`) + `ef_migrations_history`, composite foreign key izolasyonu, `InterventionEvent` değiştirilemez (*immutable*) olay geçmişi ve tek aktif model sürümü kısıtı.
- **FastAPI ML Inference Servisi:** Dondurulmuş `.joblib` artifact'ini yükler; backend her tahmin çağrısında `model_version` ve `artifact_sha256` doğrulaması yapar.
- **İnsan Denetimli (Human-in-the-Loop) Müdahale Akışı ve Salt Okunur Demo Önizlemesi:** Sistem otomatik e-posta göndermez veya otomatik indirim uygulamaz. Açıklanabilir C# kural motoru Top-K (`%5`, `%10`, `%15`, `%20`) kapsamındaki abonelikler için 5 öneri tipi (`executive_outreach`, `csm_check_in`, `onboarding_check_in`, `plan_value_review`, `retention_review`) üretir. Operasyonel çalıştırmalarda (`validated` model) öneriler veritabanına yazılarak atama, durum geçişi ve sonuç kaydı (`PredictionOutcome`) yönetilir; `Exhibition` ve `Development` ortamlarındaki `historical_demo` çalıştırmalarında ise yalnızca salt okunur **Tarihsel Prototip Top-K Müdahale Önerisi Önizlemesi** sunulur ve veritabanına hiçbir müdahale veya olay kaydı yazılmaz.
- **Production ve Exhibition Ortam Ayrımı:** Production (`ci-churn-showcase-2026` / `ci-api`) ortamında açık kayıt ve `historical_demo` kapalıdır; proje sergisine özel izole Exhibition (`ci-churn-exhibition` / `ci-api-exhibition`, ayrı Neon `exhibition` branch'i) ortamında ise ziyaretçi kaydı, sentetik CSV içe aktarma, pasif `1.0.0-prototype` ile tarihsel demo ve salt okunur Top-K önizlemesi güvenle sunulur.

### 5.3. Gelecek Çalışma Önerileri

1. Gerçek B2B SaaS üretim telemetrisi (günlük/haftalık aktif kullanıcı oranı, özellik kullanımı, destek talebi yoğunluğu, %100 kapsamlı ödeme geçmişi) ile yeni veri toplama hattı kurulması.
2. Tarihsel değişiklik geçmişi (SCD Type 2) tutulan abonelik ve plan anlık görüntülerinin oluşturulması.
3. Tamamen dokunulmamış ileri tarihli dış test kohortu üzerinde zamansal doğrulama sonrası model yönetişim CLI'ı ile üretim onay sürecinin işletilmesi.
4. Parola sıfırlama mekanizması (`forgot-password` / `reset-password` ve Resend HTTPS API entegrasyonu) kod tabanında uygulanmış olup doğrulanmış gönderici alan adı (*verified sending domain*) sağlanana kadar kapalı tutulmaktadır; canlı dağıtım öncesinde doğrulanmış e-posta gönderici yapılandırmasının etkinleştirilmesi ve e-posta doğrulama (*email verification*) akışının eklenmesi.

---

## 6. Kaynakça

1. Analytics Engineering. *SaaS Subscriptions & Customer Churn Dataset v1.0.0*. Creative Commons Attribution 4.0 International (CC BY 4.0). https://www.analyticsengineering.com/datasets/saas-subscriptions
2. Breiman, L. (2001). Random Forests. *Machine Learning*, 45(1), 5–32.
3. Friedman, J. H. (2001). Greedy Function Approximation: A Gradient Boosting Machine. *Annals of Statistics*, 29(5), 1189–1232.
4. Platt, J. C. (1999). Probabilistic Outputs for Support Vector Machines and Comparisons to Regularized Likelihood Methods. *Advances in Large Margin Classifiers*, MIT Press, 61–74.
5. Saito, T., & Rehmsmeier, M. (2015). The Precision-Recall Plot Is More Informative than the ROC Plot When Evaluating Binary Classifiers on Imbalanced Datasets. *PLOS ONE*, 10(3), e0118432.
6. Pedregosa, F., Varoquaux, G., Gramfort, A., et al. (2011). Scikit-learn: Machine Learning in Python. *Journal of Machine Learning Research*, 12, 2825–2830.
7. NIST Special Publication 800-63B. *Digital Identity Guidelines: Authentication and Lifecycle Management*.

---

## 7. EK-1: Python Kodları

Aşağıda veri temizleme, istatistiksel EDA (tanımlayıcı istatistikler, IQR, Pearson/Spearman korelasyonları), zaman noktası özellik üretimi ve final prototip model eğitiminde kullanılan temel Python modülleri özetlenmiştir.

### EK-1.1. İstatistiksel EDA Modülü (`ml/src/eda/statistics.py` — Özet)

```python
def compute_iqr_outlier_analysis(
    df: pd.DataFrame,
    columns: Optional[Iterable[str]] = None,
    iqr_multiplier: float = 1.5,
) -> Dict[str, Any]:
    """IQR yöntemiyle aykırı değer analizi (yalnızca tanısal; silme/kırpma yapmaz)."""
    total_rows = int(len(df))
    target_cols = _resolve_numeric_columns(df, columns, exclude_ids=True)
    variables: Dict[str, Dict[str, Any]] = {}
    for col in target_cols:
        valid = pd.to_numeric(df[col], errors="coerce").dropna()
        if len(valid) == 0:
            continue
        q1, q3 = float(valid.quantile(0.25)), float(valid.quantile(0.75))
        iqr = q3 - q1
        lower_bound = q1 - iqr_multiplier * iqr
        upper_bound = q3 + iqr_multiplier * iqr
        outlier_count = int(((valid < lower_bound) | (valid > upper_bound)).sum())
        variables[col] = {
            "q1": round(q1, 2),
            "q3": round(q3, 2),
            "iqr": round(iqr, 2),
            "lower_bound": round(lower_bound, 2),
            "upper_bound": round(upper_bound, 2),
            "outlier_count": outlier_count,
            "outlier_pct": round((outlier_count / len(valid)) * 100.0, 2),
        }
    return {"method": "IQR", "action_taken": "diagnostic_only_no_removal_or_clipping", "variables": variables}
```

### EK-1.2. Korelasyon Analizi Sızıntı ve ID Hariç Tutma Kuralı (`ml/src/eda/statistics.py`)

```python
def is_identifier_column(column_name: str) -> bool:
    normalized = column_name.strip().lower()
    return normalized == "id" or normalized.endswith("_id")
```

Korelasyon fonksiyonu (`compute_correlation_analysis`), `is_identifier_column` ile ID sütunlarını, `DEFAULT_TARGET_COLUMNS` (`churn`) ile hedef sütununu, `DEFAULT_LEAKAGE_COLUMNS` (`tenure_days`) ile sızıntı sütununu, `DEFAULT_BILLING_SUBSET_COLUMNS` ile %6 kapsamlı fatura sütunlarını ve sıfır varyanslı sütunları özellik matrisinden otomatik olarak ayırarak hem Pearson hem Spearman matrislerini deterministik biçimde üretir.

### EK-1.3. Zaman Noktası ($T_0$) Kohort ve Hedef Üretimi (`ml/src/features/build_features.py`)

- Kohort kuralı: `started_at <= T0` ve (`ended_at is NULL` veya `ended_at > T0`).
- Hedef kuralı: `target_churn_{h}d = 1` eğer `T0 < ended_at <= T0 + timedelta(days=h)` ise, aksi halde `0`.
- Hiyerarşik tutarlılık doğrulaması: Her satırda `target_churn_90d <= target_churn_180d <= target_churn_365d`.

### EK-1.4. Final Prototip Model ve Kalibrasyon Pipeline'ı (`ml/src/models/build_final_model.py`)

- Temel tahminci: `BalancedSampleWeightClassifier(GradientBoostingClassifier(n_estimators=100, learning_rate=0.1, max_depth=3, min_samples_leaf=1, random_state=42))`
- Kalibrasyon: `CalibratedClassifierCV(estimator=..., method="sigmoid", cv=StratifiedKFold(n_splits=5, shuffle=True, random_state=42), ensemble=False)`
- Çıktılar: `.joblib` artifact (Git dışı, SHA-256 doğrulamalı), `model_metadata.json` ve `model_card.md`.
