# Operasyonel Rehberler

Bu dizin, B2B Churn Intelligence platformunun veri içe aktarma, model yönetişimi, tahmin çalıştırma, insan denetimli müdahale, sonuç kaydı ve Docker çalışma zamanı süreçlerini belgeler.

## Operasyonel İş Akışı Sırası

| Sıra | Doküman | Kapsam |
| --- | --- | --- |
| 1 | [Tarihsel Veri İçe Aktarma (`historical-data-import.md`)](historical-data-import.md) | `ChurnIntelligence.HistoricalImport` CLI ile dry-run ve `--apply` veri + pasif `ModelVersion` aktarımı |
| 1b | [Kiracı CSV Veri İçe Aktarma API (`tenant-data-import.md`)](tenant-data-import.md) | `DataImportsController` üzerinden `multipart/form-data` CSV önizleme (`preview`) ve atomik uygulama (`apply`) |
| 2 | [Model Sürüm Yönetişimi (`model-version-governance.md`)](model-version-governance.md) | `ChurnIntelligence.ModelGovernance` CLI ile yalnızca `validated` modelin tek aktif model olarak promote edilmesi |
| 3 | [Tarihsel Tahmin Çalıştırma (`historical-prediction-execution.md`)](historical-prediction-execution.md) | `historical_simulation` ve `Development`/`Exhibition` `historical_demo` çalıştırmaları, batch sınırı (`1000`), `artifact_sha256` doğrulaması ve atomik kayıt |
| 4 | [Müdahale Karar İş Akışı (`intervention-decision-workflow.md`)](intervention-decision-workflow.md) | Açıklanabilir 5 tipli Top-K (`%5`/`%10`/`%15`/`%20`) öneri motoru, operasyonel yaşam döngüsü, append-only olay geçmişi ve salt okunur demo önizlemesi |
| 5 | [Tahmin Sonuç Yönetimi (`prediction-outcome-management.md`)](prediction-outcome-management.md) | Gözlem penceresi doğrulamalı `PredictionOutcome` kaydı ve demo/doğrulanmamış çalıştırma koruması |
| 6 | [Çalışma Zamanı ve Docker Dağıtımı (`runtime-and-docker-deployment.md`)](runtime-and-docker-deployment.md) | `compose.yaml` (`ml-inference` + `api` + `frontend`), dış PostgreSQL/Neon gereksinimi, ortam değişkenleri ve `/health/*` kontrolleri |
| 6b | [Yerel Demo Rehberi (`local-demo-guide.md`)](local-demo-guide.md) | `compose.demo.yaml` ve `.env.demo.example` ile izole yerel `Development` demo ortamı, `historical_demo` ve salt okunur Top-K önizleme akışı |
| 6c | [Proje Sergisi (Exhibition) Dağıtım Rehberi (`exhibition-deployment-guide.md`)](exhibition-deployment-guide.md) | Production'dan izole `Exhibition` ortamı (`ci-churn-exhibition` / `ci-api-exhibition` / Neon `exhibition` branch) kurulumu ve DataProtection/Resend notları |
| 6d | [Proje Sergisi (Exhibition) Kullanım Rehberi (`exhibition-demo-runbook.md`)](exhibition-demo-runbook.md) | Sergi ziyaretçileri ve sunum ekibi için `https://ci-churn-exhibition.vercel.app` üzerinde adım adım uygulamalı demo runbook'u |
| 7 | [Tam Yığın E2E ve Sürüm Hazırlığı (`e2e-and-release-readiness.md`)](e2e-and-release-readiness.md) | `compose.e2e.yaml` ile 5 servisli izole stack (`postgres`, `db-bootstrap`, `ml-inference`, `api`, `frontend`), Playwright E2E testleri ve sürüm kontrol listesi |

## Temel Operasyonel Güvenlik İlkeleri

- **Varsayılan Güvenli Davranış:** `HistoricalImport` varsayılan olarak dry-run çalışır (`--apply` gerekir); `PredictionRuns__EnableHistoricalDemo` varsayılan olarak `false` değerindedir ve yalnızca `Development` veya `Exhibition` ortamlarında etkinleştirilebilir.
- **Model Bütünlüğü:** Yalnızca `validation_status = "validated"` model promote edilebilir; aynı anda en fazla bir aktif model bulunur (`uq_model_versions_single_active`); inference sırasında `model_version` ve `artifact_sha256` doğrulanır.
- **İnsan Denetimli Karar Desteği:** Müdahale iş akışı otomatik e-posta, kampanya veya indirim tetiklemez; tüm operasyonel müşteri aksiyonları operatör onaylı ve denetlenebilir olay kaydına bağlıdır; `historical_demo` Top-K önizlemeleri tamamen salt okunurdur.
