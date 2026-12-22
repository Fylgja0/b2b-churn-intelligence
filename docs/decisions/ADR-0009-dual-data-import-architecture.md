# ADR-0009: İki Katmanlı Veri İçe Aktarma Mimarisi — Operasyonel `HistoricalImport` CLI ve Kiracı CSV İçe Aktarma API Ayrımı

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-15

## Bağlam

Platform iki farklı veri içe aktarma ihtiyacına yanıt verir:
1. **Operasyonel / Başlangıç Tohumlama:** İşlenmiş tarihsel veri setinin (`plans.csv`, `accounts.csv`, `subscriptions.csv`) ve pasif `ModelVersion` metadata'sının (`model_metadata.json`) veritabanına kontrollü biçimde yüklenmesi (PR #21).
2. **Kiracı Self-Servis Veri Yükleme (Onboarding):** Yetkili workspace kullanıcılarının kendi kiracıları (`X-Tenant-Id`) için `plans.csv`, `accounts.csv` ve `subscriptions.csv` dosyalarını web arayüzü ve HTTP API üzerinden doğrulayıp içe aktarabilmesi (PR #35, PR #36).

Bu iki akışın aynı uç noktada veya aynı yetki sınırında birleştirilmesi, hem HTTP API üzerinden global `ModelVersion` kataloğuna yazma riski doğuracak hem de dosya sistemi dizin bağımlılıklarını web katmanına taşıyacaktır.

## Karar

Veri içe aktarma sorumluluğu, ortak RFC-4180 CSV ayrıştırma ve kaynak yükleme bileşenlerini (`Rfc4180CsvReader`, `HistoricalSourceLoader`) paylaşan iki ayrı mekanizmaya bölünmüştür:

- **1. Operasyonel CLI (`ChurnIntelligence.HistoricalImport`, PR #21):**
  - Dizin tabanlı çalışır ve [`CliArguments.cs`](../../backend/tools/ChurnIntelligence.HistoricalImport/CliArguments.cs) üzerinden yalnızca şu seçenekleri destekler:
    - `--tenant-id <GUID>` (zorunlu)
    - `--source-dir <PATH>` (isteğe bağlı, varsayılan `ml/data/processed/tables`)
    - `--model-metadata <PATH>` (isteğe bağlı, varsayılan `ml/reports/modeling/final_model/model_metadata.json`)
    - `--artifact-path <PATH>` (isteğe bağlı)
    - `--apply` (isteğe bağlı; verilmezse varsayılan **dry-run** modunda çalışır)
    - `-h` / `--help`
  - Hesap/abonelik verilerine ek olarak pasif `ModelVersion` (`is_active = false`) kaydını da içe aktarır.
- **2. Kiracı Kapsamlı CSV İçe Aktarma API ve UI (`DataImportsController` / `ITenantDataImportService`, PR #35, PR #36):**
  - `POST /api/data-imports/preview` ve `POST /api/data-imports/apply` uçları `[RequireTenant]` ve `TenantWrite` (`owner`, `admin`, `analyst`) politikalarıyla korunur; Next.js BFF (`/api/data-imports/preview`, `/api/data-imports/apply`, `120_000 ms` zaman aşımı) ve `/data-imports` ekranıyla sunulur.
  - Akış tabanlı (`multipart/form-data`: `plansFile`, `accountsFile`, `subscriptionsFile`) çalışır; dosya başına `50_000` satır (`MaxRowsPerFile`) ve istek başına `10 MiB` (`MaxMultipartRequestBytes`) sınırları uygulanır.
  - **`preview` / `apply` ayrımı:** `preview` veritabanına yazmadan doğrulama, ilişki çözümleme, içe aktarılacak ve atlanacak kayıt raporunu döner; `apply` tek atomik işlemde yalnızca yeni kayıtları ekler, mevcut `Account` ve `Subscription` kayıtlarını koruyarak üzerine yazmaz (idempotent davranış).
  - **`ModelVersion` kapsam dışı:** Kiracı CSV API'si hiçbir koşulda `ModelVersion` kaydı oluşturmaz veya değiştirmez.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Global model kataloğu HTTP API yazmalarından izole edilir; kiracı kullanıcıları dosya sistemi erişimi olmadan self-servis CSV doğrulama ve atomik aktarım yapabilir; mevcut veriler yanlışlıkla ezilmez.
- **Ödünleşim:** Mevcut kayıtların toplu güncellenmesi (upsert) bu akışta desteklenmez; yalnızca yeni kayıt ekleme ve atlanan kayıt raporlaması yapılır. Ayrıca CLI ve HTTP akışları için ayrı operasyonel rehberler sürdürülür.

## Kaynaklar

- **PR:** PR #21 (`HistoricalImport` CLI), PR #35 (Tenant-aware CSV data import API), PR #36 (Tenant onboarding UI & live dashboard)
- **Kod ve Testler:** [`backend/tools/ChurnIntelligence.HistoricalImport/Program.cs`](../../backend/tools/ChurnIntelligence.HistoricalImport/Program.cs), [`backend/src/ChurnIntelligence.Api/Controllers/DataImportsController.cs`](../../backend/src/ChurnIntelligence.Api/Controllers/DataImportsController.cs), [`backend/src/ChurnIntelligence.Infrastructure/DataImports/TenantDataImportService.cs`](../../backend/src/ChurnIntelligence.Infrastructure/DataImports/TenantDataImportService.cs), [`backend/tests/ChurnIntelligence.Tests/DataImports/DataImportEndpointsTests.cs`](../../backend/tests/ChurnIntelligence.Tests/DataImports/DataImportEndpointsTests.cs), [`backend/tests/ChurnIntelligence.Tests/PostgreSql/TenantDataImportPostgreSqlTests.cs`](../../backend/tests/ChurnIntelligence.Tests/PostgreSql/TenantDataImportPostgreSqlTests.cs)
- **Dokümantasyon:** [`docs/operations/historical-data-import.md`](../operations/historical-data-import.md), [`docs/operations/tenant-data-import.md`](../operations/tenant-data-import.md)
