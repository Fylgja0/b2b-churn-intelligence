# Güvenlik ve Çok Kiracılılık (Multi-Tenancy) Mimarisi

Bu belge, B2B Churn Intelligence platformundaki kimlik doğrulama, tenant çözümleme, rol tabanlı yetkilendirme, veritabanı izolasyonu ve Next.js BFF güvenlik sınırlarını kaynak koddan doğrulandığı şekliyle açıklar.

## 1. Kimlik Doğrulama (ASP.NET Core Identity + JWT)

- **Kullanıcı Modeli:** `AppUser : IdentityUser<Guid>` (`asp_net_users` tablosu).
- **Identity Politikaları (`Infrastructure/DependencyInjection.cs`):**
  - `RequireUniqueEmail = true` (veritabanında `ix_asp_net_users_normalized_email` benzersiz filtreli indeksiyle desteklenir).
  - Parola minimum uzunluğu `12` karakterdir (`RequireDigit`, `RequireLowercase`, `RequireUppercase`, `RequireNonAlphanumeric` zorunlu değildir).
  - Hesap kilitleme: `5` başarısız denemede `15` dakika kilitlenme.
- **JWT Doğrulaması (`ConfigureJwtBearerOptions.cs`):**
  - `MapInboundClaims = false` (standart JWT `sub` claim adı korunur).
  - Issuer, Audience, Lifetime (`ClockSkew = 30s`), Expiration ve HMAC-SHA256 imza anahtarı (en az 32 byte) uygulama başlangıcında `JwtOptionsValidator` ile doğrulanır.
  - Varsayılan `FallbackPolicy` (`RequireAuthenticatedUser`) nedeniyle `[AllowAnonymous]` işaretlenmemiş her endpoint geçerli JWT gerektirir.
- **Auth Güvenlik Sıkılaştırması (`AuthSecurityOptions`):**
  - `/api/auth/register` ve `/api/auth/login` uçları sabit pencereli IP tabanlı hız sınırlaması (`[EnableRateLimiting("auth")]`, `AuthSecurity:EnableRateLimiting`, `PermitLimit`, `WindowSeconds`) ile korunur; limit aşımında `429 Too Many Requests` döner.
  - `AuthSecurity:AllowPublicRegistration` açıkça `true` yapılmadıkça `Production` ortamında fail-closed (`false`) davranır ve `/api/auth/register` isteklerini `403 Forbidden` ile reddeder.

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
| `TenantRead` | `owner`, `admin`, `analyst`, `viewer` | Tenant bağlamı, hesap/abonelik/model/tahmin/öneri/olay/sonuç okuma |
| `TenantWrite` | `owner`, `admin`, `analyst` | Hesap/abonelik yazma, tahmin çalıştırma, öneri üretme/atama/durum güncelleme, olay ve sonuç kaydı |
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
   - Paylaşılan `ModelVersion` kataloğu ve ASP.NET Core Identity tabloları kiracı filtresi dışındadır.
2. **Composite Foreign Keys (Veritabanı Düzeyi):**
   - Kiracı kapsamlı tüm ilişkiler `(tenant_id, id)` bileşik anahtarlarıyla bağlanır (ör. `subscriptions.(tenant_id, account_id)` → `accounts.(tenant_id, id)`). Bu sayede uygulama katmanı atlatılsa dahi bir kiracıya ait kayıt başka bir kiracının varlığına referans veremez.
3. **Persistence Write Isolation (`SaveChanges` / `SaveChangesAsync`):**
   - Yeni tenant oluşturma yalnızca `BeginProvisioningScope()` ile tek bir `Tenant` ve tek bir aktif `owner` `TenantMember` kaydı eklenmesine izin verir.
   - Normal akışta `Tenant` ekleme/silme, kiracılar arası `Tenant` güncelleme, `CurrentTenantId` olmadan veya farklı `TenantId` ile `ITenantScopedEntity` yazma ve mevcut kaydın `TenantId` değerini değiştirme engellenir.
   - `InterventionEvent` kayıtlarında `Modified` ve `Deleted` işlemleri kesin olarak engellenir (*append-only* denetim izi).

## 5. Frontend BFF, HttpOnly Cookie ve CSRF Sınırı

Tarayıcı ile .NET API arasındaki güvenlik sınırı Next.js sunucu katmanında (`frontend/src/lib/`) kurulur:

- **HttpOnly Çerezler (`lib/auth/cookies.ts`):**
  - `ci_access_token` (JWT) ve `ci_active_tenant` (aktif tenant GUID) çerezleri `httpOnly: true`, `sameSite: "lax"`, `path: "/"` ve `NODE_ENV === "production"` ortamında `secure: true` olarak ayarlanır.
  - Tarayıcı JavaScript'i bu belirteçlere hiçbir zaman erişemez (`localStorage` / `sessionStorage` kullanılmaz).
- **CSRF `Origin` Doğrulaması (`lib/auth/csrf.ts`):**
  - Durum değiştiren tüm BFF Route Handler isteklerinde (`POST`, `PUT`, `PATCH`, `DELETE`) `Origin` başlığı `APP_ORIGIN` ile birebir karşılaştırılır; eksik veya uyumsuz başlık `403 Forbidden` ile reddedilir.
- **Sunucu Taraflı Backend İstemcisi (`lib/api/backend-client.ts`):**
  - `server-only` korumalıdır; istek yollarını sabit izin listesi (allowlist) ve nil-olmayan UUID doğrulamasıyla denetler.
  - `Authorization: Bearer` ve `X-Tenant-Id` başlıklarını yalnızca sunucu tarafında çerezlerden okuyarak backend'e iletir; istemciden gelen `TenantId` değerini kaynak kabul etmez.
  - `5xx` backend hata detaylarını istemciye sızdırmadan maskeler.

## 6. Prototip / Demo Yazma Korumaları

- `POST /api/prediction-runs/historical-demo` yalnızca `Development` ortamında ve `PredictionRuns__EnableHistoricalDemo=true` yapılandırmasıyla çalışır; varsayılan olarak kapalıdır.
- `historical_demo` çalıştırmaları ve `validation_status != "validated"` modellerle üretilen çalıştırmalar operasyonel değildir: bu çalıştırmalar üzerinde müdahale önerisi üretme, atama, durum değiştirme, olay ekleme veya `PredictionOutcome` kaydı backend tarafından `409 Conflict` (`NonOperationalPredictionRun`) ile reddedilir.

## 7. Bilinen Sınırlamalar

- **PostgreSQL Row-Level Security (RLS) Kullanılmamaktadır:** Mevcut uygulamada çok kiracılı izolasyon EF Core global query filter, `SaveChanges` write isolation ve veritabanı composite foreign key kısıtlarıyla sağlanır; PostgreSQL RLS politikaları tanımlı değildir.
- **JWT İptal / Refresh Token Yoktur:** Kısa ömürlü erişim belirteci (`Jwt__AccessTokenMinutes`) kullanılır; dağıtık token kara listesi veya refresh token rotasyonu MVP kapsamında değildir. Ancak tenant üyelik iptali ve rol değişiklikleri veritabanından çözüldüğü için anında geçerli olur.
- **Backend Nihai Otoritedir:** Frontend'deki sayfa korumaları ve gizlenen butonlar yalnızca UX içindir; tüm erişim ve iş kuralları .NET Backend API'de zorunlu kılınır.
