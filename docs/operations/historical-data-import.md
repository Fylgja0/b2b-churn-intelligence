# Tarihsel Veri ve Model İçe Aktarma (Historical Data Import)

## 1. Amaç ve Kapsam

`ChurnIntelligence.HistoricalImport`, geliştirici ve operasyon kullanımı için tasarlanmış bir **.NET 10 konsol bakım aracıdır**. Herkese açık bir CSV yükleme API endpoint'i sunmak yerine, temizlenmiş tarihsel veri tablolarını ve prototip model sürümü kaydını kontrollü, doğrulanmış ve tekrar çalıştırılabilir (idempotent) biçimde PostgreSQL veritabanına aktarır.

Araç şu kayıtları işler:
- **Tenant kapsamlı:** `Account` ve `Subscription` kayıtları (belirtilen aktif `--tenant-id` için).
- **Global katalog:** `ModelVersion` kaydı (`model_metadata.json` ve gerçek `.joblib` artifact dosyasının SHA-256 özetiyle).

> [!IMPORTANT]
> Bu araç yalnızca tarihsel temel veri (`Account`, `Subscription`) ve global model sürümü (`ModelVersion`) kaydını oluşturur. **Tahmin (`PredictionRun` / `ChurnPrediction`) çalıştırmaz**, ML inference HTTP servisi değildir ve veritabanı migration'ı çalıştırmaz.

---

## 2. Kaynak Dosyaların Konumu

Varsayılan olarak araç depo kök dizinini otomatik bulur ve şu yolları kullanır:

- Temizlenmiş hesaplar: `ml/data/processed/tables/accounts.csv` (2.000 satır)
- Temizlenmiş abonelikler: `ml/data/processed/tables/subscriptions.csv` (2.000 satır)
- Plan eşleştirme tablosu: `ml/data/processed/tables/plans.csv` (4 satır; yalnızca `plan_id` → `plan_name` eşleştirmesi için kullanılır, ayrı tablo oluşturulmaz)
- Model metadata: `ml/reports/modeling/final_model/model_metadata.json`
- Model artifact: `model_metadata.json` içindeki `artifact_relative_path` (`ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib`)

`invoices.csv` ve `payments.csv` bu araç tarafından içe aktarılmaz.

---

## 3. Veritabanı Yapılandırması

Araç bağlantı dizesini komut satırı argümanı olarak kabul etmez, konsola veya hata çıktılarına yazmaz. Bağlantı bilgisi iki yoldan biriyle sağlanır:

1. **User Secrets (önerilen yerel yöntem):** Araç, `ChurnIntelligence.Api` projesiyle aynı `UserSecretsId` değerini paylaşır. API projesinde ayarlanan `ConnectionStrings:DefaultConnection` otomatik olarak okunur.
2. **Ortam değişkeni:** `ConnectionStrings__DefaultConnection` ortam değişkeni ayarlanabilir.

```bash
export ConnectionStrings__DefaultConnection="Host=<host>;Port=5432;Database=<db_name>;Username=<user>;Password=<password>;SSL Mode=Require"
```

> [!CAUTION]
> Komut örneklerine veya Git deposuna hiçbir zaman gerçek bağlantı dizesi, parola veya secret yazmayın. Aracı çalıştırmadan önce ilgili veritabanında EF Core migration'larının uygulanmış olması gerekir.

---

## 4. Tenant ID Kullanımı

- `--tenant-id <GUID>` zorunludur.
- Araç içe aktarma öncesinde belirtilen kiracının veritabanında mevcut olduğunu ve durumunun `active` olduğunu doğrular.
- Tüm `Account` ve `Subscription` kayıtları `ITenantContextSetter` ve `AppDbContext` global query filter / yazma izolasyonu mekanizmaları üzerinden yalnızca hedef kiracıya yazılır.
- `ModelVersion` global bir katalog entity'sidir; tüm kiracılar tarafından okunabilir.

---

## 5. Dry-Run ve `--apply` Farkı

- **Dry-run (varsayılan):** `--apply` parametresi verilmediğinde araç tüm CSV dosyalarını, tarih/sayı biçimlerini, referans bütünlüğünü, model metadata/feature sırasını ve artifact SHA-256 özetini doğrular; veritabanındaki mevcut kayıtları okur ancak **hiçbir yazma işlemi yapmaz**. Eklenecek, mevcut ve atlanacak kayıt sayılarını raporlar.
- **Apply (`--apply`):** Tüm ön doğrulamalar geçtikten sonra yeni `Account`, `Subscription` ve (gerekiyorsa) `ModelVersion` kayıtlarını **tek bir veritabanı transaction'ı içinde atomik olarak** yazar. Herhangi bir aşamada hata oluşursa transaction geri alınır (rollback) ve kısmi kayıt bırakılmaz.

---

## 6. Örnek Komutlar

### Yardım metnini görüntüleme
```bash
dotnet run --project backend/tools/ChurnIntelligence.HistoricalImport -- --help
```

### Dry-run çalıştırma (veritabanına yazmadan doğrulama ve özet rapor)
```bash
dotnet run --project backend/tools/ChurnIntelligence.HistoricalImport -- \
  --tenant-id 01950000-0000-7000-8000-000000000001
```

### Gerçek içe aktarma (`--apply`)
```bash
dotnet run --project backend/tools/ChurnIntelligence.HistoricalImport -- \
  --tenant-id 01950000-0000-7000-8000-000000000001 \
  --apply
```

### Özel kaynak dizini veya artifact yolu ile çalıştırma
```bash
dotnet run --project backend/tools/ChurnIntelligence.HistoricalImport -- \
  --tenant-id 01950000-0000-7000-8000-000000000001 \
  --source-dir /yol/tables \
  --model-metadata /yol/model_metadata.json \
  --artifact-path /yol/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib \
  --apply
```

---

## 7. Atlanan Kayıtlar ve Nedenleri

Kaynak veride zorunlu tarih alanı boş olan iki bilinen kayıt bulunur:

- **`A000030` (`accounts.csv`):** `created_at` alanı boş olduğu için tahmin yürütülmez ve içe aktarma dışında bırakılır.
- **`S000030` (`subscriptions.csv`):** `started_at` alanı boş olduğu ve atlanan `A000030` hesabına bağlı olduğu için içe aktarma dışında bırakılır.

Sonuç olarak 2.000 hesap satırından **1.999 hesap**, 2.000 abonelik satırından **1.999 abonelik** içe aktarılır. Boş olmayan ancak geçersiz biçimli tarihler istisna kapsamında değerlendirilmez ve işlemi hata ile durdurur.

---

## 8. Tekrar Çalıştırma (Idempotency) ve Model Sürümü Davranışı

- Aynı tenant için araç tekrar çalıştırıldığında mevcut `ExternalAccountId` ve `ExternalSubscriptionId` kayıtları tespit edilir, **güncellenmez veya üzerine yazılmaz**; yalnızca eksik olan yeni kayıtlar eklenir.
- Mevcut bir aboneliğin bağlı olduğu hesap, kaynak CSV'deki hesap eşleşmesiyle çelişiyorsa işlem hata vererek durdurulur.
- Yeni `ModelVersion` kayıtları global katalogda **`IsActive = false`** (pasif aday) olarak oluşturulur; import işlemi model sürümünü aktif hale getirmez.
- Katalogda başka bir aktif model sürümü zaten varsa korunur; yeni bir modelin import edilmesi mevcut aktif modeli devre dışı bırakmaz veya değiştirmez.
- Aynı model sürümü, gerçek artifact dosyasından hesaplanan aynı SHA-256 özeti ve uyumlu metadata ile yeniden import edilirse mevcut kayıt değiştirmeden yeniden kullanılır (`ReusedExisting`) ve mevcut `IsActive` durumu olduğu gibi korunur. Farklı bir SHA-256 veya çelişen metadata tespit edilirse üzerine yazılmaz ve işlem hata ile durdurulur.
- Model içe aktarma (import) ile model etkinleştirme (promotion) birbirinden ayrı operasyonlardır. Pasif aday bir model sürümünü etkinleştirmek için bkz. [Model Sürümü Yönetişimi](model-version-governance.md).

---

## 9. Model Artifact Yönetimi (Yerel ve Üretim Ortamları)

- `.joblib` model dosyaları `.gitignore` kapsamındadır ve Git deposuna eklenmez.
- Yerel geliştirme ortamında model artifact dosyası `ml/` eğitim pipeline'ı çalıştırılarak `ml/artifacts/models/final/` altında oluşturulur (veya `--artifact-path` ile yerel bir kopyası gösterilir).
- Araç, `ModelVersion.ArtifactLocation` alanına makineye özgü mutlak dosya yolunu değil, metadata'daki göreli konumu (`artifact_relative_path`) kaydeder ve SHA-256 özetini gerçek dosya içeriğinden hesaplar.
- **Gerçek/üretim dağıtımlarında** yerel dosya sistemi yolu yerine sürüm kontrollü bir **object storage** (örn. S3, GCS, Azure Blob Storage) konumu ve ilgili kimlik doğrulama/indirme mekanizması kullanılmalıdır.
