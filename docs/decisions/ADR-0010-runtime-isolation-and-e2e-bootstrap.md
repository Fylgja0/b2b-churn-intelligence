# ADR-0010: Çalışma Zamanı Topolojisi, Ortam İzolasyonu ve Güvenli E2E Bootstrap Sınırı

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-15

## Bağlam

B2B Churn Intelligence üç farklı çalışma zamanı ihtiyacına sahiptir:
1. Harici yönetilen PostgreSQL / Neon veritabanına bağlanan standart konteyner çalışma zamanı (`compose.yaml`, PR #28, PR #37, PR #41).
2. Geliştirme ve sunum amaçlı yerel demo ortamı (`compose.demo.yaml`, PR #41).
3. Gerçek PostgreSQL, FastAPI ML Inference, .NET API ve Next.js frontend üzerinde Playwright tarayıcı testlerini yürüten tam yığın izole E2E ortamı (`compose.e2e.yaml`, PR #37).

Üretim API başlangıcına otomatik migration veya model tohumlama eklemek, canlı/harici veritabanlarında istenmeyen şema değişikliği ve doğrulanmamış model aktivasyonu riski taşır.

## Karar

- **Üç Ayrı Compose Topolojisi ve Ortam İzolasyonu:**
  - `compose.yaml` (`.env.example`): Harici PostgreSQL/Neon kullanır; yalnızca `ml-inference`, `api` ve `frontend` servislerini başlatır.
  - `compose.demo.yaml` (`.env.demo.example`, PR #41): Localhost-only demo ortamında `ASPNETCORE_ENVIRONMENT=Development` ve `PredictionRuns__EnableHistoricalDemo=true` ile `historical_demo` akışını izole biçimde çalıştırır.
  - `compose.e2e.yaml` (`.env.e2e.example`, PR #37): 5 servisli izole E2E yığını (`postgres:17-alpine`, `db-bootstrap`, `ml-inference`, `api`, `frontend`) sunar.
- **Üretim API Başlangıcında Otomatik Migration / Seed Yoktur:** `ChurnIntelligence.Api` başlangıçta EF Core migration veya model kaydı çalıştırmaz; harici veritabanında şema önceden manuel (`dotnet ef database update`, `ConnectionStrings__MigrationConnection`) uygulanır.
- **Ağ, Port ve Artifact Sınırları:**
  - `.joblib` model artifact'ları Docker imajlarına gömülmez; konteynerlere salt-okunur (`:ro`) volume ile bağlanır.
  - `ml-inference` yalnızca dahili Docker ağında (`8000`) erişilir; dış porta açılmaz. `api` ve `frontend` yalnızca loopback (`127.0.0.1`) arayüzüne bağlanır (`compose.e2e.yaml`'da yalnızca `frontend` `127.0.0.1:3000` üzerinden dışa açılır).
  - Tüm uygulama imajları (`backend/Dockerfile`, `frontend/Dockerfile`, `ml/api/Dockerfile`) root olmayan kullanıcıyla ve servis bazında ayrıştırılmış sağlık kontrolleriyle çalışır: Backend Dockerfile `HEALTHCHECK` için `/health/live`, Backend Compose readiness kontrolü için `/health/ready`, ML Inference için `/health` ve Frontend için `/login`.
- **İzole E2E Bootstrap Güvenlik Sınırı (`ChurnIntelligence.E2EBootstrap` + `scripts/prepare-e2e-model.sh`, PR #37):**
  - `scripts/prepare-e2e-model.sh`, Git'te izlenmeyen `ml/artifacts/e2e/` dizinine izole prototip artifact'ı üretir; veritabanına bağlanmaz ve üretim modelini değiştirmez.
  - `ChurnIntelligence.E2EBootstrap`, yalnızca `CHURN_E2E_BOOTSTRAP_ALLOWED=true` olduğunda ve bağlantı dizesi katı izin listesini (`Host=postgres`, `Port=5432`) sağladığında çalışır; IP adresleri, çoklu host dizeleri ve barındırılan veritabanları (`neon.tech`, `amazonaws.com`, `azure.com`, `supabase.co` vb.) kesin olarak reddedilir (`E2EBootstrapValidationTests`).

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Harici/üretim veritabanları yanlışlıkla E2E bootstrap veya otomatik migration etkisinden korunur; CI'da (`docker-ci.yml` → `full-stack-e2e`) tekrarlanabilir gerçek tarayıcı E2E doğrulaması sağlanır; `.joblib` dosyaları Git ve imaj katmanları dışında kalır.
- **Ödünleşim:** Üç ayrı Compose ve `.env.*.example` dosyasının eşgüdümlü bakımı gerekir; harici veritabanı kurulumlarında migration adımı operatör tarafından açıkça çalıştırılmalıdır.

## Kaynaklar

- **PR:** PR #28 (Runtime & deployment foundation), PR #37 (Full-stack E2E integration & release readiness), PR #41 (Local demo Compose & final MVP readiness)
- **Kod ve Konfigürasyon:** [`compose.yaml`](../../compose.yaml), [`compose.demo.yaml`](../../compose.demo.yaml), [`compose.e2e.yaml`](../../compose.e2e.yaml), [`scripts/prepare-e2e-model.sh`](../../scripts/prepare-e2e-model.sh), [`backend/tools/ChurnIntelligence.E2EBootstrap/Program.cs`](../../backend/tools/ChurnIntelligence.E2EBootstrap/Program.cs), [`backend/tests/ChurnIntelligence.Tests/E2EBootstrap/E2EBootstrapValidationTests.cs`](../../backend/tests/ChurnIntelligence.Tests/E2EBootstrap/E2EBootstrapValidationTests.cs), [`.github/workflows/docker-ci.yml`](../../.github/workflows/docker-ci.yml)
- **Dokümantasyon:** [`docs/operations/runtime-and-docker-deployment.md`](../operations/runtime-and-docker-deployment.md), [`docs/operations/local-demo-guide.md`](../operations/local-demo-guide.md), [`docs/operations/e2e-and-release-readiness.md`](../operations/e2e-and-release-readiness.md), [`scripts/README.md`](../../scripts/README.md)
