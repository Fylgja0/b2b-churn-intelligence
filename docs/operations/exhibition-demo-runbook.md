# Proje Sergisi (Exhibition) Kullanım Rehberi (Demo Runbook)

Bu rehber, **B2B Churn Intelligence** platformunun proje sergisi sırasında ziyaretçilere ve jüri üyelerine adım adım, güvenli ve tutarlı biçimde sunulması için hazırlanmış uygulamalı kullanım kılavuzudur.

- **Sergide Kullanılacak Uygulama Adresi:** `https://ci-churn-exhibition.vercel.app`
- **Altyapı Eşleşmesi:** Vercel `ci-churn-exhibition` → Railway `ci-api-exhibition` (`ASPNETCORE_ENVIRONMENT=Exhibition`) → Neon `exhibition` branch + ortak `ci-ml-inference`

> [!IMPORTANT]
> **Sergide Neden Production Yerine Exhibition Kullanılmalıdır?**
> - **Production (`ci-churn-showcase-2026` / `ci-api`)** canlı platform altyapısını, kullanıcı/workspace izolasyonunu ve güvenli uygulama akışlarını göstermek içindir. Production ortamında herkese açık yeni hesap kaydı kapalıdır (`AuthSecurity__AllowPublicRegistration=false`), `historical_demo` kapalıdır (`PredictionRuns__EnableHistoricalDemo=false`) ve prototip model `validated` olmadığı için operasyonel tahmin çalıştırması beklenen biçimde engellenir.
> - **Exhibition (`ci-churn-exhibition` / `ci-api-exhibition`)** ise sergi sunumu için izole edilmiş ortamdır: herkese açık ziyaretçi kaydı açıktır, ayrı bir Neon `exhibition` veritabanı dalı kullanılır, `PredictionRuns__EnableHistoricalDemo=true` ile pasif `1.0.0-prototype` modeli üzerinden tarihsel demo çalıştırılabilir ve Top-K öneri önizlemesi salt okunur olarak gösterilebilir.
> - Her iki ortamda da doğrulanmış gönderici alan adı (*verified sending domain*) ve Resend e-posta altyapısı etkinleştirilmediği için parola sıfırlama kapalıdır (`Email__Enabled=false`).

> [!WARNING]
> **Bilimsel ve Operasyonel Kapsam Uyarısı:**
> Bu demo akışında kullanılan veriler tamamen **sentetiktir**, skorlama **`T0 = 2024-12-31`** tarihsel kohortu üzerinde yapılan bir **tarihsel prototip çalışmasıdır** ve kullanılan model (`1.0.0-prototype`) üretim doğrulaması yapılmamış bir **prototip modeldir**. Üretilen skorlar ve Top-K müdahale önerisi önizlemeleri **gerçek müşteri aksiyonu veya canlı geleceğe yönelik tahmin değildir**.

---

## 1. Ziyaretçi Hesabı Oluşturma ve Giriş Yapma

1. Tarayıcıda **`https://ci-churn-exhibition.vercel.app`** adresini açın.
2. Giriş ekranının altındaki **Hesap oluştur** (`/register`) bağlantısına tıklayın.
3. Kişisel veya geçici bir e-posta adresi ile en az **12 karakterli** bir parola belirleyerek **Hesap Oluştur** düğmesine tıklayın (bu dokümanda paylaşımlı hesap veya parola yer almaz; her ziyaretçi kendi hesabını oluşturur).
4. Kayıt tamamlandığında sistem sunucu taraflı bir oturum (`user_sessions`) oluşturur, `HttpOnly` çerezleri (`ci_access_token`, `ci_refresh_token`, `ci_refresh_idempotency_key`) yerleştirir ve sizi otomatik olarak workspace ekranına (`/tenants`) yönlendirir.
5. Mevcut bir sergi hesabıyla yeniden giriş yapmak için `/login` ekranını kullanabilirsiniz.

---

## 2. Yeni Workspace (Tenant) Oluşturma

1. `/tenants` ekranında yeni bir çalışma alanı adı ve kısa ad (*slug*) girerek kendi izole workspace'inizi oluşturun (ör. `Sergi Demo Workspace`).
2. Oluşturduğunuz workspace'i seçin. Seçimle birlikte BFF `ci_active_tenant` çerezini günceller ve bu kullanıcı ilgili workspace üzerinde `owner` rolüyle yetkilendirilir.
3. Her ziyaretçinin workspace'i çok kiracılı izolasyon (EF Core global query filter + composite foreign key'ler) ile diğer ziyaretçilerden tamamen ayrıdır.

---

## 3. Örnek Sentetik CSV Dosyalarının İndirilmesi

1. Sol menüden **Müşteri Yönetimi → Veri İçe Aktarma** (`/data-imports`) ekranına gidin.
2. **Sergi / Hızlı Başlangıç Örnek Veri Seti (Sentetik)** kartından üç örnek dosyayı bilgisayarınıza indirin:
   - `plans.csv` (4 plan)
   - `accounts.csv` (1.999 geçerli hesap)
   - `subscriptions.csv` (1.999 geçerli abonelik)

---

## 4. CSV Önizleme (Preview) ve Veritabanına Uygulama (Apply)

1. İndirdiğiniz üç dosyayı ilgili alanlara yükleyin:
   - **Plan Eşleştirme CSV:** `plans.csv`
   - **Hesaplar CSV:** `accounts.csv`
   - **Abonelikler CSV:** `subscriptions.csv`
2. Önce **Önizleme Oluştur** düğmesine tıklayın.
   - Ekranda **Önizleme Raporu (Veritabanına Yazılmadı)** ve **Önizleme (Dry-Run)** rozeti görünür.
   - Eksik tarihli satırlar (`A000030` / `S000030`) doğrulama kuralları gereği otomatik olarak atlanır; geçerli **1.999 hesap** ve **1.999 abonelik** kaydının içe aktarılmaya hazır olduğu görülür.
3. Rapor doğrulandıktan sonra **Veritabanına Uygula** düğmesine tıklayın ve **Veri İçe Aktarmayı Onayla** penceresinde **Evet, Uygula** seçeneğini onaylayın.
4. İşlem tamamlandığında **İçe Aktarma Tamamlandı** (**Uygulandı**) raporu görünür ve 1.999 geçerli hesap/abonelik kaydı yalnızca aktif workspace'inize aktarılır.
5. İsterseniz **Genel → Genel Bakış** (`/dashboard`), **Hesaplar** (`/accounts`) ve **Abonelikler** (`/subscriptions`) ekranlarından aktarılan verilerin canlı KPI'lara yansıdığını gösterebilirsiniz.

---

## 5. Tarihsel Prototip Tahmin Çalıştırmasının Başlatılması

1. Sol menüden **Analiz → Tahmin Çalıştırmaları** (`/prediction-runs`) ekranına gidin.
2. Ekranda **Tarihsel Prototip Demo Modu (Üretim Doğrulamasız)** bilgilendirme kartını ve pasif `1.0.0-prototype` model bilgilerini inceleyin.
3. **Tarihsel Demo Başlat** düğmesine tıklayın ve onay penceresinde **Evet, Demoyu Başlat** ile çalıştırmayı başlatın.
4. Backend API, `T0 = 2024-12-31` gözlem tarihindeki uygun kohortu (zaman sızıntısını önleyecek biçimde `T0` anında aktif olan **1.242 uygun abonelik**) FastAPI ML Inference servisine (`POST /v1/predict`) gönderir, `model_version` ve `artifact_sha256` değerlerini doğrular ve sonuçları atomik olarak kaydeder.
   - *Neden 1.999 yerine 1.242 abonelik skorlanır?* `T0 = 2024-12-31` sonrasında başlayan 571 abonelik ve `T0` veya öncesinde kapanmış 186 abonelik tarihsel kohort dışında tutulur (`1.242 + 571 + 186 = 1.999`).

---

## 6. Tahmin Sonuçlarının Görüntülenmesi

1. Tamamlanan `Prototip Demo` çalıştırmasının detayına veya sonuçlar ekranına (`/prediction-runs/<runId>/results`) gidin.
2. Üst kısımda **Tarihsel Prototip Demo Sonuçları — Üretim Doğrulaması Yapılmamıştır** uyarısının göründüğünü vurgulayın.
3. Sıralı 1.242 abonelik için kalibre edilmiş kayıp olasılıklarını (`churn_probability`), sıralama konumlarını (`rank_position`), arama ve olasılık aralığı filtrelerini inceleyin.
4. Bu ekrandaki **Salt Okunur Top-K Öneri Önizlemesi** kısayoluyla doğrudan müdahale önizlemesine geçebilir veya bir sonraki adımdaki menü yolunu izleyebilirsiniz.

---

## 7. Salt Okunur Top-K Müdahale Önerisi Önizlemesinin Sunulması

1. Sol menüden **Operasyon → Müdahaleler** (`/interventions`) ekranına gidin.
2. Çalıştırma seçiciden az önce tamamlanan `historical_demo` çalıştırmasını seçin.
3. Ekranda **Tarihsel Prototip Demo Çalıştırması — Yazma Korumalı** uyarısı ile birlikte **`Tarihsel Prototip Top-K Müdahale Önerisi Önizlemesi`** kartı açılır (**Salt Okunur Demo Önizlemesi** · **Kaydedilmez · Kural Tabanlı Öneri** rozetleriyle).
4. Kapasite seçiciden **`%5`**, **`%10`** (varsayılan), **`%15`** ve **`%20`** seçenekleri arasında geçiş yaparak Top-K kapsamının nasıl değiştiğini canlı olarak gösterin (`GET /api/prediction-runs/{runId}/recommendations/preview?capacityPct=...`).
5. Tablodaki her satırda açıklanabilir C# kural motorunun (`InterventionRecommendationRuleEngine`) ürettiği 5 öneri tipini (`executive_outreach`, `csm_check_in`, `onboarding_check_in`, `plan_value_review`, `retention_review`), öncelik düzeyini (`Kritik`, `Yüksek`, `Orta`, `Standart`), **gerekçe** ve **önerilen aksiyon** metinlerini ziyaretçilere sunun.
6. **Salt Okunurluk ve Model Yönetişimi Vurgusu:**
   - Bu ekran tamamen **salt okunurdur** (`IsPreviewOnly = true`, `IsDemo = true`, `IsReadOnlyPreview = true`).
   - Veritabanına hiçbir `intervention_recommendations` veya `intervention_events` kaydı **yazılmaz**.
   - Atama, durum değiştirme, iletişim kaydı ve gerçek sonuç kaydı işlemleri bu ekranda ve backend'de kapalıdır (`409 Conflict`). Bu kısıt, doğrulanmamış prototip model sonuçlarının operasyonel karar kayıtlarına karışmasını önleyen bilinçli bir yönetişim korumasıdır.

---

## 8. Kontrollü Teşhis Adımları (Sergi Sırasında Sorun Yaşanır İse)

Sergi sırasında veri, oturum veya servis sağlığıyla ilgili bir aksaklık görülürse aşağıdaki salt okunur ve güvenli kontrolleri uygulayın:

1. **Yanlış Ortam Kontrolü:** Tarayıcı adres çubuğunun `https://ci-churn-exhibition.vercel.app` olduğunu doğrulayın (`ci-churn-showcase-2026` Production adresinde kayıt ve `historical_demo` kasıtlı olarak kapalıdır).
2. **Oturum / Çerez Durumu:**
   - Oturum 2 saat hareketsizlik (*idle*) veya 12 saat mutlak (*absolute*) süre sınırına ulaştıysa sistem güvenli biçimde `/login` ekranına yönlendirir; yeniden giriş yapın.
   - Çoklu sekmede beklenmedik `401` görülürse çıkış yapıp tekrar giriş yapın; tarayıcıda üçüncü parti/çerez engellemesi olmadığından emin olun.
3. **Auth Konfigürasyonu Kontrolü:**
   - Tarayıcı veya `curl` ile `GET https://ci-churn-exhibition.vercel.app/api/auth/config` yanıtının `{"publicRegistrationEnabled":true,"passwordResetEnabled":false}` döndüğünü kontrol edin.
4. **Backend ve ML Servisi Sağlık Kontrolü:**
   - Railway `ci-api-exhibition` servisi için `/health/live` ve `/health/ready` uçlarının `Healthy` döndüğünü doğrulayın (`ready` kontrolü PostgreSQL ve `ci-ml-inference` erişimini birlikte denetler).
5. **CSV İçe Aktarma veya Tahmin Hatası:**
   - Aynı workspace'e aynı CSV dosyaları tekrar uygulandığında mevcut `external_account_id` / `external_subscription_id` kayıtları idempotent biçimde atlanır (hata değildir).
   - `historical_demo` başlatılamıyorsa `Model Sürümleri` (`/model-versions`) ekranında pasif `1.0.0-prototype` (`prototype_historical_demo_candidate`) kaydının mevcut olduğunu kontrol edin.
   - Hız sınırlaması (`429 Too Many Requests`) tetiklendiyse 60 saniyelik pencerenin yenilenmesini bekleyin.
6. **Canlı Veritabanına Doğrudan Müdahale Etmeyin:** Sergi sırasında Production veya Exhibition veritabanlarına manuel SQL müdahalesi yapmayın; temiz bir ziyaretçi akışı göstermek için yeni bir workspace oluşturmanız yeterlidir.

---

## İlgili Belgeler

- [Proje Sergisi (Exhibition) Dağıtım ve Operasyon Rehberi](exhibition-deployment-guide.md)
- [Tarihsel Tahmin Çalıştırma](historical-prediction-execution.md)
- [Müdahale Karar Motoru ve Yaşam Döngüsü](intervention-decision-workflow.md)
- [Yerel MVP Demo Kurulum ve Sunum Rehberi](local-demo-guide.md)
