# Güvenlik ve Çok Kiracılılık (Multi-Tenancy) Mimarisi

Bu belge, B2B Churn Intelligence platformundaki kimlik doğrulama, tenant çözümleme, rol tabanlı yetkilendirme, veritabanı izolasyonu ve Next.js BFF güvenlik sınırlarını kaynak koddan doğrulandığı şekliyle açıklar.

## 1. Kimlik Doğrulama, Oturum Yaşam Döngüsü ve Parola Sıfırlama

### 1.1. ASP.NET Core Identity ve JWT

- **Kullanıcı Modeli:** `AppUser : IdentityUser<Guid>` (`asp_net_users` tablosu).
- **Identity Politikaları (`Infrastructure/DependencyInjection.cs`):**
  - `RequireUniqueEmail = true` (veritabanında `ix_asp_net_users_normalized_email` benzersiz filtreli indeksiyle desteklenir).
  - Parola minimum uzunluğu `12` karakterdir (`RequireDigit`, `RequireLowercase`, `RequireUppercase`, `RequireNonAlphanumeric` zorunlu değildir).
  - Hesap kilitleme: `5` başarısız denemede `15` dakika kilitlenme.
- **JWT Doğrulaması (`ConfigureJwtBearerOptions.cs`, `JwtOptions.cs`):**
  - **Access JWT ömrü:** Varsayılan **15 dakika** (`Jwt:AccessTokenMinutes = 15`).
  - `MapInboundClaims = false` (standart JWT `sub`, `jti`, `email` ve `sid` claim adları korunur).
  - Issuer, Audience, Lifetime (`ClockSkew = 30s`), Expiration ve HMAC-SHA256 imza anahtarı (en az 32 byte) uygulama başlangıcında `JwtOptionsValidator` ile doğrulanır.
  - Varsayılan `FallbackPolicy` (`RequireAuthenticatedUser`) nedeniyle `[AllowAnonymous]` işaretlenmemiş her endpoint geçerli JWT gerektirir.
  - **`sid` Claim ve Oturum Doğrulaması:** `OnTokenValidated` olayında JWT içindeki `sid` claim'i `user_sessions` tablosuyla (`ISessionService.ValidateActiveSessionAsync`) doğrulanır; iptal edilmiş veya idle/absolute süresi dolmuş oturuma ait token reddedilir. Geçiş dönemine yönelik `sid` içermeyen eski JWT uyumluluğu `Session__AllowLegacyTokensWithoutSid` (varsayılan `true`) ile yapılandırılabilir; geçiş tamamlandığında `Session__AllowLegacyTokensWithoutSid=false` olarak sıkılaştırılır.

### 1.2. Sunucu Taraflı Oturum Yönetimi ve Refresh Token Rotasyonu

Oturum durumu PostgreSQL üzerindeki `user_sessions` ve `user_session_refresh_tokens` tablolarında tutulur (`SessionOptions.cs`, `SessionService.cs`). Kullanıcı oturumu **tenant'tan bağımsızdır** (`tenant_id` içermez); kullanıcı aynı oturum boyunca üyesi olduğu çalışma alanları arasında geçiş yapabilir.

- **Süre Sınırları:**
  - **Idle session timeout:** Varsayılan **120 dakika (2 saat)** (`Session:IdleTimeoutMinutes = 120`). Gerçek kullanıcı aktivitesi veya başarılı refresh `last_activity_at` değerini günceller.
  - **Absolute session lifetime:** Varsayılan **720 dakika (12 saat)** (`Session:AbsoluteLifetimeMinutes = 720`). Aktivite veya refresh ile hiçbir zaman uzatılmaz.
- **Opaque Refresh Token ve Depolama:**
  - Kriptografik olarak rastgele en az **32 byte (256 bit)** (`Session:RefreshTokenBytes = 32`, Base64Url) opaque token üretilir.
  - Veritabanında ham token saklanmaz; yalnızca küçük harf SHA-256 hex özeti (`refresh_token_hash`, `token_hash`) tutulur.
- **Rotasyon, Reuse Tespiti ve Idempotency:**
  - Her başarılı `POST /api/auth/refresh` çağrısında refresh token döndürülür (*rotation*) ve yeni bir 15 dakikalık access JWT üretilir; PostgreSQL'de `SELECT ... FOR UPDATE` satır kilidi kullanılır.
  - Eşzamanlı meşru refresh istekleri için **idempotency penceresi** varsayılan **15 saniyedir** (`Session:RotationIdempotencyWindowSeconds = 15`, aralık `1..60`). Aynı idempotency anahtarı (`idempotencyKey` gövde alanı veya `X-Idempotency-Key` başlığı) ile pencere içinde gelen tekrar isteği, sabit zamanlı özet karşılaştırması ve DataProtection ile korunan ardıl token (`protected_successor_token`) üzerinden aynı sonucu güvenli biçimde döner.
  - Pencere dışında veya farklı/eksik idempotency anahtarıyla daha önce kullanılmış herhangi bir refresh token tekrar gönderilirse **reuse detection** tetiklenir, oturumun tamamı `token_reuse_detected` gerekçesiyle anında iptal edilir ve ilişkili access token'lar da geçersiz hale gelir.
- **Oturum İptali (Revocation):**
  - `POST /api/auth/logout`: Mevcut oturumu `logout` gerekçesiyle anında iptal eder ve korunan ardıl token'ları temizler.
  - `POST /api/auth/logout-all`: Kimliği doğrulanmış kullanıcının tüm aktif oturumlarını `logout_all` gerekçesiyle iptal eder.
  - `POST /api/auth/reset-password`: Başarılı parola sıfırlama sonrası kullanıcının tüm mevcut oturumlarını `password_reset` gerekçesiyle iptal eder.

### 1.3. DataProtection Anahtar Kalıcılığı ve Sertifika Şifrelemesi

- ASP.NET Core DataProtection (`SetApplicationName("ChurnIntelligence")`) anahtar halkasını PostgreSQL üzerindeki `data_protection_keys` tablosunda kalıcı tutar (`DataProtection:PersistKeysToDatabase = true`). Bu anahtar halkası parola sıfırlama token'larını ve 15 saniyelik refresh idempotency penceresindeki `protected_successor_token` değerlerini korur.
- `DataProtection__CertificateBase64` (Base64 kodlu PKCS#12 / `.pfx`) ve `DataProtection__CertificatePassword` yapılandırıldığında key ring XML içeriği X.509/PKCS#12 sertifikasıyla şifrelenerek saklanır (`ProtectKeysWithCertificate`).
- **Sertifika Rotasyonu:** `DataProtection__PreviousCertificateBase64` ve `DataProtection__PreviousCertificatePassword` alanları üzerinden önceki sertifika ile şifrelenmiş mevcut anahtarlar çözülebilir (`UnprotectKeysWithAnyCertificate`), yeni anahtarlar ise birincil sertifika ile şifrelenir.
- **Sertifika / Parola Kaybının Etkisi:** Kullanımdaki sertifika veya parolası kaybedilirse `data_protection_keys` içindeki mevcut şifreli XML anahtarları çözülemez; bunun sonucunda aktif parola sıfırlama token'ları ve anlık refresh idempotency koruma kayıtları geçersiz kalır ve yeni bir sertifika ile anahtar halkasının yenilenmesi gerekir. Gerçek sertifika içeriği veya parolası hiçbir zaman kaynak koda veya dokümantasyona yazılmaz.

### 1.4. Parola Sıfırlama ve E-posta Politikası

- `POST /api/auth/forgot-password` ve `POST /api/auth/reset-password` uç noktaları, BFF route handler'ları ve Next.js arayüz akışları kod tabanında **uygulanmıştır**.
- E-posta gönderimi `IEmailSender` soyutlaması ve **Resend HTTPS API** (`ResendEmailSender`) üzerinden tasarlanmıştır (`Email__Enabled`, `Email__ResendApiKey`, `Email__FromAddress`, `PasswordReset__FrontendBaseUrl`).
- `Email__Enabled=false` olduğunda `DisabledEmailSender` etkindir; parola sıfırlama kullanılamaz ve backend her iki uçta `503 Service Unavailable` döner (`GET /api/auth/config` yanıtı `passwordResetEnabled: false` bildirir ve arayüzde ilgili bağlantılar gizlenir).
- Mevcut **Production** ve **Exhibition** dağıtımlarında doğrulanmış gönderici alan adı (*verified sending domain*) ve Resend yapılandırması etkinleştirilmediği için parola sıfırlama **kapalıdır** (`Email__Enabled=false`).
- **Önemli Ayrım:** E-posta doğrulama (*email verification / confirmation*) akışı kod tabanında uygulanmamıştır; parola sıfırlama ile e-posta doğrulama birbirinden ayrıdır.

### 1.5. Auth Hız Sınırlaması ve Public Registration

- **İki Ayrı Rate Limiting Politikası (`Program.cs`, `AuthSecurityOptions`):**
  - `auth` politikası (`PermitLimit`, `WindowSeconds`, varsayılan `60/60s`): `/api/auth/register`, `/api/auth/login`, `/api/auth/forgot-password`, `/api/auth/reset-password`.
  - `auth-refresh` politikası (`RefreshPermitLimit`, `RefreshWindowSeconds`, varsayılan `60/60s`, ayrı IP kota bölümü): `/api/auth/refresh`, `/api/auth/activity`, `/api/auth/logout`, `/api/auth/logout-all`.
  - Her iki politika da limit aşımında `429 Too Many Requests` (`application/problem+json`) döner; BFF istemci IP iletimi yalnızca güvenilen `BFF_TRUSTED_CLIENT_IP_SECRET` / `X-Churn-Bff-Secret` doğrulamasıyla kabul edilir.
- **Public Registration:** `AuthSecurity:AllowPublicRegistration` açıkça `true` yapılmadıkça `Production` ortamında fail-closed (`false`) davranır ve `/api/auth/register` isteklerini `403 Forbidden` ile reddeder. `Exhibition` ve `Development` ortamlarında varsayılan olarak açıktır (`true`).

## 2. Tenant Çözümleme ve `X-Tenant-Id`

`Program.cs` içindeki middleware sırası şöyledir:
`UseHttpsRedirection` → `UseRateLimiter` → `UseAuthentication` → `TenantResolutionMiddleware` → `UseAuthorization` → `MapHealthChecks` → `MapControllers`.

`[RequireTenant]` özniteliği taşıyan tüm endpoint'lerde `TenantResolutionMiddleware` şu adımları uygular:

1. Kimliği doğrulanmış kullanıcının JWT `sub` claim'inden geçerli `Guid` kullanıcı kimliğini okur.
2. İstek başlıklarında tam olarak bir adet geçerli `Guid` biçiminde `X-Tenant-Id` başlığı bulunmasını zorunlu kılar; eksik, birden fazla veya geçersizse `400 Bad Request` döner.
3. Global query filter'ları atlayarak veritabanında ilgili `Tenant` kaydının `status = "active"` olduğunu ve kullanıcının bu tenant'ta `status = "active"` bir `TenantMember` kaydına sahip olduğunu doğrular.
4. Aktif tenant veya aktif üyelik bulunamazsa varlık sızıntısını önlemek için `404 Not Found` döner.
5. Doğrulanan `TenantId` ve veritabanındaki `TenantMember.Role` bilgisi scoped `ITenantContext` üzerine yazılır.

> [!IMPORTANT]
> **Rol Kaynağı Kuralı:** Tenant rolleri (`owner`, `admin`, `analyst`, `viewer`) **JWT claim'lerinden okunmaz**. Her tenant kapsamlı istekte veritabanındaki güncel aktif `TenantMember` kaydından çözülür. Böylece rol değişiklikleri veya üyelik iptalleri mevcut JWT süresi dolmadan hemen etkili olur.

## 3. Roller ve Authorization Politikaları

`TenantRoleAuthorizationHandler`, yalnızca `ITenantContext` üzerinden çözülen doğrulanmış tenant rolünü değerlendirir:

| Policy Adı | İzin Verilen Roller | Tipik Kullanım Alanı |
| --- | --- | --- |
| `TenantRead` | `owner`, `admin`, `analyst`, `viewer` | Tenant bağlamı, hesap/abonelik/model/tahmin/öneri/olay/sonuç okuma ve salt okunur demo Top-K önizlemesi |
| `TenantWrite` | `owner`, `admin`, `analyst` | Hesap/abonelik yazma, CSV veri içe aktarma, tahmin çalıştırma, operasyonel öneri üretme/atama/durum güncelleme, olay ve sonuç kaydı |
| `TenantManageMembers` | `owner`, `admin` | Workspace üyelerini listeleme, e-posta ile mevcut kullanıcı ekleme, rol değiştirme, üyelik devre dışı bırakma |
| `TenantOwner` | `owner` | Yalnızca sahip yetkisi gerektiren işlemler |

### Üye Yönetimi İş Kuralları (`TenantMemberService`)

`TenantManageMembers` politikasına ek olarak servis katmanı şu kuralları zorunlu kılar:

- `owner`: `admin`, `analyst` ve `viewer` üyeliklerini ekleyebilir, rolünü değiştirebilir ve devre dışı bırakabilir.
- `admin`: Yalnızca `analyst` ve `viewer` üyeliklerini ekleyebilir ve yönetebilir; başka bir `admin` oluşturamaz, yükseltemez, değiştiremez veya kaldıramaz.
- Hiçbir endpoint `owner` rolü atayamaz ve hiçbir `owner` üyeliği (birden fazla aktif `owner` olsa bile) mevcut MVP üzerinden düşürülemez veya kaldırılamaz.
- Kritik üyelik kontrolleri `IsolationLevel.Serializable` işlemiyle yürütülür ve eşzamanlı çakışmalar uygun uygulama yanıtlarına çevrilir.

## 4. Veritabanı ve EF Core İzolasyonu

Platform, çok kiracılı veri izolasyonunu üç katmanda uygular:

1. **EF Core Global Query Filters (`AppDbContext`):**
   - `Tenant` varlığı `Id == CurrentTenantId`, `ITenantScopedEntity` uygulayan 8 domain varlığı (`TenantMember`, `Account`, `Subscription`, `PredictionRun`, `ChurnPrediction`, `PredictionOutcome`, `InterventionRecommendation`, `InterventionEvent`) ise `TenantId == CurrentTenantId` filtresiyle sorgulanır.
   - Paylaşılan `ModelVersion` kataloğu, ASP.NET Core Identity tabloları ve kiracı kapsamlı olmayan 3 platform altyapı tablosu (`data_protection_keys`, `user_sessions`, `user_session_refresh_tokens`) kiracı filtresi dışındadır.
2. **Composite Foreign Keys (Veritabanı Düzeyi):**
   - Kiracı kapsamlı tüm ilişkiler `(tenant_id, id)` bileşik anahtarlarıyla bağlanır (ör. `subscriptions.(tenant_id, account_id)` → `accounts.(tenant_id, id)`). Bu sayede uygulama katmanı atlatılsa dahi bir kiracıya ait kayıt başka bir kiracının varlığına referans veremez.
3. **Persistence Write Isolation (`SaveChanges` / `SaveChangesAsync`):**
   - Yeni tenant oluşturma yalnızca `BeginProvisioningScope()` ile tek bir `Tenant` ve tek bir aktif `owner` `TenantMember` kaydı eklenmesine izin verir.
   - Normal akışta `Tenant` ekleme/silme, kiracılar arası `Tenant` güncelleme, `CurrentTenantId` olmadan veya farklı `TenantId` ile `ITenantScopedEntity` yazma ve mevcut kaydın `TenantId` değerini değiştirme engellenir.
   - `InterventionEvent` kayıtlarında `Modified` ve `Deleted` işlemleri kesin olarak engellenir (*append-only* denetim izi).

## 5. Frontend BFF, HttpOnly Cookie, Oturum İzleme ve CSRF Sınırı

Tarayıcı ile .NET API arasındaki güvenlik sınırı Next.js sunucu katmanında (`frontend/src/lib/`) kurulur:

- **HttpOnly Çerezler (`lib/auth/cookies.ts`, `lib/auth/cookie-options.ts`):**
  - Tüm oturum ve bağlam çerezleri `httpOnly: true`, `sameSite: "lax"`, `path: "/"` ve `NODE_ENV === "production"` ortamında `secure: true` olarak ayarlanır:
    - `ci_access_token`: Access JWT (`expires`: backend `expiresAt`, 15 dakika).
    - `ci_refresh_token`: Opaque refresh token (`expires`: backend `absoluteExpiresAt`, 12 saat).
    - `ci_refresh_idempotency_key`: Giriş/kayıtta üretilen 32 byte rastgele idempotency anahtarı (`expires`: backend `absoluteExpiresAt`).
    - `ci_active_tenant`: Seçili aktif workspace GUID'i (oturum çerezi; giriş/kayıt ve çıkışta temizlenir).
  - Tarayıcı JavaScript'i bu belirteçlere hiçbir zaman erişemez (`localStorage` yalnızca gizli olmayan zaman damgalarını — son aktivite ve süre bitiş eşiklerini — çoklu sekme senkronizasyonu için tutar).
- **İstemci Oturum İzleme, Aktivite Senkronizasyonu ve Otomatik Yenileme:**
  - `SessionActivityMonitor`, gerçek kullanıcı etkileşimlerini (`pointerdown`, `keydown`, `scroll`, `touchstart`) dinler ve `BroadcastChannel` / `localStorage` üzerinden sekmeler arasında senkronize eder. Boşta kalan sekme için yapay heartbeat gönderilmez.
  - Aktif kullanıcıda en fazla 2 dakikada bir `POST /api/auth/activity` ile sunucu `last_activity_at` zamanı yenilenir; access token süresinin dolmasına 2 dakika kala proaktif `POST /api/auth/refresh` çağrısı `navigator.locks` ile sekmeler arası tekilleştirilerek yürütülür.
  - 2 saatlik idle veya 12 saatlik absolute sınır aşıldığında otomatik `POST /api/auth/logout` çağrılır ve kullanıcı giriş ekranına yönlendirilir.
  - SSR sayfa yüklemesinde `ci_access_token` süresi dolmuş ancak `ci_refresh_token` mevcutsa `<SessionRestoreGate />` istemci tarafında tek seferlik `/api/auth/refresh` ile oturumu geri yükler; BFF veri route'ları da (`requireBffSessionAndTenant`) süresi dolmuş access cookie durumunda şeffaf refresh uygular.
- **CSRF `Origin` Doğrulaması (`lib/auth/csrf.ts`):**
  - Durum değiştiren tüm BFF Route Handler isteklerinde (`POST`, `PUT`, `PATCH`, `DELETE`) `Origin` başlığı `APP_ORIGIN` ile birebir karşılaştırılır; eksik veya uyumsuz başlık `403 Forbidden` ile reddedilir.
- **Sunucu Taraflı Backend İstemcisi (`lib/api/backend-client.ts`):**
  - `server-only` korumalıdır; istek yollarını sabit izin listesi (allowlist) ve nil-olmayan UUID doğrulamasıyla denetler.
  - `Authorization: Bearer` ve `X-Tenant-Id` başlıklarını yalnızca sunucu tarafında çerezlerden okuyarak backend'e iletir; istemciden gelen `TenantId` değerini kaynak kabul etmez.
  - `5xx` backend hata detaylarını istemciye sızdırmadan maskeler.

## 6. Prototip / Demo Yazma Korumaları

- `POST /api/prediction-runs/historical-demo` ve `GET /api/prediction-runs/historical-demo/preview` yalnızca `Development` veya `Exhibition` ortamında **ve** `PredictionRuns__EnableHistoricalDemo=true` yapılandırmasıyla çalışır; `Production` ortamında ve varsayılan yapılandırmada kapalıdır (`404 Not Found`).
- `historical_demo` çalıştırmaları ve `validation_status != "validated"` modellerle üretilen çalıştırmalar operasyonel değildir: bu çalıştırmalar üzerinde kalıcı müdahale önerisi üretme (`POST .../recommendations/generate`), atama, durum değiştirme, olay ekleme veya `PredictionOutcome` kaydı backend tarafından `409 Conflict` (`NonOperationalPredictionRun`) ile reddedilir.
- Tamamlanmış `historical_demo` çalıştırmaları için sunulan `GET /api/prediction-runs/{predictionRunId:guid}/recommendations/preview` ucu yalnızca salt okunur Top-K önizlemesi üretir ve veritabanına hiçbir `intervention_recommendations` veya `intervention_events` kaydı yazmaz.

## 7. Bilinen Sınırlamalar

- **PostgreSQL Row-Level Security (RLS) Kullanılmamaktadır:** Mevcut uygulamada çok kiracılı izolasyon EF Core global query filter, `SaveChanges` write isolation ve veritabanı composite foreign key kısıtlarıyla sağlanır; PostgreSQL RLS politikaları tanımlı değildir.
- **E-posta Doğrulama ve Canlı Gönderim:** Parola sıfırlama uçları kodda mevcut olmakla birlikte doğrulanmış gönderici alan adı ve Resend yapılandırması sağlanana kadar mevcut Production/Exhibition ortamlarında kapalıdır; e-posta doğrulama (*email confirmation*) akışı uygulanmamıştır.
- **Backend Nihai Otoritedir:** Frontend'deki sayfa korumaları ve gizlenen butonlar yalnızca UX içindir; tüm erişim, oturum doğrulaması ve iş kuralları .NET Backend API'de zorunlu kılınır.
