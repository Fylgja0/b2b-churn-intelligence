# Backend API Referansı

Bu belge, .NET 10 Backend API (`backend/src/ChurnIntelligence.Api`) üzerindeki tüm REST endpoint'leri, yetkilendirme politikalarını, `X-Tenant-Id` gereksinimlerini, sayfalama/filtreleme/sıralama kurallarını ve standart yanıt kodlarını tek merkezde toplar.

## 1. Backend API ve Frontend BFF Ayrımı

- **Backend API (`.NET 10`, varsayılan `http://127.0.0.1:8080`):** Kimlik doğrulama, veritabanı tabanlı tenant üyeliği/rol yetkilendirmesi ve tüm iş kurallarının nihai otoritesidir. Doğrudan `Authorization: Bearer <jwt>` ve kiracı kapsamlı uçlarda `X-Tenant-Id: <tenant_guid>` başlıklarını bekler.
- **Frontend BFF (`Next.js Route Handlers`, `/api/*`, varsayılan `http://localhost:3000`):** Tarayıcı ile .NET API arasındaki sunucu taraflı proxy ve güvenlik sınırıdır. Tarayıcıdan `HttpOnly` çerezler (`ci_access_token`, `ci_refresh_token`, `ci_refresh_idempotency_key`, `ci_active_tenant`) ve durum değiştiren isteklerde `Origin` (CSRF) başlığı alır; backend çağrılarını sunucu tarafında yapar ve access/refresh belirteçlerini tarayıcıya açmaz.

Bu referans yalnızca **.NET Backend API** sözleşmesini belgeler.

## 2. Ortak Kurallar

- **OpenAPI:** `GET /openapi/v1.json` yalnızca `OpenApi:Enabled` etkinse map edilir (`OpenApiOptions.IsEnabled(app.Environment.IsDevelopment())`). `OpenApi__Enabled` ayarlanmadığında yalnızca `Development` ortamında açıktır (`app.MapOpenApi().AllowAnonymous()`); `Exhibition` ve `Production` ortamlarında varsayılan olarak map edilmez (`404 Not Found`).
- **Yetkilendirme Politikaları:**
  - `TenantRead`: `owner`, `admin`, `analyst`, `viewer`
  - `TenantWrite`: `owner`, `admin`, `analyst`
  - `TenantManageMembers`: `owner`, `admin`
  - `TenantOwner`: `owner`
- **Ortak Hata Kodları (`[RequireTenant]` uçlarında):**
  - `401 Unauthorized`: Eksik, geçersiz veya oturumu iptal edilmiş/süresi dolmuş JWT.
  - `400 Bad Request`: Eksik, birden fazla veya geçersiz GUID `X-Tenant-Id` başlığı ya da geçersiz query/body parametresi.
  - `403 Forbidden`: Kullanıcının aktif tenant rolü ilgili policy veya iş kuralı için yetersiz.
  - `404 Not Found`: Aktif tenant/üyelik bulunamadı veya istenen kaynak aktif tenant kapsamında mevcut değil.
- **Sayfalama Varsayılanları:** Sayfalı liste endpoint'leri `page` (varsayılan `1`, `>= 1`) ve `pageSize` (varsayılan `20`, `1..100`) kabul eder ve `PagedResult<T>` (`items`, `page`, `pageSize`, `totalCount`, `totalPages`) döner.

---

## 3. Health Endpoint'leri

| Method | Route | Policy | `X-Tenant-Id` | Amaç | Başarı | Hata |
| --- | --- | --- | --- | --- | --- | --- |
| `GET` | `/health/live` | `[AllowAnonymous]` | Hayır | Süreç canlılık kontrolü (dış bağımlılık çağırmaz) | `200` | — |
| `GET` | `/health/ready` | `[AllowAnonymous]` | Hayır | PostgreSQL ve ML inference hazırlık kontrolü | `200` | `503` |

---

## 4. Kimlik Doğrulama ve Oturum Yönetimi (`AuthController`)

`AuthController` iki ayrı sabit pencereli hız sınırlama (*rate limiting*) politikası kullanır:
- **`auth` politikası** (`AuthSecurity:PermitLimit` / `WindowSeconds`, varsayılan `60/60s`): `register`, `login`, `forgot-password`, `reset-password`.
- **`auth-refresh` politikası** (`AuthSecurity:RefreshPermitLimit` / `RefreshWindowSeconds`, varsayılan `60/60s`, ayrı IP kotası): `refresh`, `activity`, `logout`, `logout-all`.

| Method | Route | Policy | Rate Limit | `X-Tenant-Id` | İstek Parametreleri / Body / Başlıklar | Başarı | Hata |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `GET` | `/api/auth/config` | `[AllowAnonymous]` | Yok | Hayır | — (`publicRegistrationEnabled`, `passwordResetEnabled`) | `200` (`AuthConfigResponse`) | — |
| `POST` | `/api/auth/register` | `[AllowAnonymous]` | `auth` | Hayır | Body: `email`, `password` (en az 12 karakter) | `201` (`AuthResponse`) | `400`, `403` (kapalı kayıt), `409`, `429` |
| `POST` | `/api/auth/login` | `[AllowAnonymous]` | `auth` | Hayır | Body: `email`, `password` | `200` (`AuthResponse`) | `400`, `401`, `429` |
| `POST` | `/api/auth/forgot-password` | `[AllowAnonymous]` | `auth` | Hayır | Body: `email` (`Email__Enabled=false` iken `503`) | `200` (`ForgotPasswordResponse`) | `400`, `429`, `503` |
| `POST` | `/api/auth/reset-password` | `[AllowAnonymous]` | `auth` | Hayır | Body: `email`, `token`, `newPassword` (en az 12 karakter; başarılıysa tüm oturumları iptal eder) | `200` (`ResetPasswordResponse`) | `400`, `429`, `503` |
| `POST` | `/api/auth/refresh` | `[AllowAnonymous]` | `auth-refresh` | Hayır | Body: `refreshToken`, `idempotencyKey?`; Opsiyonel başlık: `X-Idempotency-Key` (rotasyon + 15 sn idempotency + reuse detection) | `200` (`AuthResponse`) | `400`, `401`, `429` |
| `POST` | `/api/auth/activity` | `[Authorize]` | `auth-refresh` | Hayır | Bearer JWT (`sub`, `sid`); `last_activity_at` ve `idleExpiresAt` günceller | `200` (`SessionActivityResponse`) | `401`, `429` |
| `POST` | `/api/auth/logout` | `[AllowAnonymous]` | `auth-refresh` | Hayır | Opsiyonel Body: `{ refreshToken? }` ve/veya Bearer JWT (`sub`, `sid`); mevcut oturumu iptal eder | `204` | `429` |
| `POST` | `/api/auth/logout-all` | `[Authorize]` | `auth-refresh` | Hayır | Bearer JWT (`sub`); kullanıcının tüm aktif oturumlarını iptal eder | `204` | `401`, `429` |
| `GET` | `/api/auth/me` | `[Authorize]` | Yok | Hayır | Bearer JWT (`sub`, `sid`) | `200` (`AuthUserResponse`) | `401` |

- `AuthResponse` alanları: `accessToken` (15 dk JWT, `sid` claim'li), `tokenType` (`"Bearer"`), `expiresAt`, `user`, `refreshToken` (256-bit opaque), `sessionId`, `idleExpiresAt` (2 saat), `absoluteExpiresAt` (12 saat).
- **E-posta ve Parola Sıfırlama Notu:** Parola sıfırlama uçları (`forgot-password`, `reset-password`) Resend HTTPS API üzerinden uygulanmıştır; ancak `Email__Enabled=false` olan mevcut Production ve Exhibition ortamlarında kapalıdır (`503 Service Unavailable`). E-posta doğrulama (*email confirmation*) uç noktası bulunmamaktadır.

---

## 5. Workspace ve Tenant Bağlamı (`TenantsController`, `TenancyController`)

| Method | Route | Policy | `X-Tenant-Id` | İstek Parametreleri / Body | Başarı | Hata |
| --- | --- | --- | --- | --- | --- | --- |
| `POST` | `/api/tenants` | `[Authorize]` | Hayır | Body: `name`, `slug` (oluşturan kullanıcı `owner` olur) | `201` (`CreateTenantResponse`) | `400`, `401`, `409` |
| `GET` | `/api/tenants` | `[Authorize]` | Hayır | Kullanıcının aktif üyeliğe sahip olduğu workspace listesi | `200` (`TenantSummaryResponse[]`) | `401` |
| `GET` | `/api/tenancy/context` | `TenantRead` | Evet | Aktif tenant kimliği (`tenantId`) ve DB'den çözülen rol (`role`) | `200` (`TenantContextResponse`) | `400`, `401`, `403`, `404` |

---

## 6. Üye Yönetimi (`TenantMembersController`)

Tüm uçlar `[RequireTenant]` ve `TenantManageMembers` (`owner`, `admin`) gerektirir. Rol kısıtları (`owner` atanamaz/değiştirilemez/kaldırılamaz; `admin` yalnızca `analyst`/`viewer` yönetebilir) backend servisinde zorunlu kılınır.

| Method | Route | Policy | `X-Tenant-Id` | İstek Parametreleri / Body | Başarı | Hata |
| --- | --- | --- | --- | --- | --- | --- |
| `GET` | `/api/tenancy/members` | `TenantManageMembers` | Evet | Aktif tenant üye listesi | `200` (`TenantMemberDto[]`) | `400`, `401`, `403`, `404` |
| `POST` | `/api/tenancy/members` | `TenantManageMembers` | Evet | Body: `email` (kayıtlı kullanıcı), `role` (`admin` / `analyst` / `viewer`) | `201` (`TenantMemberDto`) | `400`, `403`, `404`, `409` |
| `PATCH` | `/api/tenancy/members/{userId:guid}/role` | `TenantManageMembers` | Evet | Body: `role` | `200` (`TenantMemberDto`) | `400`, `403`, `404`, `409` |
| `DELETE` | `/api/tenancy/members/{userId:guid}` | `TenantManageMembers` | Evet | Üyeliği `disabled` durumuna alır (fiziksel silme yapmaz) | `200` (`TenantMemberDto`) | `400`, `403`, `404`, `409` |

---

## 7. Hesaplar ve Abonelikler (`AccountsController`, `SubscriptionsController`)

| Method | Route | Policy | `X-Tenant-Id` | Query / Body | Başarı | Hata |
| --- | --- | --- | --- | --- | --- | --- |
| `GET` | `/api/accounts` | `TenantRead` | Evet | Query: `page`, `pageSize`, `segment?`, `acquisitionChannel?` | `200` (`PagedResult<AccountDto>`) | `400` |
| `GET` | `/api/accounts/{id:guid}` | `TenantRead` | Evet | — | `200` (`AccountDto`) | `404` |
| `POST` | `/api/accounts` | `TenantWrite` | Evet | Body: `CreateAccountRequest` | `201` (`AccountDto`) | `400`, `409` |
| `PUT` | `/api/accounts/{id:guid}` | `TenantWrite` | Evet | Body: `UpdateAccountRequest` | `200` (`AccountDto`) | `400`, `404`, `409` |
| `DELETE` | `/api/accounts/{id:guid}` | `TenantWrite` | Evet | — | `204` | `404`, `409` |
| `GET` | `/api/subscriptions` | `TenantRead` | Evet | Query: `page`, `pageSize`, `accountId?`, `status?` | `200` (`PagedResult<SubscriptionDto>`) | `400` |
| `GET` | `/api/subscriptions/{id:guid}` | `TenantRead` | Evet | — | `200` (`SubscriptionDto`) | `404` |
| `POST` | `/api/subscriptions` | `TenantWrite` | Evet | Body: `CreateSubscriptionRequest` | `201` (`SubscriptionDto`) | `400`, `404`, `409` |
| `PUT` | `/api/subscriptions/{id:guid}` | `TenantWrite` | Evet | Body: `UpdateSubscriptionRequest` | `200` (`SubscriptionDto`) | `400`, `404`, `409` |
| `DELETE` | `/api/subscriptions/{id:guid}` | `TenantWrite` | Evet | — | `204` | `404`, `409` |

---

## 8. Model Sürüm Kataloğu (`ModelVersionsController`)

`ModelVersion` kayıtları global/paylaşılan katalogdur; HTTP API ve Next.js BFF (`/api/model-versions`, `/api/model-versions/[id]`) üzerinden yalnızca salt okunur olarak sunulur (kayıt ve promotion yalnızca CLI araçlarıyla yapılır).

| Method | Route | Policy | `X-Tenant-Id` | Query | Başarı | Hata |
| --- | --- | --- | --- | --- | --- | --- |
| `GET` | `/api/model-versions` | `TenantRead` | Evet | `page`, `pageSize`, `modelName?`, `configurationKey?`, `isActive?` | `200` (`PagedResult<ModelVersionDto>`) | `400` |
| `GET` | `/api/model-versions/{id:guid}` | `TenantRead` | Evet | — | `200` (`ModelVersionDto`) | `404` |

- Güvenlik ve kapsülleme politikası gereği `artifactLocation`, `artifactSha256`, `featureSchema` ve `modelParameters` alanları API yanıtlarında dışa açılmaz.
- `validationStatus == "validated"` yönetişim durumu sistem içi terfi uygunluğunu gösterir; bağımsız zamansal doğrulama veya üretim kabulü anlamına gelmez.

---

## 9. Tahmin Çalıştırmaları (`PredictionRunsController`)

| Method | Route | Policy | `X-Tenant-Id` | Amaç ve Parametreler | Başarı | Hata |
| --- | --- | --- | --- | --- | --- | --- |
| `GET` | `/api/prediction-runs` | `TenantRead` | Evet | Query: `page`, `pageSize`, `status?`, `runType?`, `modelVersionId?` | `200` (`PagedResult<PredictionRunDto>`) | `400` |
| `GET` | `/api/prediction-runs/{id:guid}` | `TenantRead` | Evet | Çalıştırma detayı (`errorMessage` dahil) | `200` (`PredictionRunDto`) | `404` |
| `GET` | `/api/prediction-runs/historical-cohort/preview` | `TenantRead` | Evet | Aktif ve `validated` model için tarihsel kohort özeti | `200` (`HistoricalCohortSummaryDto`) | `404`, `409` |
| `GET` | `/api/prediction-runs/historical-demo/preview` | `TenantRead` | Evet | Tarihsel prototip demo kohort özeti (`Development` veya `Exhibition` + `PredictionRuns__EnableHistoricalDemo=true`) | `200` (`HistoricalCohortSummaryDto`) | `404`, `409` |
| `POST` | `/api/prediction-runs/historical-simulation` | `TenantWrite` | Evet | Aktif `validated` modelle batch skorlama + atomik kayıt (`completed` veya `failed`) | `201` (`PredictionRunDto`) | `401`, `404`, `409` |
| `POST` | `/api/prediction-runs/historical-demo` | `TenantWrite` | Evet | Prototip demo çalıştırması (`Development` veya `Exhibition` + `PredictionRuns__EnableHistoricalDemo=true` gerektirir) | `201` (`PredictionRunDto`) | `401`, `404`, `409` |

---

## 10. Churn Tahmin Sonuçları (`ChurnPredictionsController`)

| Method | Route | Policy | `X-Tenant-Id` | Query Parametreleri | Başarı | Hata |
| --- | --- | --- | --- | --- | --- | --- |
| `GET` | `/api/prediction-runs/{predictionRunId:guid}/predictions` | `TenantRead` | Evet | `page`, `pageSize`, `search?`, `minProbability?`, `maxProbability?`, `sortBy?`, `sortDirection?` | `200` (`PagedResult<ChurnPredictionDto>`) | `400`, `404` |
| `GET` | `/api/prediction-runs/{predictionRunId:guid}/predictions/{predictionId:guid}` | `TenantRead` | Evet | Tekil tahmin detayı (`inputFeatures` dahil) | `200` (`ChurnPredictionDto`) | `404` |

### Filtreleme ve Sıralama Kuralları

- **Arama (`search`):** Hesap ve abonelik alanlarında büyük/küçük harf duyarsız anahtar kelime araması uygular.
- **Olasılık Aralığı (`minProbability`, `maxProbability`):** `[0, 1]` aralığında olmalıdır; `minProbability > maxProbability` ise `400 Bad Request` döner.
- **Sıralama (`sortBy`, `sortDirection`):**
  - İzin verilen `sortBy` değerleri: `rank`, `churnProbability`, `mrr`, `scoredAt` (varsayılan `rank`).
  - `sortDirection`: `asc` veya `desc`.
  - Filtreleme ve sıralama **sayfalamadan önce** uygulanır; deterministik tie-breaker (`rank_position`, `id`) ile sıralama kararlılığı korunur ve `totalCount` filtrelenmiş toplamı yansıtır.

---

## 11. Müdahale Önerileri ve Olayları (`InterventionRecommendationsController`)

Tüm yazma işlemleri `historical_demo` ve doğrulanmamış model çalıştırmalarında `409 Conflict` (`NonOperationalPredictionRun`) ile reddedilir. Durum ve atama güncellemeleri `concurrency_version` optimistic concurrency kullanır. Tamamlanmış `historical_demo` çalıştırmaları için salt okunur Top-K önizleme ucu (`.../recommendations/preview`) veritabanına hiçbir `intervention_recommendations` veya `intervention_events` kaydı yazmaz.

| Method | Route | Policy | `X-Tenant-Id` | Query / Body | Başarı | Hata |
| --- | --- | --- | --- | --- | --- | --- |
| `GET` | `/api/prediction-runs/{predictionRunId:guid}/recommendations/preview` | `TenantRead` | Evet | Query: `capacityPct` (`5`, `10`, `15`, `20`; varsayılan `10`). Tamamlanmış `historical_demo` çalıştırması için salt okunur Top-K önizlemesi üretir (`IsPreviewOnly`, `IsDemo`, `IsReadOnlyPreview`); veritabanına yazmaz | `200` (`DemoRecommendationPreviewDto`) | `400`, `404`, `409` |
| `GET` | `/api/prediction-runs/{predictionRunId:guid}/recommendations` | `TenantRead` | Evet | Query: `page`, `pageSize`, `status?` | `200` (`PagedResult<InterventionRecommendationDto>`) | `400`, `404` |
| `GET` | `/api/prediction-runs/{predictionRunId:guid}/recommendations/{recommendationId:guid}` | `TenantRead` | Evet | — | `200` (`InterventionRecommendationDto`) | `404` |
| `POST` | `/api/prediction-runs/{predictionRunId:guid}/recommendations/generate` | `TenantWrite` | Evet | Body: `capacityPct` (`5`, `10`, `15`, `20`); idempotent; açıklanabilir 5 tipli kural motoru | `201` / `200` (`GenerateTopKRecommendationsResponseDto`) | `400`, `401`, `404`, `409` |
| `PATCH` | `/api/prediction-runs/{predictionRunId:guid}/recommendations/{recommendationId:guid}/assignee` | `TenantWrite` | Evet | Body: `assignedToUserId?` (aktif tenant üyesi veya `null`) | `200` (`InterventionRecommendationDto`) | `400`, `401`, `404`, `409` |
| `PATCH` | `/api/prediction-runs/{predictionRunId:guid}/recommendations/{recommendationId:guid}/status` | `TenantWrite` | Evet | Body: `status` (`in_progress`, `completed`, `dismissed`), `notes?` | `200` (`InterventionRecommendationDto`) | `400`, `401`, `404`, `409` |
| `GET` | `/api/prediction-runs/{predictionRunId:guid}/recommendations/{recommendationId:guid}/events` | `TenantRead` | Evet | Query: `page`, `pageSize` (kronolojik append-only geçmiş) | `200` (`PagedResult<InterventionEventDto>`) | `400`, `404` |
| `POST` | `/api/prediction-runs/{predictionRunId:guid}/recommendations/{recommendationId:guid}/events` | `TenantWrite` | Evet | Body: `eventType` (`contacted`, `offer_sent`), `channel`, `notes?`, `eventPayload?` | `201` (`InterventionEventDto`) | `400`, `401`, `404`, `409` |

---

## 12. Tahmin Sonuçları (`PredictionOutcomesController`)

| Method | Route | Policy | `X-Tenant-Id` | Body | Başarı | Hata |
| --- | --- | --- | --- | --- | --- | --- |
| `GET` | `/api/prediction-runs/{predictionRunId:guid}/predictions/{predictionId:guid}/outcome` | `TenantRead` | Evet | — | `200` (`PredictionOutcomeDto`) | `404` |
| `POST` | `/api/prediction-runs/{predictionRunId:guid}/predictions/{predictionId:guid}/outcome` | `TenantWrite` | Evet | Body: `observedChurn`, `outcomeDate?`, `outcomeSource` (boş olmayan metin, en fazla 64 karakter; örn. `manual_review`, `subscription_status_sync`, `historical_backfill`) | `201` (`PredictionOutcomeDto`) | `400`, `404`, `409` |

`POST .../outcome` gözlem penceresi (`observation_date` + hedef ufuk) kurallarını denetler; `historical_demo` veya doğrulanmamış model çalıştırmalarında `409 Conflict` döner. Ayrıntılar için bkz. [`../operations/prediction-outcome-management.md`](../operations/prediction-outcome-management.md).

---

## 13. Kiracı Veri İçe Aktarma (`DataImportsController`)

Kiracı kapsamlı `Account` ve `Subscription` CSV dosyalarını `multipart/form-data` ile doğrulama (`preview`) ve atomik olarak içe aktarma (`apply`) uçlarıdır. `ModelVersion` aktarımı bu iş akışının dışındadır.

| Method | Route | Policy | `X-Tenant-Id` | Form Alanları (`multipart/form-data`) | Başarı | Hata |
| --- | --- | --- | --- | --- | --- | --- |
| `POST` | `/api/data-imports/preview` | `TenantWrite` | Evet | `plansFile`, `accountsFile`, `subscriptionsFile` (`.csv`, toplam multipart istek maks. 10 MiB, dosya başına maks. 50.000 satır) | `200` (`TenantDataImportReport`, `applied: false`) | `400`, `401`, `403`, `404`, `413` |
| `POST` | `/api/data-imports/apply` | `TenantWrite` | Evet | `plansFile`, `accountsFile`, `subscriptionsFile` (`.csv`, toplam multipart istek maks. 10 MiB, dosya başına maks. 50.000 satır) | `200` (`TenantDataImportReport`, `applied: true`) | `400`, `401`, `403`, `404`, `409`, `413` |

- **Güvenlik ve İzolasyon:** İstekten `tenantId`, kullanıcı kimliği, rol veya dosya sistemi yolu kabul edilmez; aktif kiracı yalnızca `ITenantContext` üzerinden çözülür.
- **Tekrarlanabilirlik (Idempotency):** Mevcut `external_account_id` ve `external_subscription_id` kayıtları korunur, üzerine yazılmaz. Mevcut bir aboneliğin farklı bir hesaba bağlanması reddedilir (`400 Bad Request`).
- Ayrıntılı CSV şablonları, sınırlar ve yanıt örnekleri için bkz. [`../operations/tenant-data-import.md`](../operations/tenant-data-import.md).

---

## 14. Canlı Genel Bakış Özeti (`DashboardController`)

Aktif kiracı kapsamındaki özet KPI sayılarını, son 5 tahmin çalıştırmasını ve son 5 açık müdahale önerisini veritabanı düzeyinde toplulaştırma ve projeksiyonlarla döner.

| Method | Route | Policy | `X-Tenant-Id` | Başarı | Hata |
| --- | --- | --- | --- | --- | --- |
| `GET` | `/api/dashboard/summary` | `TenantRead` | Evet | `200` (`DashboardSummaryDto`) | `400`, `401`, `403`, `404` |

- **Metrik Tanımları:**
  - `totalAccounts`: Aktif kiracıdaki toplam hesap sayısı.
  - `activeSubscriptions`: `status = "active"` olan abonelik sayısı.
  - `totalPredictionRuns` / `completedPredictionRuns`: Toplam ve `status = "completed"` tahmin çalıştırması sayıları.
  - `openInterventions`: `status` değeri `pending` veya `in_progress` olan müdahale önerisi sayısı.
  - `recentPredictionRuns`: En güncel 5 tahmin çalıştırması (`modelVersion`, `modelName`, `totalScored`, `status` dahil).
  - `recentOpenInterventions`: En güncel 5 açık müdahale önerisi (`accountId`, `accountDisplayName`, `predictionRunId`, `priorityRank`, `status` dahil).
