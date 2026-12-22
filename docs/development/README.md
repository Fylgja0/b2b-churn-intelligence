# Geliştirme Ortamı Rehberi

Bu rehber, `Fylgja0/b2b-churn-intelligence` deposunun yerel geliştirme kurulumunu, üç çalışma zamanı bileşeninin (Backend, Frontend, ML) başlatılmasını ve temel ortam değişkenlerini özetler.

## 1. Sistem Gereksinimleri

| Araç | Sürüm | Kullanım Alanı |
| --- | --- | --- |
| **.NET SDK** | `10.0.x` | Backend API, CLI araçları ve xUnit testleri |
| **Node.js / npm** | `22.x` | Next.js frontend, BFF, ESLint ve birim testleri |
| **Python** | `3.12` | ML pipeline, FastAPI inference servisi ve `pytest` |
| **Docker & Docker Compose** | Güncel sürüm | `ml-inference` + `api` + `frontend` container çalıştırma ve Testcontainers PostgreSQL testleri |
| **PostgreSQL / Neon** | PostgreSQL 16+ uyumlu | Uygulama çalışma zamanı veritabanı (dış bağlantı) |

---

## 2. Kaynak Kod Konumları

- `backend/` — .NET 10 çözümü (`Domain`, `Application`, `Infrastructure`, `Api`, `tools/*`, `tests/`)
- `frontend/` — Next.js 16 App Router uygulaması ve sunucu taraflı BFF Route Handler'ları
- `ml/` — Veri ön işleme, doğrulama, EDA, özellik mühendisliği, deneyler, temporal validation/backtest ve `ml/api/` FastAPI servisi
- `scripts/` — Yardımcı otomasyon betikleri (`scripts/prepare-e2e-model.sh`)
- `docs/` — Mimari, API referansı, operasyon, geliştirme, akademik final raporu ve ADR dokümantasyonu
- `.github/workflows/` — Backend, Frontend, ML ve Docker CI tanımları

---

## 3. Bileşen Kurulumu ve Çalıştırma

### 3.1. Python ML Ortamı ve FastAPI Inference

```bash
python3 -m venv .venv
.venv/bin/pip install -r ml/requirements.txt

# Yerel .joblib prototip model artifact'ını üretme (Git'te tutulmaz)
.venv/bin/python -m ml.src.models.build_final_model

# FastAPI inference servisini yerel olarak başlatma (http://127.0.0.1:8000)
.venv/bin/uvicorn ml.api.main:app --host 127.0.0.1 --port 8000
```

### 3.2. Backend (.NET 10 API)

```bash
# NuGet paketlerini yükleme ve derleme
dotnet restore backend/ChurnIntelligence.slnx
dotnet build backend/ChurnIntelligence.slnx

# Migration'ları hedef PostgreSQL/Neon veritabanına uygulama
# (AppDbContextDesignTimeFactory için ConnectionStrings__MigrationConnection tanımlı olmalıdır)
ConnectionStrings__MigrationConnection="Host=...;Database=...;Username=...;Password=...;SSL Mode=Require" \
dotnet ef database update \
  --project backend/src/ChurnIntelligence.Infrastructure \
  --startup-project backend/src/ChurnIntelligence.Api

# API'yi yerel olarak çalıştırma
dotnet run --project backend/src/ChurnIntelligence.Api
```

> Alternatif olarak `ml-inference`, `api` ve `frontend` servislerini birlikte çalıştırmak için kök dizinde `.env` dosyasını hazırlayıp `docker compose up --build` kullanabilirsiniz (`compose.yaml` PostgreSQL başlatmaz; harici Neon/PostgreSQL bağlantısı bekler).

### 3.3. Frontend (Next.js App Router + BFF)

```bash
cd frontend
cp .env.example .env.local
npm ci
npm run dev
```

Frontend `http://localhost:3000` adresinde başlar ve sunucu taraflı BFF üzerinden `.NET API` (`http://127.0.0.1:8080`) ile iletişim kurar.

---

## 4. Ortam Değişkenleri

### Kök `.env.example` (.NET API / Docker Compose)

| Değişken | Açıklama |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | Çalışma ortamı (`Production` veya `Development`) |
| `ConnectionStrings__DefaultConnection` | Dış PostgreSQL / Neon bağlantı dizesi |
| `Jwt__Issuer` | JWT yayıncı (`iss`) |
| `Jwt__Audience` | JWT hedef kitle (`aud`) |
| `Jwt__SigningKey` | En az 32 byte HMAC-SHA256 imza anahtarı |
| `Jwt__AccessTokenMinutes` | Erişim belirteci geçerlilik süresi (dakika) |
| `MlInference__BaseAddress` | FastAPI inference URL'i (Docker içi `http://ml-inference:8000`, yerelde `http://127.0.0.1:8000`) |
| `MlInference__TimeoutSeconds` | Inference HTTP zaman aşımı (varsayılan `30`) |
| `PredictionRuns__EnableHistoricalDemo` | Varsayılan `false`; yalnızca `Development` ortamında prototip demo çalıştırmasını açar |
| `AuthSecurity__AllowPublicRegistration` | Varsayılan `false` (`Production`'da fail-closed); açık kayıt uç noktasını kontrol eder |
| `AuthSecurity__EnableRateLimiting` | Varsayılan `true`; `/api/auth/register` ve `/api/auth/login` için IP tabanlı hız sınırlamasını etkinleştirir |
| `AuthSecurity__PermitLimit` | Pencere başına izin verilen kimlik doğrulama istek sayısı (`.env.example` / `compose.yaml` varsayılanı `15`) |
| `AuthSecurity__WindowSeconds` | Hız sınırlama pencere süresi (saniye, varsayılan `60`) |
| `FRONTEND_PORT` | `compose.yaml` için frontend loopback portu (varsayılan `3000`) |
| `APP_ORIGIN` | CSRF `Origin` doğrulaması için izin verilen uygulama kökeni (varsayılan `http://localhost:3000`) |

### `frontend/.env.example` (Next.js Sunucu / BFF)

| Değişken | Örnek Değer | Açıklama |
| --- | --- | --- |
| `BACKEND_API_BASE_URL` | `http://127.0.0.1:8080` | .NET Backend API kök adresi |
| `APP_ORIGIN` | `http://localhost:3000` | CSRF `Origin` doğrulaması için izin verilen köken |

### FastAPI ML Inference (`ml/api`)

| Değişken | Açıklama |
| --- | --- |
| `CHURN_MODEL_ARTIFACT_PATH` | `.joblib` model artifact yolu |
| `CHURN_MODEL_METADATA_PATH` | `model_metadata.json` dosya yolu |

---

## 5. Geliştirme Akışı Kuralları

- Gerçek gizli anahtar, parola, JWT veya bağlantı dizesini hiçbir zaman Git'e eklemeyin (`.env` ve `.env.local` `.gitignore` kapsamındadır).
- Şema değişikliği gerektiğinde EF Core migration oluşturun ve `docs/architecture/database-design.md` ile `database-erd.mmd` dosyalarını güncel tutun.
- Pull Request açmadan önce ilgili katmanın test ve lint/build kontrollerini çalıştırın; ayrıntılar için bkz. [`testing-and-validation.md`](testing-and-validation.md).
