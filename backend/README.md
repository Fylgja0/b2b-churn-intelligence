# B2B Churn Intelligence — Backend (.NET 10 / ASP.NET Core)

Bu dizin, platformun çok kiracılı (**multi-tenant**) iş kurallarını, kimlik doğrulama ve yetkilendirme sınırlarını, PostgreSQL kalıcılık katmanını, ML inference orkestrasyonunu ve operasyonel CLI araçlarını barındıran .NET 10 çözümünü (`backend/ChurnIntelligence.slnx`) içerir.

## 1. Katmanlı Mimari ve Bağımlılık Yönü

Çözüm `backend/Directory.Build.props` ile `net10.0` hedefler ve `backend/Directory.Packages.props` ile merkezi NuGet paket sürüm yönetimi (*Central Package Management*) kullanır. Gerçek `.csproj` referanslarına göre bağımlılık yönü kesin biçimde içe doğrudur:

```mermaid
flowchart TD
    Api["ChurnIntelligence.Api<br/>(Web API, Controllers, Middleware)"]
    ImportCli["ChurnIntelligence.HistoricalImport<br/>(CLI Tool)"]
    GovCli["ChurnIntelligence.ModelGovernance<br/>(CLI Tool)"]
    E2ECli["ChurnIntelligence.E2EBootstrap<br/>(CLI Tool)"]
    Infra["ChurnIntelligence.Infrastructure<br/>(EF Core, Identity, JWT, Npgsql, ML HTTP Client)"]
    App["ChurnIntelligence.Application<br/>(Services, DTOs, Abstractions, Validation)"]
    Domain["ChurnIntelligence.Domain<br/>(Entities, Value Constants, ITenantScopedEntity)"]

    Api --> App
    Api --> Infra
    ImportCli --> App
    ImportCli --> Infra
    GovCli --> App
    GovCli --> Infra
    E2ECli --> App
    E2ECli --> Infra
    Infra --> App
    Infra --> Domain
    App --> Domain
```

| Proje | Sorumluluk | Referanslar |
| --- | --- | --- |
| `ChurnIntelligence.Domain` | Domain varlıkları (`Tenant`, `TenantMember`, `Account`, `Subscription`, `ModelVersion`, `PredictionRun`, `ChurnPrediction`, `PredictionOutcome`, `InterventionRecommendation`, `InterventionEvent`), oturum varlıkları (`UserSession`, `UserSessionRefreshToken`), açıklanabilir 5 tipli müdahale kural motoru (`InterventionRecommendationRuleEngine`), `ITenantScopedEntity` ve alan sabitleri | Proje ve NuGet bağımlılığı yok |
| `ChurnIntelligence.Application` | İş servisleri, soyutlamalar (`IChurnInferenceClient`, `ITenantContext`, `ISessionService`, `IEmailSender` vb.), DTO'lar, doğrulama kuralları, Top-K öneri yaşam döngüsü, salt okunur demo önizleme ve üyelik yönetimi mantığı | Yalnızca `Domain` |
| `ChurnIntelligence.Infrastructure` | `AppDbContext` (`IDataProtectionKeyContext`), Fluent API konfigürasyonları, 8 EF Core migration'ı, ASP.NET Core Identity (`AppUser`), JWT Bearer + `sid` oturum doğrulaması, `SessionService`, DataProtection key ring/sertifika yapılandırması, `ResendEmailSender` / `DisabledEmailSender`, `ChurnInferenceHttpClient`, readiness health check'leri | `Domain`, `Application` |
| `ChurnIntelligence.Api` | `Program.cs`, 13 REST Controller, `TenantResolutionMiddleware` (`ChurnIntelligence.Api.Tenancy`), `TenantRoleAuthorizationHandler` (`ChurnIntelligence.Api.Authorization`), `OpenApiOptions` koşullu OpenAPI eşlemesi ve `/health/live`, `/health/ready` endpoint'leri | `Application`, `Infrastructure` |
| `ChurnIntelligence.HistoricalImport` | Tarihsel hesap/abonelik CSV'lerini ve pasif `ModelVersion` metadata'sını veritabanına aktaran CLI | `Application`, `Infrastructure` |
| `ChurnIntelligence.ModelGovernance` | Yalnızca `validated` durumundaki bir `ModelVersion` kaydını tek aktif model olarak promote eden CLI (`promote`) | `Application`, `Infrastructure` |
| `ChurnIntelligence.E2EBootstrap` | İzole E2E ortamında (`compose.e2e.yaml`) EF Core migration uygulayan ve E2E modelini kaydedip aktive eden CLI | `Application`, `Infrastructure` |
| `ChurnIntelligence.Tests` | xUnit birim, `WebApplicationFactory` API ve Testcontainers PostgreSQL entegrasyon testleri | `Api`, `Application`, `Infrastructure`, `HistoricalImport`, `ModelGovernance`, `E2EBootstrap` |

---

## 2. API Endpoint Grupları

Tüm 13 controller'ın tam sözleşmesi, query/body parametreleri ve yanıt kodları [`docs/api/README.md`](../docs/api/README.md) içinde belgelenmiştir:

- **Kimlik Doğrulama ve Oturum (`AuthController`):** `GET /api/auth/config`, `POST /api/auth/register`, `POST /api/auth/login`, `POST /api/auth/forgot-password`, `POST /api/auth/reset-password`, `POST /api/auth/refresh`, `POST /api/auth/activity`, `POST /api/auth/logout`, `POST /api/auth/logout-all`, `GET /api/auth/me`
- **Workspace / Tenant (`TenantsController`, `TenancyController`):** `/api/tenants`, `/api/tenancy/context`
- **Genel Bakış (`DashboardController`):** `/api/dashboard/summary`
- **Üye Yönetimi (`TenantMembersController`):** `/api/tenancy/members` (listeleme, mevcut kullanıcıyı e-posta ile ekleme, rol güncelleme, devre dışı bırakma)
- **Kiracı Verisi (`AccountsController`, `SubscriptionsController`, `DataImportsController`):** `/api/accounts`, `/api/subscriptions`, `/api/data-imports/preview`, `/api/data-imports/apply`
- **Model Kataloğu (`ModelVersionsController`):** `/api/model-versions`
- **Tahmin Çalıştırmaları (`PredictionRunsController`):** `/api/prediction-runs`, `historical-cohort/preview`, `historical-demo/preview`, `historical-simulation`, `historical-demo` (`Development` veya `Exhibition` + `PredictionRuns__EnableHistoricalDemo=true`)
- **Churn Sonuçları (`ChurnPredictionsController`):** `/api/prediction-runs/{predictionRunId}/predictions` (arama, olasılık filtresi, sıralama ve sayfalama)
- **Tahmin Sonuçları (`PredictionOutcomesController`):** `/api/prediction-runs/{predictionRunId}/predictions/{predictionId}/outcome`
- **Müdahale Karar İş Akışı (`InterventionRecommendationsController`):** Açıklanabilir 5 tipli (`executive_outreach`, `csm_check_in`, `onboarding_check_in`, `plan_value_review`, `retention_review`) operasyonel Top-K öneri üretme, listeleme, atama, durum geçişleri, ekleme-yalnızca olay geçmişi ve tamamlanmış `historical_demo` için salt okunur Top-K önizleme (`GET .../recommendations/preview`, sıfır veritabanı yazması)

OpenAPI dokümanı (`GET /openapi/v1.json`) `OpenApiOptions.IsEnabled(app.Environment.IsDevelopment())` ile koşullu olarak map edilir; `OpenApi__Enabled` açıkça verilmedikçe yalnızca `Development` ortamında açıktır (`Exhibition` ve `Production`'da map edilmez ve `404` döner).

---

## 3. Kimlik Doğrulama, Oturum Yaşam Döngüsü, DataProtection ve Yetkilendirme

- **ASP.NET Core Identity + JWT Bearer (`sid` Doğrulamalı):** `AppUser : IdentityUser<Guid>` benzersiz e-posta zorunluluğu, minimum 12 karakterli parola ve hesap kilitleme (5 başarısız deneme / 15 dakika) ile yapılandırılır. Access JWT ömrü varsayılan **15 dakika** (`Jwt:AccessTokenMinutes = 15`), `MapInboundClaims = false`, HMAC-SHA256 (en az 32 byte anahtar) ve 30 saniyelik saat kayması toleransı kullanır. `OnTokenValidated` olayında `sid` claim'i `user_sessions` kaydıyla doğrulanır (`Session__AllowLegacyTokensWithoutSid` geçiş sonrası `false`). Varsayılan `FallbackPolicy` kimlik doğrulanmış kullanıcı gerektirir.
- **Sunucu Taraflı Oturum ve Refresh Token Rotasyonu (`SessionService`, `SessionOptions`):**
  - Oturumlar tenant'tan bağımsız olarak PostgreSQL `user_sessions` ve `user_session_refresh_tokens` tablolarında saklanır.
  - **Idle timeout:** 120 dakika (2 saat); **Absolute lifetime:** 720 dakika (12 saat, aktivite veya refresh ile uzatılmaz).
  - **Opaque Refresh Token:** En az 32 byte (256 bit) kriptografik rastgele değer; yalnızca SHA-256 hex özeti saklanır. Rotasyon sırasında PostgreSQL `FOR UPDATE` kilidi, eşzamanlı meşru istekler için 15 saniyelik idempotency penceresi ve tam zincir **reuse detection** uygulanır.
  - `logout`, `logout-all` ve başarılı `reset-password` ilgili oturumları anında iptal eder.
- **DataProtection ve Parola Sıfırlama:**
  - DataProtection anahtar halkası `data_protection_keys` tablosunda kalıcı tutulur; `DataProtection__CertificateBase64` / `CertificatePassword` ile X.509/PKCS#12 şifreleme ve `PreviousCertificateBase64` ile rotasyon desteklenir.
  - Parola sıfırlama (`forgot-password` / `reset-password`) `IEmailSender` ve Resend HTTPS API üzerinden tasarlanmıştır; `Email__Enabled=false` iken `503 Service Unavailable` döner (mevcut Production ve Exhibition ortamlarında kapalıdır). E-posta doğrulama uç noktası bulunmaz.
- **Auth Güvenlik Sıkılaştırması (`AuthSecurityOptions`):**
  - İki ayrı sabit pencereli hız sınırlama politikası uygulanır: `auth` (`register`, `login`, `forgot-password`, `reset-password`) ve `auth-refresh` (`refresh`, `activity`, `logout`, `logout-all`); limit aşımında `429 Too Many Requests` döner.
  - `AuthSecurity:AllowPublicRegistration` ayarlanmadığında `Production` ortamında fail-closed (`false`) davranır ve `/api/auth/register` isteğini `403 Forbidden` ile reddeder.
- **Tenant Çözümleme (`TenantResolutionMiddleware`):** `[RequireTenant]` ile işaretli tüm endpoint'lerde JWT `sub` claim'i ve tek bir geçerli GUID `X-Tenant-Id` başlığı aranır (`400` eksik/geçersiz başlık). Middleware, query filter'ları atlayarak veritabanında aktif `Tenant` ve aktif `TenantMember` kaydını doğrular; erişim yoksa `404` döner. **Tenant rolleri hiçbir zaman JWT claim'lerinden okunmaz.**
- **Authorization Policies (`TenantRoleAuthorizationHandler`):**
  - `TenantRead`: `owner`, `admin`, `analyst`, `viewer`
  - `TenantWrite`: `owner`, `admin`, `analyst`
  - `TenantManageMembers`: `owner`, `admin`
  - `TenantOwner`: `owner`

Ayrıntılar için bkz. [`docs/architecture/security-and-tenancy.md`](../docs/architecture/security-and-tenancy.md).

---

## 4. EF Core, PostgreSQL ve İzolasyon Katmanı

- **Şema Konvansiyonu:** `AppDbContext`, Npgsql üzerinde `UseSnakeCaseNamingConvention()` ve `ef_migrations_history` tablosunu kullanır. Şema toplam **20 uygulama tablosundan** (10 domain + 7 ASP.NET Core Identity + 3 platform altyapı: `data_protection_keys`, `user_sessions`, `user_session_refresh_tokens`) ve 8 EF Core migration'dan oluşur.
- **Global Query Filters:** `Tenant` (`Id == CurrentTenantId`) ve `ITenantScopedEntity` uygulayan 8 domain varlığı (`TenantId == CurrentTenantId`) otomatik olarak aktif tenant'a filtrelenir. `ModelVersion` (paylaşılan katalog), ASP.NET Core Identity tabloları ve 3 kiracı-dışı platform altyapı tablosu (`data_protection_keys`, `user_sessions`, `user_session_refresh_tokens`) kiracı filtresi dışındadır.
- **Persistence Write Isolation (`SaveChanges` / `SaveChangesAsync`):**
  - Yeni tenant oluşturma yalnızca `BeginProvisioningScope()` ile tek bir `Tenant` ve tek bir aktif `owner` `TenantMember` kaydı eklenmesine izin verir.
  - Normal çalışma sırasında kiracılar arası yazma, `TenantId` değiştirme ve `InterventionEvent` kayıtlarını güncelleme/silme (*append-only* kuralı) `AppDbContext` (`Infrastructure` katmanı) tarafından engellenir.
- **Migration Yönetimi (`Persistence/Migrations/`):**
  ```bash
  dotnet ef database update \
    --project backend/src/ChurnIntelligence.Infrastructure \
    --startup-project backend/src/ChurnIntelligence.Api
  ```

---

## 5. ML Inference HTTP İstemcisi

`ChurnInferenceHttpClient` (Application katmanındaki `IChurnInferenceClient` arayüzünü uygular), FastAPI servisinin `POST /v1/predict` ve `GET /health` endpoint'leriyle tipli HTTP sözleşmesi üzerinden haberleşir (`MlInference__BaseAddress`, `MlInference__TimeoutSeconds`).

- Tarihsel tahmin yürütme servisi kohortu en fazla `1000` kayıtlık sıralı batch'lere böler.
- Her yanıtta dönen `model_version` ve `artifact_sha256` değerleri, veritabanındaki ilgili `ModelVersion` metadata'sıyla karşılaştırılır.
- Tüm batch'ler doğrulanmadan kısmi sonuçlar veritabanına yazılmaz; hata durumunda `PredictionRun` güvenli bir `error_message` ile `failed` olarak işaretlenir.

---

## 6. Operasyonel CLI Araçları

- **Historical Import CLI (`tools/ChurnIntelligence.HistoricalImport`):** İşlenmiş tarihsel hesap/abonelik CSV'lerini ve pasif `ModelVersion` metadata'sını içe aktarır. Varsayılan çalışma modu **dry-run**'dır; gerçek veritabanı yazımı için `--apply` bayrağı zorunludur. Bkz. [`docs/operations/historical-data-import.md`](../docs/operations/historical-data-import.md).
- **Model Governance CLI (`tools/ChurnIntelligence.ModelGovernance`):** Yalnızca `validation_status = "validated"` olan bir `ModelVersion` kaydını `promote --version <VERSION> --confirm` komutuyla atomik biçimde tek aktif model olarak promote eder (`uq_model_versions_single_active`). Bkz. [`docs/operations/model-version-governance.md`](../docs/operations/model-version-governance.md).
- **E2E Bootstrap CLI (`tools/ChurnIntelligence.E2EBootstrap`):** Yalnızca izole E2E ortamında (`CHURN_E2E_BOOTSTRAP_ALLOWED=true`, `Host=postgres`, `Port=5432`) EF Core migration uygular ve E2E modelini kaydedip aktive eder. Bkz. [`docs/operations/e2e-and-release-readiness.md`](../docs/operations/e2e-and-release-readiness.md).

---

## 7. Derleme, Çalıştırma, Test ve Docker

```bash
# Restore ve derleme
dotnet restore backend/ChurnIntelligence.slnx
dotnet build backend/ChurnIntelligence.slnx --configuration Release --no-restore

# Yerel API çalıştırma
dotnet run --project backend/src/ChurnIntelligence.Api

# Tüm testleri çalıştırma (PostgreSQL Testcontainers için yerel Docker gereklidir)
dotnet test backend/ChurnIntelligence.slnx

# Yalnızca Docker imajı oluşturma
docker build --file backend/Dockerfile --tag churn-intelligence-api:local ./backend
```

- **Health Endpoint'leri:** `GET /health/live` (her zaman süreç canlılığı) ve `GET /health/ready` (`postgresql` ve `ml_inference` readiness kontrolleri; `200 OK` veya `503 Service Unavailable`).
- **Docker:** `backend/Dockerfile` çok aşamalı `.NET 10 SDK` → `aspnet:10.0` imajı üretir, root olmayan `$APP_UID` kullanıcısıyla çalışır ve `/health/live` üzerinde yerleşik `HEALTHCHECK` tanımlar.
