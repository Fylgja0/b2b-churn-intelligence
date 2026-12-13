# ADR-0006: Model Yönetişimi, Yalnızca `validated` Promotion ve Prototip Güvenlik Sınırları

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-11

## Bağlam

Depodaki `1.0.0-prototype` modeli (`validation_status = "prototype_historical_demo_candidate"`), bağımsız bir dış holdout veya canlı üretim verisi üzerinde doğrulanmamıştır. Prototip bir modelin yanlışlıkla aktif üretim modeli haline getirilmesi veya ürettiği demo skorların gerçek müşteri müdahale ve sonuç kayıtlarına karışması operasyonel risk taşır.

## Karar

- **Pasif İçe Aktarma:** `HistoricalImport` CLI yeni model sürümlerini her zaman `is_active = false` olarak içe aktarır.
- **Sıkı Promotion Kuralı (`ModelGovernance` CLI):** Yalnızca `validation_status = "validated"` olan bir model sürümü aktif hale getirilebilir (`ModelValidationStatuses.IsPromotionEligible`). Veritabanında kısmi benzersiz indeks (`uq_model_versions_single_active`) ile aynı anda en fazla bir aktif model bulunması garanti edilir.
- **Doğrulanmış Simülasyon vs Geliştirme Demosu:**
  - `POST /api/prediction-runs/historical-simulation` yalnızca `is_active = true` ve `validation_status = "validated"` olan aktif modeli kabul eder (aksi halde `404` / `409 ActiveModelNotValidated`).
  - `POST /api/prediction-runs/historical-demo` varsayılan olarak kapalıdır; yalnızca `ASPNETCORE_ENVIRONMENT=Development` ve `PredictionRuns__EnableHistoricalDemo=true` birlikte sağlandığında pasif prototip adayını (`is_active = false`) aktif etmeden çalıştırır.
- **Operasyonel Yazma Koruması:** `historical_demo` veya `validation_status != "validated"` çalıştırmaları üzerinde müdahale önerisi üretme, atama, durum geçişi, olay kaydı ve `PredictionOutcome` kaydı backend tarafından `409 Conflict` (`NonOperationalPredictionRun`) ile reddedilir.

## Gerekçe

- Geliştirme ve sunum ortamında uçtan uca tahmin akışının gösterilebilmesi sağlanırken, normal backend API iş akışlarındaki model yönetişimi (`ModelGovernance` yalnızca `validated` model promotion) ve operasyonel yazma kontrolleri (`NonOperationalPredictionRun` `409 Conflict` reddi) sayesinde doğrulanmamış prototiplerin üretim veya gerçek operasyonel kararlara karışması engellenir.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Güçlü model yönetişim kapıları, denetlenebilir promotion süreci ve üretim güvenliği.
- **Ödünleşim:** Bağımsız veride doğrulanmış (`validated`) yeni bir model eklenene kadar `historical_simulation` çalıştırılamaz; geliştirme incelemeleri yalnızca `historical_demo` sınırında yürütülür.

## İlgili PR ve Kaynaklar

- **PR:** PR #21 (Historical import CLI), PR #32 (Hardening model governance & outcomes), PR #33 (`historical_demo` isolation)
- **Kaynak:** [`docs/operations/model-version-governance.md`](../operations/model-version-governance.md), [`docs/operations/historical-prediction-execution.md`](../operations/historical-prediction-execution.md)
