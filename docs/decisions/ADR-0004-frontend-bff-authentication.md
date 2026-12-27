# ADR-0004: Next.js BFF ve HttpOnly Cookie Tabanlı Authentication Sınırı

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-14

## Bağlam

Web istemcisinin JWT erişim belirtecini `localStorage` veya okunabilir çerezlerde saklayıp doğrudan .NET Backend API'ye istek atması, XSS saldırılarında belirteç hırsızlığı riskini artırır ve istemciye `X-Tenant-Id` manipülasyonu ile CORS karmaşıklığı ekler.

## Karar

- Next.js App Router sunucu katmanı (`frontend/src/app/api/*` ve `frontend/src/lib/api/backend-client.ts`), tarayıcı ile .NET Backend API arasında **Backend-for-Frontend (BFF)** olarak konumlandırılmıştır.
- Access JWT (`ci_access_token`), opaque refresh token (`ci_refresh_token`), eşzamanlı refresh idempotency anahtarı (`ci_refresh_idempotency_key`) ve aktif workspace kimliği (`ci_active_tenant`) yalnızca `HttpOnly`, `SameSite=Lax` (üretimde `Secure`) çerezlerde tutulur; tarayıcı JavaScript'ine asla açılmaz (oturum yaşam döngüsü ve rotasyon ayrıntıları için bkz. [`ADR-0011`](ADR-0011-secure-session-lifecycle-and-refresh-rotation.md)).
- Durum değiştiren tüm BFF isteklerinde (`POST`, `PUT`, `PATCH`, `DELETE`) `Origin` başlığı `APP_ORIGIN` ortam değişkeniyle birebir doğrulanır (`validateCsrfOrigin`); uyumsuzlukta `403 Forbidden` döner.
- `backend-client.ts` (`server-only`), yalnızca izinli API yollarına istek gönderir, `cache: "no-store"` uygular ve `5xx` sunucu hatalarının iç detaylarını istemciye sızdırmadan maskeler.

## Gerekçe

- `HttpOnly` çerezler tarayıcı JavaScript'inin erişim ve yenileme belirteçlerini doğrudan okumasını engellemeye yönelik bir savunma katmanı sağlar.
- Sunucu taraflı BFF katmanı, backend adresini ve iç hata ayrıntılarını gizlerken `Authorization` ve `X-Tenant-Id` başlıklarını güvenilir biçimde ekler.
- `HttpOnly`, `SameSite=Lax` ve kesin `Origin` kontrolü, çerez tabanlı oturumlarda çapraz kaynaklı durum değiştiren istekleri engellemeyi amaçlayan savunma katmanlarıdır.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Tarayıcı JavaScript'ine doğrudan JWT veya refresh token açılmaması, merkezi hata maskeleme ve sadeleştirilmiş istemci kodu.
- **Ödünleşim:** Her yeni backend endpoint'i için ilgili Next.js BFF Route Handler'ı ve Zod sözleşmesinin eklenmesi gerekir; `APP_ORIGIN` değerinin çalışma ortamıyla birebir eşleşmesi zorunludur. Bu katmanlar XSS veya tarayıcı tabanlı tüm riskleri tek başına ortadan kaldırmaz; girdi doğrulama ve CSP/kod hijyeni ile birlikte anlamlıdır.

## İlgili PR ve Kaynaklar

- **PR:** PR #33 (Frontend MVP), PR #47 (Secure session lifecycle & BFF refresh cookies)
- **Kaynak:** [`ADR-0011`](ADR-0011-secure-session-lifecycle-and-refresh-rotation.md), [`frontend/README.md`](../../frontend/README.md), [`docs/architecture/security-and-tenancy.md`](../architecture/security-and-tenancy.md), [`frontend/src/lib/api/backend-client.ts`](../../frontend/src/lib/api/backend-client.ts)
