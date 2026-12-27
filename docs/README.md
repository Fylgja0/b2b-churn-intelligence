# B2B Churn Intelligence — Dokümantasyon Dizini

Bu dizin, platformun mimari tasarımını, güvenlik ve çok kiracılılık sınırlarını, veritabanı şemasını, Backend API sözleşmesini, operasyonel iş akışlarını, geliştirme/test standartlarını ve mimari karar kayıtlarını (ADR) tek bir merkezde toplar.

## Mimari ve Güvenlik (`docs/architecture/`)

- [Sistem Genel Bakışı](architecture/system-overview.md) — Bileşenler, sorumluluk sınırları, senkron HTTP veri akışı, Production/Exhibition ayrımı ve mimari diyagram
- [Güvenlik ve Çok Kiracılılık (Tenancy)](architecture/security-and-tenancy.md) — 15 dk JWT `sid`, PostgreSQL oturum/refresh rotasyonu, DataProtection, parola sıfırlama, `X-Tenant-Id`, veritabanı tabanlı rol çözümleme, EF Core izolasyonu, BFF HttpOnly çerezleri ve CSRF sınırı
- [Veritabanı Tasarımı](architecture/database-design.md) — PostgreSQL/Neon şeması (20 uygulama tablosu + `ef_migrations_history`), composite foreign key'ler, indeksler ve kısıtlar
- [Veritabanı ERD](architecture/database-erd.mmd) — Mermaid varlık-ilişki diyagramı (domain + `data_protection_keys`, `user_sessions`, `user_session_refresh_tokens`)

## API Referansı (`docs/api/`)

- [Backend API Referansı](api/README.md) — 13 Controller, tüm endpoint'ler (`AuthController` oturum/parola sıfırlama ve salt okunur demo öneri önizlemesi dahil), authorization politikaları, sayfalama/filtreleme/sıralama kuralları ve BFF ayrımı

## Operasyonel Rehberler (`docs/operations/`)

- [Operasyonlar Dizini](operations/README.md) — Tüm operasyonel belgelerin indeksi
- [Tarihsel Veri İçe Aktarma (CLI)](operations/historical-data-import.md) — Dry-run ve `--apply` ile veri ve pasif model içe aktarma
- [Kiracı CSV Veri İçe Aktarma API](operations/tenant-data-import.md) — `multipart/form-data` CSV önizleme (`preview`) ve atomik uygulama (`apply`)
- [Model Sürüm Yönetişimi (CLI)](operations/model-version-governance.md) — Yalnızca `validated` modelin tek aktif model olarak promote edilmesi
- [Tarihsel Tahmin Çalıştırma](operations/historical-prediction-execution.md) — `historical_simulation` ve `Development`/`Exhibition` `historical_demo` akışları, SHA-256 doğrulaması ve atomik kayıt
- [Müdahale Karar İş Akışı](operations/intervention-decision-workflow.md) — Açıklanabilir 5 tipli Top-K karar motoru, operasyonel yaşam döngüsü, append-only olay geçmişi ve salt okunur demo önizlemesi
- [Tahmin Sonuç Yönetimi](operations/prediction-outcome-management.md) — Gözlem penceresi doğrulamalı `PredictionOutcome` kaydı
- [Çalışma Zamanı ve Docker Dağıtımı](operations/runtime-and-docker-deployment.md) — `compose.yaml` servisleri (`ml-inference`, `api`, `frontend`), ortam değişkenleri ve health endpoint'leri
- [Yerel Demo Rehberi](operations/local-demo-guide.md) — `compose.demo.yaml` ile yerel `Development` demo ortamı kurulumu ve salt okunur Top-K önizleme akışı
- [Proje Sergisi (Exhibition) Dağıtım Rehberi](operations/exhibition-deployment-guide.md) — İzole `Exhibition` ortamı (`ci-churn-exhibition` / `ci-api-exhibition` / Neon `exhibition`) kurulumu
- [Proje Sergisi (Exhibition) Kullanım Rehberi](operations/exhibition-demo-runbook.md) — `https://ci-churn-exhibition.vercel.app` üzerinde adım adım sergi sunum ve teşhis runbook'u
- [Tam Yığın E2E ve Sürüm Hazırlığı](operations/e2e-and-release-readiness.md) — `compose.e2e.yaml` (5 servisli izole stack), `scripts/prepare-e2e-model.sh` ve Playwright E2E testleri

## Geliştirme ve Doğrulama (`docs/development/`)

- [Geliştirme Ortamı Rehberi](development/README.md) — Backend, Frontend ve ML kurulumu, ortam değişkenleri ve geliştirme akışı
- [Test ve Doğrulama Stratejisi](development/testing-and-validation.md) — xUnit, Testcontainers PostgreSQL, Node.js testleri, Playwright E2E, pytest ve Docker CI kapsamı

## Mimari Karar Kayıtları (`docs/decisions/`)

- [ADR Dizini](decisions/README.md) — `ADR-0001` – `ADR-0011` ([ADR-0011: Güvenli Oturum Yaşam Döngüsü ve Refresh Rotasyonu](decisions/ADR-0011-secure-session-lifecycle-and-refresh-rotation.md) dahil)

## Akademik Final Raporu (`docs/final-report/`)

- [Final Raporu Dizini](final-report/README.md) — Rapor yapısı ve Word/PDF dışa aktarım yönergesi
- [Final Raporu](final-report/final-raporu.md) — B2B Churn Intelligence Türkçe akademik teslim raporu

## Bileşen, Betik ve CI Dokümanları

- [Ana Proje README](../README.md)
- [Backend README](../backend/README.md)
- [Frontend README](../frontend/README.md)
- [ML Pipeline ve Modelleme README](../ml/README.md)
- [FastAPI ML Inference README](../ml/api/README.md)
- [Otomasyon Betikleri README](../scripts/README.md)
- [GitHub Actions CI Workflow'ları](../.github/workflows/README.md)
