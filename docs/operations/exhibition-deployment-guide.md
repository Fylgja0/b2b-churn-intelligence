# Proje Sergisi (Exhibition) Dağıtım ve Operasyon Rehberi

Bu rehber, mevcut **Production (`ci-api`)** servisini ve verilerini bozmadan, internet üzerinden erişilebilir, güvenli ve çok kullanıcılı izole bir **Proje Sergisi (`Exhibition`)** ortamının kurulmasını açıklar.

> [!CAUTION]
> **Production Güvenlik Sınırı:**
> - Mevcut `ci-api` servisi `ASPNETCORE_ENVIRONMENT=Production`, `AuthSecurity__AllowPublicRegistration=false` ve `PredictionRuns__EnableHistoricalDemo=false` ayarlarıyla korunmaya devam eder.
> - `1.0.0-prototype` modeli hiçbir ortamda `validated` yapılmaz ve aktif üretime terfi ettirilmez.
> - Sergi ortamı için ayrı bir JWT imzalama anahtarı (`Jwt__SigningKey`) ve ayrı bir Neon veritabanı/branch'i kullanılır.

---

## 1. Neon `exhibition` Veritabanı İzolasyonu

Mevcut `showcase` branch'i geliştirme verilerini (kişisel kullanıcı/workspace kayıtları) içerebileceğinden doğrudan kopyalanmamalıdır.

### Adım 1.1 — `production` Branch Temizlik Kontrolü (Salt Okunur)
Önce Neon `production` branch'inde kullanıcı/tenant kaydı bulunup bulunmadığını salt okunur sorguyla kontrol edin:

```sql
SELECT
  (SELECT COUNT(*) FROM asp_net_users) AS user_count,
  (SELECT COUNT(*) FROM tenants) AS tenant_count;
```

### Adım 1.2 — Tercih Edilen Yol (`production` branch'i temiz/boş ise)
1. Neon konsolundan **`production`** branch'inden **`exhibition`** adlı yeni bir branch oluşturun.
2. EF Core migration'larını (`AddDataProtectionKeys` ve `AddUserSessions` dahil toplam **8 migration**) sıfırdan uygulayın:

```bash
ConnectionStrings__MigrationConnection="<NEON_EXHIBITION_DIRECT_CONNECTION_STRING>" \
dotnet ef database update \
  --project backend/src/ChurnIntelligence.Infrastructure/ChurnIntelligence.Infrastructure.csproj \
  --startup-project backend/src/ChurnIntelligence.Api/ChurnIntelligence.Api.csproj
```

3. Tenant veya CSV oluşturmadan **yalnızca** pasif `1.0.0-prototype` modelini (`is_active = false`, `validation_status = prototype_historical_demo_candidate`) SHA-256 doğrulamalı olarak kaydedin:

```bash
ConnectionStrings__DefaultConnection="<NEON_EXHIBITION_CONNECTION_STRING>" \
dotnet run --project backend/tools/ChurnIntelligence.HistoricalImport -- \
  --model-only \
  --apply
```

### Adım 1.3 — Alternatif İzolasyon Yolu (`production` branch'i boş değilse)
Mevcut verileri **asla silmeden veya değiştirmeden**:
- Aynı Neon projesi altında yeni, boş bir **`exhibition` veritabanı** oluşturun **veya** ayrı bir **Neon projesi** açın.
- Adım 1.2'deki `dotnet ef database update` ve `--model-only --apply` komutlarını bu temiz veritabanına uygulayın.

---

## 2. Railway `ci-api-exhibition` Servisi Kurulumu

Aynı GitHub reposundan (`backend/Dockerfile`) **`ci-api-exhibition`** adlı ayrı bir Railway servisi oluşturun ve aşağıdaki ortam değişkenlerini tanımlayın (hiçbir gizli anahtarı repoya yazmayın):

| Değişken | Değer / Açıklama |
| :--- | :--- |
| `ASPNETCORE_ENVIRONMENT` | `Exhibition` |
| `OpenApi__Enabled` | `false` (OpenAPI yalnızca `Development`'ta varsayılan olarak map edilir; `Exhibition`/`Production`'da map edilmez ve `404` döner) |
| `AuthSecurity__AllowPublicRegistration` | `true` (sergi ziyaretçileri kendi hesabını açabilir) |
| `AuthSecurity__EnableRateLimiting` | `true` |
| `AuthSecurity__PermitLimit` | `20` (isteğe bağlı, `auth` politikası pencere başına limit) |
| `AuthSecurity__WindowSeconds` | `60` |
| `Session__AllowLegacyTokensWithoutSid` | `false` (geçiş tamamlandıktan sonra tüm JWT'lerde `sid` oturum doğrulaması zorunlu) |
| `PredictionRuns__EnableHistoricalDemo` | `true` (yalnızca `Development` ve `Exhibition` ortamlarında geçerli; `Production`/`Staging`'de kod seviyesinde engelli) |
| `ConnectionStrings__DefaultConnection` | Neon `exhibition` bağlantı dizesi |
| `Jwt__Issuer` | Sergi API issuer değeri |
| `Jwt__Audience` | `churn-intelligence-api` |
| `Jwt__SigningKey` | `openssl rand -base64 48` ile üretilmiş **yeni, sergiye özel** anahtar |
| `MlInference__BaseAddress` | Mevcut ortak `ci-ml-inference` servisinin Railway özel ağ adresi (`http://<private-host>:8000`) |
| `ReverseProxy__Enabled` | `true` |
| `ReverseProxy__ForwardLimit` | `1` |
| `ReverseProxy__KnownNetworks__0` | Railway iç proxy CIDR aralığı (ör. `100.64.0.0/10`) |
| `ReverseProxy__TrustedBffSharedSecret` | `openssl rand -base64 32` ile üretilmiş Vercel↔Railway BFF paylaşımlı gizli anahtarı |
| `Email__Enabled` | `false` (verified sending domain olmadan sergi ortamında parola sıfırlama pasif) |

---

## 3. DataProtection Şifreleme, Parola Sıfırlama ve Resend HTTPS API Notları

- Railway Free planı giden (outbound) SMTP bağlantılarına izin vermediği için e-posta gönderimi **Resend HTTPS API** (`POST https://api.resend.com/emails`) üzerinden `HttpClient` ile tasarlanmıştır.
- ASP.NET Core DataProtection anahtar halkası PostgreSQL `data_protection_keys` tablosunda kalıcı saklanır; hem parola sıfırlama token'larını hem de 15 saniyelik refresh idempotency penceresindeki korunan ardıl token'ları yeniden başlatmalar ve çoklu replikalar boyunca korur.
- **Bekleme Hâlinde Anahtar Şifreleme (Opsiyonel `ProtectKeysWithCertificate`):**
  - Veritabanındaki `data_protection_keys.xml` içeriğinin uygulama katmanında da X.509/PKCS#12 sertifikasıyla şifrelenmesi için bir `.pfx` sertifikası üretilip Base64 olarak Railway Secrets üzerinden `DataProtection__CertificateBase64` ve `DataProtection__CertificatePassword` değişkenlerine tanımlanabilir.
  - **Sertifika Rotasyonu:** Yeni sertifika `DataProtection__CertificateBase64` olarak tanımlanırken önceki sertifika `DataProtection__PreviousCertificateBase64` (+ `DataProtection__PreviousCertificatePassword`) değişkenine taşınarak mevcut anahtarların kesintisiz çözülmesi (`UnprotectKeysWithAnyCertificate`) sağlanır.
  - **Sertifika Kaybının Etkisi:** Sertifika veya parolası kaybedilirse mevcut şifreli key ring XML kayıtları çözülemez; aktif parola sıfırlama token'ları ve anlık refresh idempotency kayıtları geçersiz hale gelir.
- **Verified Sending Domain Gereksinimi:** Harici kullanıcılara gerçek parola sıfırlama e-postası göndermek için Resend üzerinde doğrulanmış bir alan adı (`verified sending domain`) gerekir. Mevcut Production ve Exhibition ortamlarında `Email__Enabled=false` olduğundan parola sıfırlama uçları `503 Service Unavailable` döner.
- İleride doğrulanmış alan adı eklendiğinde kod değişikliği gerekmeden şu ortam değişkenleriyle parola sıfırlama etkinleştirilebilir:
  - `Email__Enabled=true`
  - `Email__ResendApiKey=<Resend API Key>`
  - `Email__FromAddress=noreply@<dogrulanmis-alan-adi>`
  - `PasswordReset__FrontendBaseUrl=https://<frontend-alan-adi>`
  - `PasswordReset__TokenLifespanMinutes=60`

---

## 4. Vercel Frontend Yönlendirmesi (`ci-churn-exhibition`), Güvenilir İstemci IP Kaynağı ve Doğrulama

`ci-api-exhibition` servisi `/health/live` ve `/health/ready` uç noktalarından `Healthy` döndükten sonra `ci-churn-exhibition` Vercel projesinin ortam değişkenlerini doğrulayın:

- `BACKEND_API_BASE_URL=https://<ci-api-exhibition-domain>`
- `APP_ORIGIN=https://<vercel-frontend-domain>`
- `BFF_TRUSTED_CLIENT_IP_SECRET=<Railway ReverseProxy__TrustedBffSharedSecret ile birebir aynı değer>`

**Güvenilir İstemci IP Kaynağı ve Spoofing Koruması:**
- Next.js BFF (`extractIncomingClientIp`) yalnızca Vercel Edge tarafından istemci bağlantısından ezilerek üretilen `x-vercel-forwarded-for` (birincil) veya `x-real-ip` (ikincil) başlıklarını okur.
- İstemci tarafından manipüle edilebilen `x-forwarded-for` başlığı **asla** okunmaz. Güvenilir platform başlığı yoksa BFF istemci IP başlığı göndermez ve backend güvenli biçimde `HttpContext.Connection.RemoteIpAddress` üzerinden limit uygular.

### Dağıtım Sonrası Doğrulama Kontrol Listesi
1. `GET /openapi/v1.json` → OpenAPI `Exhibition`/`Production`'da map edilmediği için `404 Not Found`.
2. `GET /api/auth/config` → `{ "publicRegistrationEnabled": true, "passwordResetEnabled": false }`.
3. Yeni hesap açma (`/register`) → kendi workspace'ini oluşturma (`/tenants`).
4. `/data-imports` ekranından 3 örnek CSV dosyasını (`plans.csv`, `accounts.csv`, `subscriptions.csv`) indirip **Önizleme Oluştur** ve **Veritabanına Uygula** (`1.999` geçerli hesap ve abonelik).
5. `/prediction-runs` ekranından **Tarihsel Prototip Demo** çalıştırması (`T0 = 2024-12-31`, `1.242` skor).
6. `/interventions` ekranında tamamlanan demo çalıştırması için salt okunur **Tarihsel Prototip Top-K Müdahale Önerisi Önizlemesi** (`%5`, `%10`, `%15`, `%20`) doğrulaması; atama/durum/iletişim/sonuç yazma işlemlerinin kapalı kaldığının kontrolü.
7. Farklı iki cihaz/ağdan giriş denemelerinin birbirinin rate-limit kotasını tüketmediğinin kontrolü.
8. İkinci bir ziyaretçi hesabıyla kayıt + yeni workspace oluşturup ilk workspace verilerinin görünmediğinin doğrulanması.

Sergi günü adım adım ziyaretçi sunum akışı için bkz. [`exhibition-demo-runbook.md`](exhibition-demo-runbook.md).
