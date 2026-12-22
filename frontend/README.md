# B2B Churn Intelligence — Frontend (Next.js App Router + BFF)

Bu dizin, B2B Churn Intelligence platformunun web arayüzünü ve sunucu taraflı **Backend-for-Frontend (BFF)** katmanını içerir. Tarayıcı doğrudan .NET Backend API'ye erişmez; tüm iş istekleri Next.js Route Handler'ları üzerinden geçirilir ve kimlik doğrulama belirteci tarayıcı JavaScript'ine hiçbir zaman açılmaz.

## 1. Teknoloji Yığını ve Sürümler

`frontend/package.json` temel alınarak doğrulanan sürümler:

- **Framework:** Next.js `16.5.1` (App Router, Turbopack)
- **UI Kütüphanesi:** React `19.3.1` / React DOM `19.3.1`
- **Dil:** TypeScript `^5`
- **Stil:** Tailwind CSS `4.3.3` (`@tailwindcss/turbopack`)
- **Doğrulama:** Zod `4.6.7`
- **İkonlar:** `lucide-react` `^1.90.0`
- **Çalışma Zamanı:** Node.js `22` (CI ile uyumlu)

## 2. Kurulum ve Çalıştırma

Ön koşul: `.NET Backend API` yerel olarak çalışıyor olmalıdır (varsayılan `http://127.0.0.1:8080`).

```bash
cd frontend
cp .env.example .env.local
npm ci
npm run dev
```

Uygulama varsayılan olarak `http://localhost:3000` adresinde açılır.

> **Not:** `compose.yaml` konteyner ortamında `ml-inference`, `api` ve `frontend` (`127.0.0.1:3000`) servislerini birlikte başlatır (yalnızca PostgreSQL dışsaldır). Yukarıdaki komutlar yerel geliştirme (hot-reload) akışı içindir.

### Ortam Değişkenleri

`frontend/.env.example` içinde tanımlı iki sunucu taraflı değişken kullanılır (istemciye `NEXT_PUBLIC_*` olarak açılmaz):

| Değişken | Varsayılan Örnek | Açıklama |
| --- | --- | --- |
| `BACKEND_API_BASE_URL` | `http://127.0.0.1:8080` | .NET Backend API temel URL'i |
| `APP_ORIGIN` | `http://localhost:3000` | CSRF `Origin` doğrulaması için izin verilen uygulama kökeni |

## 3. Klasör ve Mimari Yapı

```text
frontend/src/
├── app/
│   ├── (auth)/                  # Oturum açma ve kayıt sayfaları (/login, /register)
│   ├── (workspace)/             # Aktif workspace / tenant seçimi (/tenants)
│   ├── (dashboard)/             # Tenant bağlamı gerektiren korumalı ekranlar
│   │   ├── dashboard/           # Canlı kiracı özeti (/api/dashboard/summary)
│   │   ├── accounts/            # Hesap listesi ve detay sayfaları
│   │   ├── subscriptions/       # Abonelik listesi ve detay sayfaları
│   │   ├── data-imports/        # Kiracı CSV veri içe aktarma (/data-imports)
│   │   ├── prediction-runs/     # Tahmin çalıştırmaları, detay ve churn sonuçları
│   │   ├── interventions/       # Müdahale önerileri ve durum yönetimi
│   │   ├── model-versions/      # Model sürüm kataloğu
│   │   └── settings/members/    # Workspace üye yönetimi (Owner / Admin)
│   └── api/                     # Next.js BFF Route Handler'ları (/api/data-imports/*, /api/dashboard/summary vb.)
├── features/                    # İş alanına göre ayrılmış modüller (auth, tenants [üye yönetimi dahil], dashboard, data-imports, accounts, subscriptions, prediction-runs, interventions, model-versions)
├── components/                  # Ortak layout, navigasyon ve UI bileşenleri
└── lib/
    ├── api/                     # server-only backend-client.ts ve ortak hata yardımcıları
    ├── auth/                    # cookies.ts, csrf.ts, guards.ts, session.ts
    └── validation/              # Zod şemaları ve form/query doğrulama yardımcıları
```

### Next.js Yapılandırması (`next.config.ts`)

- `cacheComponents: true` ve üst düzey `partialPrefetching: true` etkinleştirilmiştir.
- `allowedDevOrigins: ["127.0.0.1"]` yerel loopback erişimleri için tanımlıdır.
- Tailwind v4 Turbopack CSS kuralı yapılandırılmıştır.

## 4. BFF ve Güvenlik Sınırı

Frontend uygulaması, tarayıcı ile .NET API arasında katı bir güven sınırı kurar (ayrıntılar için bkz. [`docs/architecture/security-and-tenancy.md`](../docs/architecture/security-and-tenancy.md)):

- **HttpOnly Cookie Oturumu (`lib/auth/cookies.ts`):**
  - `ci_access_token`: Backend JWT erişim belirteci.
  - `ci_active_tenant`: Seçili aktif tenant kimliği.
  - Her iki çerez de `httpOnly: true`, `sameSite: "lax"`, `path: "/"` ve üretimde `secure: true` (`NODE_ENV === "production"`) bayraklarıyla yazılır. İstemci tarafı JavaScript bu çerezlere erişemez.
- **CSRF `Origin` Doğrulaması (`lib/auth/csrf.ts`):**
  - Durum değiştiren tüm BFF isteklerinde (`POST`, `PUT`, `PATCH`, `DELETE`) `Origin` başlığı `APP_ORIGIN` değeriyle birebir karşılaştırılır; eşleşmezse `403 Forbidden` döndürülür.
- **Sunucu Taraflı Backend İstemcisi (`lib/api/backend-client.ts`):**
  - `server-only` modülüdür; yalnızca sunucu bileşenleri ve Route Handler'lar tarafından çağrılabilir.
  - Sıkı yol izin listesi (path allowlist) ve nil-olmayan UUID doğrulaması uygular.
  - `Authorization: Bearer <token>` ve `X-Tenant-Id: <tenantId>` başlıklarını yalnızca HttpOnly çerezlerden okuyarak backend'e iletir.
  - `cache: "no-store"` ile yanıt önbelleklemesini kapatır; varsayılan zaman aşımı `30_000 ms` (tarihsel simülasyon/demo çalıştırmalarında ve CSV veri içe aktarma işlemlerinde `120_000 ms`) olarak uygulanır ve `5xx` hata ayrıntılarını istemciye sızdırmadan maskeler.
- **Yetki Farkındalıklı Navigasyon ve Sunucu Korumaları (`lib/auth/guards.ts`):**
  - Sayfa erişimleri ve menü görünürlüğü aktif tenant bağlamındaki kullanıcı rolüne (`owner`, `admin`, `analyst`, `viewer`) göre şekillenir. Örneğin `/settings/members` yalnızca `owner` ve `admin` rollerine, `/data-imports` yazma işlemleri (`owner`, `admin`, `analyst`) rollerine açıktır; `viewer` rolü işlem kontrollerini görmez.
  - Arayüzdeki rol kontrolleri yalnızca kullanıcı deneyimi içindir; nihai yetkilendirme ve tenant izolasyonu her zaman .NET Backend API tarafından zorunlu kılınır.
- **Multipart BFF İletimi (`/api/data-imports/preview`, `/api/data-imports/apply`):**
  - `POST` isteklerinde CSRF `Origin` ve HttpOnly oturum/kiracı çerezleri doğrulanır; yalnızca `plansFile`, `accountsFile`, `subscriptionsFile` alanları `FormData` ile backend'e iletilir (`Content-Type` sınırı runtime tarafından üretilir).
- **Canlı Genel Bakış (`/dashboard`, `/api/dashboard/summary`):**
  - Genel Bakış sayfası sunucu tarafında `GET /api/dashboard/summary` üzerinden kiracıya özgü gerçek hesap, aktif abonelik, tahmin çalıştırması ve açık müdahale özetini yükler.
- **Model Sürüm Kataloğu (`/model-versions`, `/api/model-versions`, `/api/model-versions/[id]`):**
  - Global `ModelVersion` kataloğunu salt okunur olarak listeler ve seçilen sürümün meta verilerini gösterir; `validated` yönetişim durumu ile deneysel prototip kabul sınırları (`ROC-AUC ≈ 0.4927`, `AP ≈ 0.1952`, `Brier ≈ 0.1630`) arayüzde açıkça ayrıştırılır.
- **Tahmin Çalıştırmaları ve Müdahale Seçimi (`/prediction-runs`, `/interventions`):**
  - `/prediction-runs` ekranı `historical_simulation` ile `historical_demo` arasındaki farkı ve bu akışların prospektif canlı skorlama olmadığını açıklar. `/interventions` açılışında yalnızca tamamlanmış, operasyonel (`historical_demo` olmayan) ve en az bir skor üretmiş (`totalScored > 0`) son çalıştırma otomatik seçilir; başarısız, devam eden veya demo çalıştırmalar varsayılan olarak seçilmez.

## 5. Form ve API Doğrulaması

- Tüm form girdileri, query parametreleri (ör. Churn Results sayfasındaki arama, olasılık alt/üst sınırı, sıralama ve sayfalama parametreleri) ve BFF istek/yanıt sözleşmeleri **Zod** şemalarıyla doğrulanır.
- Churn Results ekranındaki olasılık filtreleri virgül ve nokta ondalık ayrımını (`37,55` / `37.55` → `0.3755`) tek doğrulama otoritesi üzerinden normalize eder; sıralama ve filtre değişikliklerinde sayfa `1`'e sıfırlanır.

## 6. Test, Lint ve Production Build

`frontend/` dizini içinden çalıştırılan komutlar:

```bash
# Birim ve BFF testleri (Node.js yerleşik test runner + TS path loader)
npm test

# ESLint kontrolleri
npm run lint

# Next.js production build doğrulaması
npm run build

# Tam yığın Playwright E2E testleri (compose.e2e.yaml ayaktayken)
npm run test:e2e
```

- **Production Container (`frontend/Dockerfile`):** `output: "standalone"` ile Node 22 Alpine üzerinde `nextjs` kullanıcısıyla çalışır; `BACKEND_API_BASE_URL` ve `APP_ORIGIN` çalışma zamanında ortam değişkeni olarak verilir.

> **Not:** `npm run build` yerel veya CI ortamında çalıştırılırken `BACKEND_API_BASE_URL` ve `APP_ORIGIN` ortam değişkenlerinin tanımlı olması gerekir (CI'da gerçek gizli bilgi olmadan yer tutucu değerler kullanılır). Test kapsamı ve stratejisi için bkz. [`docs/development/testing-and-validation.md`](../docs/development/testing-and-validation.md).
