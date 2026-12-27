# ADR-0006: Model Yönetişimi, Yalnızca `validated` Promotion ve Prototip Güvenlik Sınırları

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-11

## Bağlam

Depodaki `1.0.0-prototype` modeli (`validation_status = "prototype_historical_demo_candidate"`), bağımsız bir dış holdout veya canlı üretim verisi üzerinde doğrulanmamıştır. Prototip bir modelin yanlışlıkla aktif üretim modeli haline getirilmesi veya ürettiği demo skorların gerçek müşteri müdahale ve sonuç kayıtlarına karışması operasyonel risk taşır.

## Karar

- **Pasif İçe Aktarma:** `HistoricalImport` CLI yeni model sürümlerini her zaman `is_active = false` olarak içe aktarır.
- **Sıkı Promotion Kuralı (`ModelGovernance` CLI):** Yalnızca `validation_status = "validated"` olan bir model sürümü aktif hale getirilebilir (`ModelValidationStatuses.IsPromotionEligible`). Veritabanında kısmi benzersiz indeks (`uq_model_versions_single_active`) ile aynı anda en fazla bir aktif model bulunması garanti edilir.
- **Doğrulanmış Simülasyon vs Tarihsel Prototip Demo (`Development` / `Exhibition`):**
  - `POST /api/prediction-runs/historical-simulation` yalnızca `is_active = true` ve `validation_status = "validated"` olan aktif modeli kabul eder (aksi halde `404` / `409 ActiveModelNotValidated`).
  - `POST /api/prediction-runs/historical-demo` ve `GET /api/prediction-runs/historical-demo/preview` varsayılan olarak kapalıdır; yalnızca `ASPNETCORE_ENVIRONMENT` değeri `Development` veya `Exhibition` iken **ve** `PredictionRuns__EnableHistoricalDemo=true` birlikte sağlandığında pasif prototip adayını (`is_active = false`) aktif etmeden çalıştırır (`Production`/`Staging` ortamlarında kod seviyesinde engellidir).
- **Operasyonel Yazma Koruması ve Salt Okunur Top-K Demo Önizlemesi:**
  - `historical_demo` veya `validation_status != "validated"` çalıştırmaları üzerinde kalıcı müdahale önerisi üretme (`POST .../recommendations/generate`), atama, durum geçişi, olay kaydı ve `PredictionOutcome` kaydı backend tarafından `409 Conflict` (`NonOperationalPredictionRun`) ile reddedilir.
  - Tamamlanmış `historical_demo` çalıştırmaları için sunulan `GET /api/prediction-runs/{predictionRunId}/recommendations/preview` ucu operasyonel öneri üretiminden tamamen ayrılmıştır: yalnızca `AsNoTracking()` sorgularıyla salt okunur Top-K (`%5`, `%10`, `%15`, `%20`) önizlemesi üretir (`IsPreviewOnly`, `IsDemo`, `IsReadOnlyPreview`) ve veritabanına hiçbir `intervention_recommendations` veya `intervention_events` kaydı yazmaz.
- **Salt-Okunur Model Kataloğu ve Yönetişim Görünürlüğü:** `ModelVersionsController` (`GET /api/model-versions`, `GET /api/model-versions/{id}`, PR #16) ve Next.js BFF/UI katmanı (`/model-versions`, PR #38) yalnızca salt-okunur (`TenantRead`) erişim sunar; HTTP API veya arayüz üzerinden model terfi (promotion) yapılamaz. İç artifact dosya yolları, SHA-256 özetleri, özellik şemaları ve model parametreleri istemciye açılmaz; arayüzde dahili yönetişim durumu (`validation_status`) ile bilimsel/üretim kabul sınırları açıkça ayrıştırılır.

## Gerekçe

- Geliştirme (`Development`) ve proje sergisi (`Exhibition`) ortamlarında uçtan uca tahmin ve salt okunur Top-K karar destek önizlemesinin gösterilebilmesi sağlanırken, model yönetişimi (`ModelGovernance` yalnızca `validated` model promotion), salt-okunur katalog sınırı ve operasyonel yazma kontrolleri (`NonOperationalPredictionRun` `409 Conflict` reddi) sayesinde doğrulanmamış prototiplerin üretim veya gerçek operasyonel kararlara karışması engellenir.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Güçlü model yönetişim kapıları, denetlenebilir promotion süreci, şeffaf ama salt-okunur katalog/demo görünürlüğü ve üretim güvenliği.
- **Ödünleşim:** Bağımsız veride doğrulanmış (`validated`) yeni bir model eklenene kadar `historical_simulation` ve kalıcı operasyonel müdahale iş akışı çalıştırılamaz; sergi ve geliştirme incelemeleri yalnızca `historical_demo` + salt okunur Top-K önizleme sınırında yürütülür ve model aktivasyonu yalnızca CLI üzerinden yapılabilir.

## İlgili PR ve Kaynaklar

- **PR:** PR #16 (Read-only model version catalog API), PR #21 (Historical import CLI), PR #32 (Hardening model governance & outcomes), PR #33 (`historical_demo` isolation), PR #38 (Model governance visibility & BFF/UI integration), PR #46 (Exhibition demo preview), PR #47 (Explainable Top-K demo preview)
- **Kaynak:** [`docs/operations/model-version-governance.md`](../operations/model-version-governance.md), [`docs/operations/historical-prediction-execution.md`](../operations/historical-prediction-execution.md), [`docs/operations/exhibition-deployment-guide.md`](../operations/exhibition-deployment-guide.md), [`backend/src/ChurnIntelligence.Api/Controllers/ModelVersionsController.cs`](../../backend/src/ChurnIntelligence.Api/Controllers/ModelVersionsController.cs), [`frontend/src/features/model-versions/components/model-versions-workspace.tsx`](../../frontend/src/features/model-versions/components/model-versions-workspace.tsx)
