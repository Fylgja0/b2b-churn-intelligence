# B2B Churn Intelligence — Backend (.NET 10 / ASP.NET Core)

Bu dizin, platformun çok kiracılı (**multi-tenant**) iş kurallarını, kimlik doğrulama ve yetkilendirme sınırlarını, PostgreSQL kalıcılık katmanını, ML inference orkestrasyonunu ve operasyonel CLI araçlarını barındıran .NET 10 çözümünü (`backend/ChurnIntelligence.slnx`) içerir.

## 1. Katmanlı Mimari ve Bağımlılık Yönü

Çözüm `Directory.Build.props` ile `net10.0` hedefler ve `Directory.Packages.props` ile merkezi NuGet paket sürüm yönetimi (*Central Package Management*) kullanır. Gerçek `.csproj` referanslarına göre bağımlılık yönü kesin biçimde içe doğrudur:

```mermaid
flowchart TD
    Api["ChurnIntelligence.Api<br/>(Web API, Controllers, Middleware)"]
    ImportCli["ChurnIntelligence.HistoricalImport<br/>(CLI Tool)"]
    GovCli["ChurnIntelligence.ModelGovernance<br/>(CLI Tool)"]
    Infra["ChurnIntelligence.Infrastructure<br/>(EF Core, Identity, JWT, Npgsql, ML HTTP Client)"]
    App["ChurnIntelligence.Application<br/>(Services, DTOs, Abstractions, Validation)"]
    Domain["ChurnIntelligence.Domain<br/>(Entities, Value Constants, ITenantScopedEntity)"]

    Api --> App
    Api --> Infra
    ImportCli --> App
    ImportCli --> Infra
    GovCli --> App
    GovCli --> Infra
    Infra --> App
    Infra --> Domain
    App --> Domain
```

| Proje | Sorumluluk | Referanslar |
| --- | --- | --- |
| `ChurnIntelligence.Domain` | Varlıklar (`Tenant`, `TenantMember`, `Account`, `Subscription`, `ModelVersion`, `PredictionRun`, `ChurnPrediction`, `PredictionOutcome`, `InterventionRecommendation`, `InterventionEvent`), `ITenantScopedEntity` ve alan sabitleri | Proje ve NuGet bağımlılığı yok |
| `ChurnIntelligence.Application` | İş servisleri, soyutlamalar (`IChurnInferenceClient`, `ITenantContext` vb.), DTO'lar, doğrulama kuralları, Top-K öneri ve üyelik yönetimi mantığı | Yalnızca `Domain` |
| `ChurnIntelligence.Infrastructure` | `AppDbContext`, Fluent API konfigürasyonları, EF Core migration'ları, ASP.NET Core Identity (`AppUser`), JWT Bearer yapılandırması, `ChurnInferenceHttpClient`, readiness health check'leri | `Domain`, `Application` |
| `ChurnIntelligence.Api` | `Program.cs`, 12 REST Controller, `TenantResolutionMiddleware` (`ChurnIntelligence.Api.Tenancy`), `TenantRoleAuthorizationHandler` (`ChurnIntelligence.Api.Authorization`), Development OpenAPI eşlemesi ve `/health/live`, `/health/ready` endpoint'leri | `Application`, `Infrastructure` |
| `ChurnIntelligence.HistoricalImport` | Tarihsel hesap/abonelik CSV'lerini ve pasif `ModelVersion` metadata'sını veritabanına aktaran CLI | `Application`, `Infrastructure` |
| `ChurnIntelligence.ModelGovernance` | Kayıtlı `ModelVersion` kayıtlarını listeleyen ve yalnızca `validated` modeli tek aktif model olarak promote eden CLI | `Application`, `Infrastructure` |
| `ChurnIntelligence.Tests` | xUnit birim, `WebApplicationFactory` API ve Testcontainers PostgreSQL entegrasyon testleri | `Api`, `Application`, `Infrastructure`, `HistoricalImport`, `ModelGovernance` |

---

## 2. API Endpoint Grupları

Tüm 12 controller'ın tam sözleşmesi, query/body parametreleri ve yanıt kodları [`docs/api/README.md`](../docs/api/README.md) içinde belgelenmiştir:

- **Kimlik Doğrulama (`AuthController`):** `/api/auth/register`, `/api/auth/login`, `/api/auth/me`
- **Workspace / Tenant (`TenantsController`, `TenancyController`):** `/api/tenants`, `/api/tenancy/context`
- **Üye Yönetimi (`TenantMembersController`):** `/api/tenancy/members` (listeleme, mevcut kullanıcıyı e-posta ile ekleme, rol güncelleme, devre dışı bırakma)
- **Kiracı Verisi (`AccountsController`, `SubscriptionsController`, `DataImportsController`):** `/api/accounts`, `/api/subscriptions`, `/api/data-imports/preview`, `/api/data-imports/apply`
- **Model Kataloğu (`ModelVersionsController`):** `/api/model-versions`
- **Tahmin Çalıştırmaları (`PredictionRunsController`):** `/api/prediction-runs`, `historical-cohort/preview`, `historical-demo/preview`, `historical-simulation`, `historical-demo`
- **Churn Sonuçları (`ChurnPredictionsController`):** `/api/prediction-runs/{predictionRunId}/predictions` (arama, olasılık filtresi, sıralama ve sayfalama)
- **Tahmin Sonuçları (`PredictionOutcomesController`):** `/api/prediction-runs/{predictionRunId}/predictions/{predictionId}/outcome`
- **Müdahale Karar İş Akışı (`InterventionRecommendationsController`):** Top-K öneri üretme, listeleme, atama, durum geçişleri ve ekleme-yalnızca olay geçmişi

OpenAPI dokümanı yalnızca `Development` ortamında (`app.MapOpenApi().AllowAnonymous()`) açılır.

---

## 3. Kimlik Doğrulama, Tenant Çözümleme ve Yetkilendirme

- **ASP.NET Core Identity + JWT Bearer:** `AppUser : IdentityUser<Guid>` benzersiz e-posta zorunluluğu, minimum 12 karakterli parola ve hesap kilitleme (5 başarısız deneme / 15 dakika) ile yapılandırılır. JWT doğrulaması `MapInboundClaims = false`, HMAC-SHA256 (en az 32 byte anahtar) ve 30 saniyelik saat kayması toleransı kullanır. Varsayılan `FallbackPolicy` kimlik doğrulanmış kullanıcı gerektirir.
- **Tenant Çözümleme (`TenantResolutionMiddleware`):** `[RequireTenant]` ile işaretli tüm endpoint'lerde JWT `sub` claim'i ve tek bir geçerli GUID `X-Tenant-Id` başlığı aranır (`400` eksik/geçersiz başlık). Middleware, query filter'ları atlayarak veritabanında aktif `Tenant` ve aktif `TenantMember` kaydını doğrular; erişim yoksa `404` döner. **Tenant rolleri hiçbir zaman JWT claim'lerinden okunmaz.**
- **Authorization Policies (`TenantRoleAuthorizationHandler`):**
  - `TenantRead`: `owner`, `admin`, `analyst`, `viewer`
  - `TenantWrite`: `owner`, `admin`, `analyst`
  - `TenantManageMembers`: `owner`, `admin`
  - `TenantOwner`: `owner`

Ayrıntılar için bkz. [`docs/architecture/security-and-tenancy.md`](../docs/architecture/security-and-tenancy.md).

---

## 4. EF Core, PostgreSQL ve İzolasyon Katmanı

- **Şema Konvansiyonu:** `AppDbContext`, Npgsql üzerinde `UseSnakeCaseNamingConvention()` ve `ef_migrations_history` tablosunu kullanır.
- **Global Query Filters:** `Tenant` (`Id == CurrentTenantId`) ve `ITenantScopedEntity` uygulayan 8 domain varlığı (`TenantId == CurrentTenantId`) otomatik olarak aktif tenant'a filtrelenir. `ModelVersion` (paylaşılan katalog) ve ASP.NET Core Identity tabloları kiracı filtresi dışındadır.
- **Persistence Write Isolation (`SaveChanges` / `SaveChangesAsync`):**
  - Yeni tenant oluşturma yalnızca `BeginProvisioningScope()` ile tek bir `Tenant` ve tek bir aktif `owner` `TenantMember` kaydı eklenmesine izin verir.
  - Normal çalışma sırasında kiracılar arası yazma, `TenantId` değiştirme ve `InterventionEvent` kayıtlarını güncelleme/silme (*append-only* kuralı) uygulama katmanında engellenir.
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
- **Model Governance CLI (`tools/ChurnIntelligence.ModelGovernance`):** Kayıtlı model sürümlerini listeler ve yalnızca `validation_status = "validated"` olan bir sürümü atomik biçimde tek aktif model olarak promote eder (`uq_model_versions_single_active`). Bkz. [`docs/operations/model-version-governance.md`](../docs/operations/model-version-governance.md).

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
