# Sistem Genel Bakışı

Bu belge, B2B Churn Intelligence platformunun uçtan uca bileşen mimarisini, servisler arası sorumluluk sınırlarını ve senkron HTTP veri akışlarını özetler.

## 1. Uçtan Uca Mimari Diyagram

```mermaid
flowchart LR
    Browser["Tarayıcı<br/>(React / Next.js UI)"]
    BFF["Next.js App Router + BFF<br/>(localhost:3000)"]
    Api[".NET 10 Backend API<br/>(127.0.0.1:8080)"]
    Db[("PostgreSQL / Neon<br/>(Dış Veritabanı)")]
    MlApi["FastAPI ML Inference<br/>(Dahili Port 8000)"]
    Model["Model Artifact (.joblib)<br/>+ model_metadata.json"]

    Browser -->|"HTTP (HttpOnly Cookie + Origin)"| BFF
    BFF -->|"HTTP JSON (Bearer JWT + X-Tenant-Id)"| Api
    Api -->|"EF Core / Npgsql (SSL)"| Db
    Api -->|"HTTP POST /v1/predict<br/>(<= 1000 kayıt, 6 feature)"| MlApi
    MlApi --> Model
```

## 2. Servis Sorumluluk Sınırları

| Bileşen | Sorumluluklar | Bilinçli Olarak Kapsam Dışı Olanlar |
| --- | --- | --- |
| **Next.js Frontend + BFF (`frontend/`)** | App Router ekranları, yetki farkındalıklı navigasyon, Zod doğrulaması, `HttpOnly` cookie oturumu (`ci_access_token`, `ci_refresh_token`, `ci_refresh_idempotency_key`, `ci_active_tenant`), istemci oturum izleme/aktivite yenileme/oturum geri yükleme, CSRF `Origin` kontrolü ve sunucu taraflı BFF Route Handler'ları | Doğrudan veritabanı erişimi, doğrudan FastAPI çağrısı, tarayıcıda JWT/refresh token saklama, nihai iş/yetki otoritesi |
| **.NET 10 Backend API (`backend/`)** | Kimlik doğrulama (Identity + 15 dk JWT `sid` + PostgreSQL oturum/refresh rotasyonu), DataProtection key ring, Resend tabanlı parola sıfırlama (konfigürasyona bağlı), veritabanı tabanlı tenant/rol çözümleme, EF Core global query filter ve write isolation, hesap/abonelik CRUD, CSV içe aktarma, model kataloğu, tahmin çalıştırma orkestrasyonu, SHA-256 doğrulama, açıklanabilir 5 tipli Top-K müdahale motoru, salt okunur demo önizlemesi ve sonuç yaşam döngüsü | ML modeli eğitimi veya pickle/joblib deserializasyonu |
| **FastAPI ML Inference (`ml/api/`)** | Startup (`lifespan`) sırasında `.joblib` artifact ve metadata yükleme, `GET /health`, katı 6-feature şemasıyla `POST /v1/predict` (1–1000 kayıt) ve `model_version` + `artifact_sha256` + `churn_probability` döndürme | Veritabanı bağlantısı, tenant çözümleme, authentication, authorization, Top-K veya müdahale iş kuralları |
| **PostgreSQL / Neon** | Çok kiracılı ilişkisel şema (`snake_case`, 20 uygulama tablosu + `ef_migrations_history`), composite foreign key'ler, tek aktif model kısıtı (`uq_model_versions_single_active`), optimistic concurrency (`concurrency_version`), benzersiz e-posta indeksi, DataProtection anahtarları ve sunucu taraflı oturum/refresh zinciri | Uygulama seviyesi RLS politikaları (mevcut sürümde kullanılmamaktadır) |
| **Operasyonel CLI Araçları (`backend/tools/`)** | `HistoricalImport` (dry-run / `--apply` tarihsel veri ve pasif model içe aktarma), `ModelGovernance` (yalnızca `validated` model `promote`) ve `E2EBootstrap` (izole E2E migration + model aktivasyonu) | HTTP API üzerinden model promotion veya ham tarihsel veri seti + pasif model tohumlama (kiracı CSV içe aktarma `DataImportsController` üzerinden `TenantWrite` yetkisiyle desteklenir) |

## 3. Temel Senkron Veri Akışları

Platformda tüm bileşenler arası iletişim senkron olarak yürür; mevcut sistemde arka plan kuyruğu veya mesaj aracısı bulunmaz:
- **Next.js BFF ↔ .NET API:** Senkron **HTTP/JSON**
- **.NET API ↔ FastAPI ML Inference:** Senkron **HTTP/JSON**
- **.NET API ↔ PostgreSQL / Neon:** **EF Core / Npgsql** (SSL bağlantılı ilişkisel veritabanı protokolü)

### 3.1. Oturum Açma, Otomatik Yenileme ve Workspace Seçimi

1. Tarayıcı `POST /api/auth/login` (Next.js BFF) çağrısı yapar; BFF `Origin` başlığını doğrular ve .NET API `POST /api/auth/login` endpoint'ini çağırır.
2. .NET API PostgreSQL üzerinde tenant'tan bağımsız bir `user_sessions` kaydı oluşturur, 15 dakikalık `sid` claim'li access JWT ve 256-bit opaque refresh token üretir. BFF, belirteçleri yalnızca `HttpOnly` çerezlere (`ci_access_token`, `ci_refresh_token`, `ci_refresh_idempotency_key`) yazar ve tarayıcı JavaScript'ine token dönmez.
3. Aktif kullanıcı oturumu `SessionActivityMonitor` tarafından izlenir: gerçek kullanıcı etkileşimi olduğunda 2 dakikalık throttle ile `POST /api/auth/activity`, access token bitimine 2 dakika kala proaktif `POST /api/auth/refresh` çağrılır (15 sn idempotency penceresi + rotasyon). Sayfa yeniden yüklendiğinde süresi dolmuş access cookie `<SessionRestoreGate />` veya BFF route helper'ı tarafından şeffaf biçimde yenilenir; 2 saat idle veya 12 saat absolute sınır aşıldığında oturum otomatik sonlandırılır.
4. Kullanıcı `/tenants` ekranında erişebildiği workspace'lerden birini seçtiğinde BFF, `ci_active_tenant` çerezini günceller.
5. Sonraki korumalı ekranlarda BFF, `Authorization: Bearer <token>` ve `X-Tenant-Id` başlıklarını yalnızca çerezlerden okuyarak .NET API'ye iletir.

### 3.2. Tarihsel Tahmin Çalıştırma (`historical_simulation` / `historical_demo`)

1. Yetkili kullanıcı (`TenantWrite`: `owner`, `admin`, `analyst`) tahmin çalıştırmasını başlatır.
2. .NET API, `historical_simulation` için aktif ve `validation_status = "validated"` olan modeli; `historical_demo` için ise yalnızca `Development` veya `Exhibition` ortamında ve açık konfigürasyonla (`PredictionRuns__EnableHistoricalDemo=true`) izin verilen pasif prototip modeli (`1.0.0-prototype`) çözümler.
3. Tarihsel kohort veritabanından okunur, 6 zorunlu özellik hazırlanır ve en fazla `1000` kayıtlık sıralı batch'ler halinde FastAPI `POST /v1/predict` endpoint'ine gönderilir.
4. .NET API her batch yanıtındaki `model_version` ve `artifact_sha256` değerlerini veritabanındaki `ModelVersion` kaydıyla doğrular.
5. Tüm batch'ler hatasız tamamlandığında tahminler `numeric(9,6)` hassasiyetine yuvarlanır, deterministik olarak sıralanır ve tek atomik işlemde `churn_predictions` tablosuna yazılır. Herhangi bir hata oluşursa kısmi kayıt bırakılmaz ve `PredictionRun` güvenli bir `error_message` ile `failed` durumuna alınır.

### 3.3. İnsan Denetimli Müdahale ve Tarihsel Demo Önizlemesi

Platformda iki ayrı müdahale akışı bulunur ve bunlar kesin olarak birbirinden ayrılmıştır:

1. **Operasyonel Müdahale Akışı:** Yalnızca tamamlanmış **operasyonel** (`historical_demo` olmayan ve `validated` modelle üretilmiş) tahmin çalıştırmaları için `POST .../recommendations/generate` ile Top-K (`%5`, `%10`, `%15`, `%20`) önerileri üretilir ve veritabanına yazılır. Açıklanabilir kural motoru her abonelik için 5 öneri tipinden birini (`executive_outreach`, `csm_check_in`, `onboarding_check_in`, `plan_value_review`, `retention_review`) belirler. Ekip üyeleri öneriyi aktif tenant üyelerinden birine atar, durumunu günceller (`pending` → `in_progress` → `completed` / `dismissed`), temas olaylarını (`contacted`, `offer_sent`) append-only `intervention_events` tablosuna kaydeder ve gözlem penceresi sonunda `POST .../outcome` ile gerçek sonucu işler.
2. **Tarihsel Prototip Demo Önizlemesi:** Tamamlanmış `historical_demo` çalıştırmaları için `GET .../recommendations/preview?capacityPct=5|10|15|20` ucu `Tarihsel Prototip Top-K Müdahale Önerisi Önizlemesi` görünümünü üretir. Yanıt `IsPreviewOnly`, `IsDemo` ve `IsReadOnlyPreview` bayraklarıyla işaretlenir; tamamen salt okunurdur, veritabanına `intervention_recommendations` veya `intervention_events` kaydı yazmaz ve atama, durum geçişi, iletişim kaydı veya sonuç kaydına izin vermez.

## 4. Dağıtım Topolojisi ve Ortam Ayrımı

- **Production (`ci-churn-showcase-2026` / `ci-api`):** Canlı platform altyapısını, çok kiracılı izolasyonu ve güvenli uygulama akışlarını gösterir. Public registration, parola sıfırlama e-postası (`Email__Enabled=false`) ve `historical_demo` kapalıdır; prototip model `validated` olmadığı için operasyonel tahmin çalıştırması beklenen biçimde engellenir.
- **Exhibition (`ci-churn-exhibition` / `ci-api-exhibition`, Neon `exhibition` branch):** Sergi/canlı demo ortamıdır (`ASPNETCORE_ENVIRONMENT=Exhibition`, `PredictionRuns__EnableHistoricalDemo=true`). Public registration açıktır, parola sıfırlama kapalıdır; ziyaretçiler kendi workspace'lerini açıp sentetik CSV verisiyle pasif `1.0.0-prototype` modeli üzerinden `historical_demo` ve salt okunur Top-K önizlemesi çalıştırabilir.
- **Docker Compose (`compose.yaml`):** Yerel ortamda `ml-inference` (dahili ağ, port `8000`), `api` (`127.0.0.1:8080`) ve `frontend` (`127.0.0.1:${FRONTEND_PORT:-3000}:3000`, `frontend/Dockerfile`) servislerini dış PostgreSQL / Neon sunucusu (`ConnectionStrings__DefaultConnection`) ile birlikte ayağa kaldırır.
- **Yerel Geliştirme Alternatifi:** Next.js uygulaması istenirse yerel hot-reload için `cd frontend && npm run dev` (port `3000`) ile de bağımsız çalıştırılabilir.

Ayrıntılar için bkz. [`security-and-tenancy.md`](security-and-tenancy.md), [`database-design.md`](database-design.md), [`../operations/runtime-and-docker-deployment.md`](../operations/runtime-and-docker-deployment.md) ve [`../operations/exhibition-deployment-guide.md`](../operations/exhibition-deployment-guide.md).
