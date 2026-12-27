# ADR-0011: Güvenli Oturum Yaşam Döngüsü, Refresh Token Rotasyonu ve DataProtection Kalıcılığı

- **Durum:** Kabul Edildi (Uygulandı)
- **Tarih:** 2026-12-25

## Bağlam

İlk MVP sürümünde yalnızca kısa ömürlü stateless access JWT kullanılıyordu; sunucu taraflı oturum durumu, anında oturum iptali (*revocation*), otomatik refresh rotasyonu veya yeniden başlatmalar boyunca kalıcı DataProtection anahtar yönetimi bulunmuyordu. Çok kullanıcılı Production ve Exhibition ortamlarında uzun süreli kesintisiz kullanıcı deneyimi sunarken, çalınan veya tekrar kullanılan yenileme belirteçlerini tespit edebilen, çıkış ve parola sıfırlama anında tüm erişimi kesebilen, çoklu sekme ve çoklu replika altında tutarlı çalışan bir oturum mimarisine ihtiyaç duyulmuştur.

## Karar

- **15 Dakikalık Access JWT ve `sid` Doğrulaması:** Access token ömrü varsayılan **15 dakika** (`Jwt:AccessTokenMinutes = 15`) olarak belirlenmiştir. Üretilen her yeni JWT içine oturum kimliği (`sid`) claim'i eklenir ve `JwtBearerEvents.OnTokenValidated` içinde PostgreSQL `user_sessions` kaydıyla doğrulanır. Geçiş süreci tamamlandığında `Session__AllowLegacyTokensWithoutSid=false` ile `sid` içermeyen eski token'lar reddedilir.
- **Sunucu Taraflı Oturum Durumu ve Süre Sınırları:** Oturumlar global kullanıcı kimliğine bağlı (tenant'tan bağımsız) olarak PostgreSQL `user_sessions` tablosunda tutulur:
  - **Idle session timeout:** Varsayılan **120 dakika (2 saat)** (`Session:IdleTimeoutMinutes = 120`); yalnızca gerçek kullanıcı aktivitesi (`POST /api/auth/activity`) veya başarılı refresh ile yenilenir.
  - **Absolute session lifetime:** Varsayılan **720 dakika (12 saat)** (`Session:AbsoluteLifetimeMinutes = 720`); aktivite veya refresh ile hiçbir zaman uzatılmaz.
- **256-Bit Opaque Refresh Token, Rotasyon ve Reuse Detection:**
  - Refresh token'lar kriptografik olarak rastgele en az **32 byte (256 bit)** opaque değerlerdir (`Session:RefreshTokenBytes = 32`); veritabanında yalnızca küçük harf SHA-256 hex özeti saklanır.
  - Her başarılı `POST /api/auth/refresh` çağrısında token döndürülür (*rotation*) ve PostgreSQL'de `SELECT ... FOR UPDATE` satır kilidi uygulanır. Tüm token zinciri `user_session_refresh_tokens` tablosunda korunur.
  - Daha önce tüketilmiş bir refresh token'ın geçerli idempotency penceresi dışında veya farklı/eksik anahtarla tekrar kullanılması durumunda **reuse detection** tetiklenir ve oturumun tamamı `token_reuse_detected` gerekçesiyle anında iptal edilir.
- **15 Saniyelik Idempotent Eşzamanlı Refresh Davranışı:** Çoklu sekme veya ağ yeniden denemelerinde oluşan meşru eşzamanlı refresh isteklerinin yanlışlıkla reuse detection tetiklememesi için varsayılan **15 saniyelik** idempotency penceresi (`Session:RotationIdempotencyWindowSeconds = 15`) uygulanır. İstemci idempotency anahtarı (`ci_refresh_idempotency_key` / `X-Idempotency-Key`) sabit zamanlı özet karşılaştırmasıyla doğrulanır ve ardıl token pencere boyunca DataProtection ile şifrelenmiş (`protected_successor_token`) olarak tutulur; sonraki rotasyonda veya iptalde temizlenir.
- **HttpOnly BFF Çerezleri ve İstemci Oturum İzleme:** Next.js BFF, `ci_access_token`, `ci_refresh_token`, `ci_refresh_idempotency_key` ve `ci_active_tenant` çerezlerini `HttpOnly`, `SameSite=Lax` ve üretimde `Secure` bayraklarıyla yönetir. İstemci tarafında `SessionActivityMonitor` ve `<SessionRestoreGate />`, yapay heartbeat göndermeden gerçek kullanıcı etkileşimlerine göre aktivite senkronizasyonu, proaktif yenileme ve süre dolumunda otomatik çıkış yürütür.
- **Kapsamlı Oturum İptali (Revocation):** `POST /api/auth/logout` mevcut oturumu (`logout`), `POST /api/auth/logout-all` kullanıcının tüm oturumlarını (`logout_all`), başarılı `POST /api/auth/reset-password` ise tüm aktif oturumları (`password_reset`) anında iptal eder.
- **Ayrı Hız Sınırlama Kotası (`auth-refresh`):** Oturum yenileme, aktivite ve çıkış uçları, giriş/kayıt/parola sıfırlama kotasını (`auth`) tüketmemesi için ayrı bir `auth-refresh` rate limit politikasıyla korunur.
- **PostgreSQL DataProtection Key Persistence ve Sertifika Şifrelemesi:** ASP.NET Core DataProtection anahtar halkası `data_protection_keys` tablosunda kalıcı tutulur (`DataProtection:PersistKeysToDatabase = true`). İsteğe bağlı olarak `DataProtection__CertificateBase64` / `DataProtection__CertificatePassword` ile X.509/PKCS#12 bekleme hâlinde şifreleme ve `DataProtection__PreviousCertificateBase64` ile kesintisiz sertifika rotasyonu desteklenir.

## Gerekçe

- Kısa ömürlü access JWT + sunucu taraflı `sid` doğrulaması, logout, logout-all, reuse detection ve parola sıfırlama olaylarında erişimin anında kesilmesini sağlar.
- 256-bit opaque refresh token + tam zincir reuse detection, belirteç sızıntısı durumunda saldırganın oturumu sürdürmesini engeller.
- 15 saniyelik idempotency penceresi + PostgreSQL `FOR UPDATE` kilidi, tarayıcı çoklu sekme yarış koşullarında yanlış pozitif oturum kopmalarını önler.
- PostgreSQL tabanlı DataProtection key ring, yeniden başlatma veya çoklu API replikası senaryolarında parola sıfırlama ve idempotent refresh korumasının tutarlı çalışmasını garanti eder.
- Oturum tablolarının tenant'tan bağımsız tutulması, tek kullanıcı kimliğiyle birden fazla workspace arasında kesintisiz geçiş mimarisiyle uyumludur.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Anında oturum iptali, 2 saat idle / 12 saat absolute güvenlik sınırları, tam zincir refresh reuse detection, çoklu sekme kararlılığı ve çoklu replika uyumlu DataProtection kalıcılığı.
- **Ödünleşim:** Her korumalı API isteğinde `user_sessions` tablosuna hafif bir `AsNoTracking` doğrulama sorgusu yapılır. Sertifika şifrelemesi etkinleştirildiğinde X.509 sertifikası ve parolasının güvenli yönetimi kritik hale gelir (kaybı hâlinde mevcut key ring XML kayıtları çözülemez). Veritabanı şemasına 3 kiracı-dışı platform altyapı tablosu (`data_protection_keys`, `user_sessions`, `user_session_refresh_tokens`) eklenmiştir.

## İlgili PR ve Kaynaklar

- **PR:** PR #47 (Explainable interventions and secure session lifecycle)
- **Kod ve Migration'lar:** [`SessionOptions.cs`](../../backend/src/ChurnIntelligence.Infrastructure/Authentication/SessionOptions.cs), [`SessionService.cs`](../../backend/src/ChurnIntelligence.Infrastructure/Authentication/SessionService.cs), [`ConfigureJwtBearerOptions.cs`](../../backend/src/ChurnIntelligence.Infrastructure/Authentication/ConfigureJwtBearerOptions.cs), [`AuthController.cs`](../../backend/src/ChurnIntelligence.Api/Controllers/AuthController.cs), [`20261223192800_AddDataProtectionKeys.cs`](../../backend/src/ChurnIntelligence.Infrastructure/Persistence/Migrations/20261223192800_AddDataProtectionKeys.cs), [`20261225081906_AddUserSessions.cs`](../../backend/src/ChurnIntelligence.Infrastructure/Persistence/Migrations/20261225081906_AddUserSessions.cs)
- **Dokümantasyon:** [`ADR-0004`](ADR-0004-frontend-bff-authentication.md), [`docs/architecture/security-and-tenancy.md`](../architecture/security-and-tenancy.md), [`docs/architecture/database-design.md`](../architecture/database-design.md)
