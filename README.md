# B2B Churn Intelligence

Çok kiracılı (**multi-tenant**) B2B SaaS müşteri kaybı (*Customer Churn*) tahmini, tarihsel karar simülasyonu ve insan denetimli müdahale iş akışı platformu.

## 1. Amaç ve Ürün Kapsamı

B2B abonelik işletmelerinde müşteri kaybını tahmin etmek tek başına yeterli değildir; tahminlerin kiracı (tenant) sınırları içinde güvenle üretilmesi, doğrulanabilir model yönetişimine tabi olması, ekip kapasitesine göre önceliklendirilmesi ve sonuçların izlenmesi gerekir.

Mevcut MVP kapsamı aşağıdaki uçtan uca yetenekleri içerir:

- **Kimlik Doğrulama ve Çok Kiracılı Workspace Yönetimi:** Kullanıcı kaydı/girişi, birden fazla workspace oluşturma/seçme ve aktif tenant bağlamında rol tabanlı erişim (`owner`, `admin`, `analyst`, `viewer`).
- **Workspace Üye Yönetimi:** `owner` ve `admin` yetkisiyle mevcut kayıtlı kullanıcıları e-posta üzerinden workspace'e ekleme, rol güncelleme ve üyelik devre dışı bırakma (owner koruması dahil).
- **Hesap ve Abonelik Kataloğu:** Tenant'a izole hesap (`Account`) ve abonelik (`Subscription`) CRUD ve listeleme ekranları.
- **Model Sürüm Yönetişimi:** Pasif model sürümü içe aktarma, yalnızca `validated` durumundaki modelin tek aktif model olarak promote edilmesi ve inference sırasında artifact SHA-256 doğrulaması.
- **Tahmin Çalıştırmaları ve Churn Sonuçları:** Tarihsel simülasyon (`historical_simulation`) ve geliştirme amaçlı tarihsel demo (`historical_demo`) yürütme; arama, olasılık aralığı filtreleme, çoklu alan sıralama (`rank`, `churnProbability`, `mrr`, `scoredAt`) ve sayfalama destekli sonuç ekranı.
- **İnsan Denetimli Müdahale ve Sonuç Yönetimi:** Top-K (`%5`, `%10`, `%15`, `%20`) kapasite politikasıyla `retention_review` önerisi üretme, üye atama, durum yaşam döngüsü (`pending` → `in_progress` → `completed` / `dismissed`), ekleme-yalnızca (*append-only*) olay geçmişi ve gözlem penceresi doğrulamalı `PredictionOutcome` kaydı.

> [!WARNING]
> **Prototip ve Doğrulama Durumu:** Depodaki `1.0.0-prototype` modeli (`target_churn_365d`, `balanced_gb_region_excluded`, sigmoid kalibrasyonlu) `T0 = 2024-12-31` tarihsel kohortu üzerinde eğitilmiş bir prototip adayıdır. Account-disjoint temporal backtest sonuçları modelin bağımsız dış holdout veya canlı üretim verisiyle doğrulandığını göstermez (ayrıntılar için bkz. [`ml/README.md`](ml/README.md)). Bu nedenle model yönetişimi yalnızca `validated` durumundaki modellerin promote edilmesine izin verir; `historical_demo` modu varsayılan olarak kapalıdır ve demo/doğrulanmamış çalıştırmalar operasyonel müdahale ve sonuç kaydına kapatılmıştır.

---

## 2. Teknoloji Yığını

| Katman | Teknoloji |
| --- | --- |
| **Frontend + BFF** | Next.js `16.5.1` (App Router), React `19.3.1`, TypeScript `5`, Tailwind CSS `4.3.3`, Zod `4.6.7` |
| **Backend API** | .NET `10.0` / ASP.NET Core Web API, EF Core `10`, Npgsql, ASP.NET Core Identity, JWT Bearer |
| **Veritabanı** | PostgreSQL / Neon (tüm şema ve kolonlar `snake_case`, composite FK tenant izolasyonu) |
| **ML Pipeline & Inference** | Python `3.12`, FastAPI, scikit-learn `1.9.1`, joblib `1.6.0`, pandas, Pydantic |
| **Test & Doğrulama** | xUnit, `WebApplicationFactory`, Testcontainers PostgreSQL, Node.js test runner, ESLint, pytest |
| **CI/CD** | GitHub Actions (`backend-ci`, `frontend-ci`, `ml-ci`, `docker-ci`) |

---

## 3. Genel Sistem Mimarisi

```mermaid
flowchart LR
    Browser["Tarayıcı (Next.js Client UI)"]
    NextBFF["Next.js App Router + BFF<br/>(HttpOnly Cookie, CSRF Origin)"]
    DotNetApi[".NET 10 Backend API<br/>(Auth, Tenancy, Orchestration)"]
    Postgres[("PostgreSQL / Neon<br/>(Tenant-Isolated Schema)")]
    FastApi["FastAPI ML Inference<br/>(Stateless /v1/predict)"]
    Artifact["Model Artifact (.joblib)<br/>+ model_metadata.json"]

    Browser -->|"HTTP (Cookie + Origin)"| NextBFF
    NextBFF -->|"HTTP (Bearer JWT + X-Tenant-Id)"| DotNetApi
    DotNetApi -->|"EF Core / Npgsql"| Postgres
    DotNetApi -->|"HTTP POST /v1/predict<br/>(<= 1000 kayıt, 6 feature)"| FastApi
    FastApi --> Artifact
```

### Servis Sorumlulukları

- **Frontend / Next.js BFF (`frontend/`):** Kullanıcı arayüzünü ve sunucu taraflı BFF Route Handler'larını barındırır. JWT erişim belirtecini (`ci_access_token`) ve aktif tenant kimliğini (`ci_active_tenant`) yalnızca `HttpOnly` çerezlerde tutar; tarayıcı JavaScript'ine açmaz. Durum değiştiren isteklerde `Origin` başlığı üzerinden CSRF doğrulaması yapar.
- **Backend API (`backend/`):** Kimlik doğrulama, veritabanı tabanlı tenant üyeliği ve rol yetkilendirmesi (`TenantRead`, `TenantWrite`, `TenantManageMembers`, `TenantOwner`), EF Core global query filter ve write isolation, tarihsel tahmin orkestrasyonu, inference SHA-256 doğrulaması ve müdahale/sonuç yaşam döngüsünün tek otoritesidir.
- **FastAPI ML Inference (`ml/api/`):** Veritabanı, tenant, authentication veya müdahale mantığı içermez. Yalnızca 6 özelliği kabul eder (en fazla 1000 kayıt/batch), kalibre churn olasılığı ile birlikte `model_version` ve `artifact_sha256` döner.
- **Veritabanı (PostgreSQL / Neon):** Tüm kiracı verilerini composite foreign key kısıtları, benzersiz aktif model kısıtı ve append-only müdahale olay kurallarıyla saklar.

Ayrıntılı mimari ve güvenlik dokümantasyonu için bkz. [`docs/architecture/system-overview.md`](docs/architecture/system-overview.md) ve [`docs/architecture/security-and-tenancy.md`](docs/architecture/security-and-tenancy.md).

---

## 4. Yerel Kurulum ve Hızlı Başlatma

> [!IMPORTANT]
> **`compose.yaml` kapsamı:** `compose.yaml` dosyası **`ml-inference`** (dahili port `8000`), **`api`** (`127.0.0.1:8080`) ve **`frontend`** (`127.0.0.1:3000`) servislerini ortak `churn-net` ağı üzerinde başlatır. Harici **PostgreSQL (Neon)** veritabanı önceden migrate edilmiş olmalıdır. Üretim Compose varsayılanlarında açık kayıt (`AuthSecurity__AllowPublicRegistration=false`) ve tarihsel demo (`PredictionRuns__EnableHistoricalDemo=false`) kapalı, auth rate limiting (`AuthSecurity__EnableRateLimiting=true`) açıktır. İzole E2E testleri için yalnızca `compose.e2e.yaml` kullanılır.

### 4.1. Ön Koşullar

- .NET 10 SDK (`10.0.x`)
- Node.js `22` ve `npm`
- Python `3.12`
- Docker + Docker Compose (Docker çalışma zamanı ve PostgreSQL Testcontainers testleri için)
- PostgreSQL / Neon bağlantı dizesi (`.env` içinde `ConnectionStrings__DefaultConnection`)
- Yerel `.joblib` model artifact'ı (`ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib`; Git'te tutulmaz, `python -m ml.src.models.build_final_model` ile üretilir)

### 4.2. Tam Yığın Çalıştırma (Docker Compose ile)

```bash
cp .env.example .env
# .env içindeki ConnectionStrings__DefaultConnection ve JWT ayarlarını doldurun
docker compose up --build -d
```

Servisler hazır olduğunda doğrulama:

```bash
curl -s http://127.0.0.1:8080/health/live
curl -s http://127.0.0.1:8080/health/ready
curl -I http://127.0.0.1:3000/login
```

### 4.3. Frontend (Yerel Geliştirme Sunucusu)

```bash
cd frontend
cp .env.example .env.local
npm ci
npm run dev
```

Frontend varsayılan olarak `http://localhost:3000` adresinde çalışır ve `BACKEND_API_BASE_URL` (`http://127.0.0.1:8080`) üzerinden .NET API ile iletişim kurar.

### 4.4. Veri Hazırlama, EDA ve Model Eğitimi

```bash
# Veri temizleme, doğrulama ve birleştirme
.venv/bin/python -m ml.src.data.preprocess
.venv/bin/python -m ml.src.data.validation
.venv/bin/python -m ml.src.data.build_dataset

# EDA (tanımlayıcı istatistikler, IQR aykırı değer, Pearson/Spearman korelasyonları ve grafikler)
.venv/bin/python -m ml.src.eda.eda

# Point-in-time özellik üretimi ve final prototip model artifact'ı
.venv/bin/python -m ml.src.features.build_features
.venv/bin/python -m ml.src.models.build_final_model
```

### 4.5. Health Endpoint'leri

| Servis | Endpoint | Açıklama |
| --- | --- | --- |
| **Next.js Frontend** | `GET /login` | Frontend web sunucusu canlılık doğrulaması (`200 OK`) |
| **.NET API** | `GET /health/live` | Süreç canlılık kontrolü (`200 OK`, dış bağımlılık çağırmaz) |
| **.NET API** | `GET /health/ready` | PostgreSQL ve ML inference hazırlık kontrolü (`200 OK` / `503 Service Unavailable`) |
| **FastAPI ML** | `GET /health` | Yalnızca dahili ağda (`8000`); modelin belleğe yüklendiğini doğrular (`200 OK` / `503`) |

---

## 5. Test Komutları

```bash
# Backend (birim, API ve Testcontainers PostgreSQL testleri — Docker gerektirir)
DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE=false dotnet test backend/ChurnIntelligence.slnx

# Frontend (birim/BFF testleri, ESLint ve production build)
cd frontend && npm test && npm run lint && npm run build

# ML pipeline ve FastAPI inference testleri
.venv/bin/pytest ml/tests ml/api/tests -v
```

> [!NOTE]
> **MVP Kapsam Sınırları (Demo / Prototip / Production Ayrımı):**
> - **E-posta doğrulama ve parola sıfırlama** akışları mevcut MVP kapsamında uygulanmamıştır (SMTP/transactional email sağlayıcısı gerektirir).
> - **Otomatik müdahale** (otomatik e-posta/indirim) yapılmaz; tüm müdahaleler insan denetimli karar destek akışındadır.
> - **`1.0.0-prototype`** modeli yalnızca tarihsel simülasyon/demo adayıdır; veri hazırlık denetimi (`data_readiness_audit.md`) genel üretim modeli adaylığını `blocked` olarak sınıflandırmıştır.

---

## 6. Dokümantasyon Haritası

Tüm teknik, operasyonel ve mimari dokümanların ana dizini için [`docs/README.md`](docs/README.md) sayfasına bakabilirsiniz.

- **Akademik Final Raporu ve Dondurulmuş ML Özeti:**
  - [`docs/final-report/final-raporu.md`](docs/final-report/final-raporu.md) — Türkçe akademik final raporu (Giriş, Problem, EDA, Modelleme, Sonuçlar, Kaynakça, EK-1)
  - [`ml/reports/eda/eda_summary_report.md`](ml/reports/eda/eda_summary_report.md) — Tanımlayıcı istatistikler, IQR aykırı değer, Pearson/Spearman korelasyonları ve veri kalitesi raporu
  - [`ml/reports/modeling/ml_methodology_and_results_summary.md`](ml/reports/modeling/ml_methodology_and_results_summary.md) — Dondurulmuş ML metodoloji ve sonuç özeti (final prototip vs. temporal backtest ayrımı)
- **Bileşen Dokümanları:**
  - [`backend/README.md`](backend/README.md) — .NET 10 katmanlı mimari, EF Core, CLI araçları
  - [`frontend/README.md`](frontend/README.md) — Next.js App Router, BFF, HttpOnly cookie ve CSRF
  - [`ml/README.md`](ml/README.md) — Veri pipeline'ı, EDA, deneyler, final prototip ve temporal backtest
  - [`ml/api/README.md`](ml/api/README.md) — FastAPI inference servisi ve `/v1/predict` sözleşmesi
  - [`.github/workflows/README.md`](.github/workflows/README.md) — Backend, Frontend, ML ve Docker CI hatları
- **Mimari ve Güvenlik:**
  - [`docs/architecture/system-overview.md`](docs/architecture/system-overview.md)
  - [`docs/architecture/security-and-tenancy.md`](docs/architecture/security-and-tenancy.md)
  - [`docs/architecture/database-design.md`](docs/architecture/database-design.md) ve [`database-erd.mmd`](docs/architecture/database-erd.mmd)
- **API Referansı:**
  - [`docs/api/README.md`](docs/api/README.md) — Tüm backend controller endpoint'leri, politikalar ve BFF ayrımı
- **Operasyonel Rehberler:**
  - [`docs/operations/README.md`](docs/operations/README.md) — İçe aktarma, model yönetişimi, tahmin çalıştırma, müdahale, sonuçlar ve Docker dağıtımı
- **Geliştirme ve Test:**
  - [`docs/development/README.md`](docs/development/README.md) ve [`testing-and-validation.md`](docs/development/testing-and-validation.md)
- **Mimari Karar Kayıtları (ADR):**
  - [`docs/decisions/README.md`](docs/decisions/README.md) — `ADR-0001` – `ADR-0008`

---

## 7. Yapay Zekâ Kullanım Beyanı

Bu projenin geliştirme sürecinde üretken yapay zekâ araçlarından yardımcı araç olarak yararlanılmıştır.

Yapay zekâ araçları; problem analizi, mimari tasarımın değerlendirilmesi, kod geliştirme önerileri, hata ayıklama, teknik dokümantasyon ve rapor düzenleme süreçlerinde destek amacıyla kullanılmıştır.

Yapay zekâ tarafından sunulan kod ve öneriler doğrudan ve kontrolsüz biçimde projeye aktarılmamış; incelenmiş, gerektiğinde değiştirilmiş ve test edilmiştir. Projenin teknik kararları, uygulama tercihleri, doğrulama süreçleri ve elde edilen sonuçların yorumlanmasından proje geliştiricisi sorumludur.

Yapay zekâ araçları bu çalışmada yardımcı geliştirme araçları olarak kullanılmıştır; projenin sahipliği ve nihai sorumluluğu geliştiriciye aittir.
