# Model Sürümü Yönetişimi ve Etkinleştirme

Bu belge, global `model_versions` kataloğunda model sürümü içe aktarma (import) ile etkinleştirme (promotion) sorumluluklarının ayrımını ve `ChurnIntelligence.ModelGovernance` CLI aracının kullanımını açıklar.

---

## 1. Amaç ve Sorumluluk Ayrımı

Platformda model yaşam döngüsü iki ayrı operasyonla yönetilir:

- **`ChurnIntelligence.HistoricalImport`:** Yeni bir `ModelVersion` kaydını global katalogda **`IsActive = false`** (pasif aday) olarak oluşturur veya aynı sürüm/SHA-256/metadata ile mevcut uyumlu kaydı yeniden kullanır. Import işlemi model sürümünü aktif hale getirmez ve mevcut aktif modeli değiştirmez.
- **`ChurnIntelligence.ModelGovernance`:** Doğrulanmış ve uygun bir model sürümünü açık, atomik ve kontrollü biçimde aktif hale getirir (promotion).

Önemli güvenlik ve kapsam kuralları:

- Promotion işlemi tenant bazlı değildir; global `model_versions` kataloğuna uygulanır.
- Global model aktivasyonunu değiştiren, tenant rollerine (`owner`, `admin`, `analyst`, `viewer`) açık bir REST API endpoint'i bulunmaz. İşlem yalnızca veritabanı yetkisine sahip güvenilir operatör tarafından CLI üzerinden gerçekleştirilir.

---

## 2. Promotion Uygunluk Koşulları

`ModelVersionPromotionService` yalnızca aşağıdaki kanonik doğrulama durumuna sahip modelleri promotion için kabul eder:

- **`validation_status == "validated"`**

Karşılaştırma büyük/küçük harf duyarlıdır (`StringComparison.Ordinal`). Aşağıdaki değerler promotion için **uygun değildir** ve reddedilir:

- `Validated` (büyük harf farkı)
- `passed`
- `prototype_historical_demo_candidate`
- Boş veya bilinmeyen diğer tüm değerler

CLI aracı `validation_status` alanını otomatik olarak değiştirmez; hedef modelin gerçekten doğrulanmış durumda olması gerekir.

---

## 3. CLI Kullanımı

### Yardım metnini görüntüleme

```bash
dotnet run --project backend/tools/ChurnIntelligence.ModelGovernance -- --help
```

### Model sürümünü etkinleştirme

```bash
dotnet run --project backend/tools/ChurnIntelligence.ModelGovernance -- \
  promote --version <VERSION> --confirm
```

- `--version <VERSION>`: Zorunludur. Global `model_versions` kataloğundaki benzersiz `model_version` değeridir.
- `--confirm`: Zorunludur. Bu parametre verilmeden CLI promotion işlemini iptal eder ve veritabanında hiçbir değişiklik yapmaz.
- CLI'nin ayrı bir dry-run komutu veya modu yoktur; `--confirm` eksikliği güvenli iptal mekanizmasıdır.
- Tenant ID argümanı istenmez.

---

## 4. Veritabanı Bağlantısı

CLI, bağlantı dizesini komut satırı argümanı olarak almaz ve terminal çıktısına yazdırmaz. Bağlantı bilgisi iki yoldan biriyle sağlanır:

1. **User Secrets:** `ConnectionStrings:DefaultConnection`
2. **Ortam değişkeni:** `ConnectionStrings__DefaultConnection`

```bash
export ConnectionStrings__DefaultConnection="Host=<host>;Port=5432;Database=<db_name>;Username=<user>;Password=<password>;SSL Mode=Require"
```

> [!CAUTION]
> Komut örneklerine, loglara veya Git deposuna hiçbir zaman gerçek bağlantı dizesi, parola veya secret yazmayın.

---

## 5. Promotion İşleminin Atomikliği ve Eşzamanlılık

`ModelVersionPromotionService.PromoteByVersionAsync` PostgreSQL üzerinde tek bir transaction içinde aşağıdaki adımları uygular:

1. Veritabanı transaction'ı başlatılır.
2. Sabit uygulama anahtarıyla PostgreSQL transaction-scoped advisory lock (`pg_advisory_xact_lock`) alınır. Böylece eşzamanlı promotion istekleri birbirini bekleyerek sırayla işlenir ve kilit transaction commit/rollback olduğunda otomatik serbest bırakılır.
3. Kilit altında hedef sürüm ve mevcut aktif model okunur.
4. Hedef sürümün varlığı ve `validation_status == "validated"` koşulu doğrulanır.
5. Hedef model zaten aktifse idempotent `AlreadyActive` sonucu döner ve veritabanı yazımı yapılmaz.
6. Önceki aktif model varsa önce pasif (`IsActive = false`) hale getirilip aynı transaction içinde kalıcılaştırılır.
7. Hedef model aktif (`IsActive = true`) hale getirilip kalıcılaştırılır.
8. Transaction commit edilir. Herhangi bir aşamada hata oluşursa transaction rollback olur ve önceki aktif model korunur.
9. Veritabanı katmanındaki `uq_model_versions_single_active` (`WHERE is_active = true`) unique partial index'i aynı anda en fazla bir aktif model bulunmasını son savunma katmanı olarak garanti eder.

---

## 6. Sonuç Durumları ve CLI Çıkış Kodları

`ModelVersionPromotionStatus` sonuç durumları:

- **`Promoted`:** Hedef model başarıyla aktif hale getirildi; önceki aktif sürüm (varsa) pasifleştirildi.
- **`AlreadyActive`:** Hedef model zaten aktifti; idempotent olarak değişiklik yapılmadı.
- **`NotFound`:** Verilen `version` değeri katalogda bulunamadı.
- **`NotEligible`:** Hedef modelin `validation_status` değeri `validated` olmadığı için promotion reddedildi.

CLI çıkış kodları:

- **`0`:** Başarılı promotion (`Promoted`) veya hedefin zaten aktif olması (`AlreadyActive`) ya da `--help` çıktısı.
- **`1`:** Geçersiz/eksik argüman, `--confirm` eksikliği, bağlantı yapılandırması eksikliği, bulunamayan sürüm (`NotFound`) veya uygun olmayan doğrulama durumu (`NotEligible`).
- **`2`:** Beklenmeyen promotion hatası (iç hata ayrıntıları veya bağlantı dizesi terminale sızdırılmaz).

---

## 7. Artifact Bütünlüğü ile İlişkisi

- **Import aşaması:** `ChurnIntelligence.HistoricalImport`, gerçek `.joblib` dosyasından SHA-256 hesaplar ve `ModelVersion.ArtifactSha256` alanına kaydeder.
- **Promotion aşaması:** `ModelVersionPromotionService` ve CLI aracı mevcut uygulamada artifact dosyasını diskten yeniden hash'lemez; yalnızca veritabanındaki model kaydının yaşam döngüsü durumunu yönetir.
- **Inference aşaması:** FastAPI servisi yüklediği `.joblib` dosyasının gerçek byte içeriğinden SHA-256 hesaplar ve `/v1/predict` yanıtında `artifact_sha256` olarak döndürür. .NET `PredictionRunExecutionService` her batch'te bu değeri aktif `ModelVersion.ArtifactSha256` ile karşılaştırır; uyuşmazlık varsa `PredictionRun` başarısız olur ve hiçbir tahmin kaydedilmez.

Bu nedenle operatör, bir sürümü promote etmeden önce hedef sürümün `.joblib` artifact dosyasının inference ortamında doğru konumda ve doğru içerikte bulunduğundan emin olmalıdır.

---

## 8. Yönetişim Durumu, Deneysel Değerlendirme ve Üretim Kabulü Ayrımı

Platformda üç kavram birbirinden ayrı tutulur:

1. **Model Yönetişim Durumu (`validation_status`):** Yalnızca kayıt defteri ve terfi iş akışını yönetir (`validated`, `prototype_historical_demo_candidate`, `unvalidated`). `validated` etiketi bağımsız dış doğrulama veya üretim kabulü anlamına **gelmez**.
2. **Deneysel Değerlendirme Kanıtı (Temporal Backtest):** Mevcut `1.0.0-prototype` adayı hesap-ayrık zamansal geri testte (`n = 710`, `129` pozitif) `Average Precision ≈ 0.1952` (dummy `0.1817`), `ROC-AUC ≈ 0.4927` (dummy `0.5000`) ve kalibrasyonsuz `Brier ≈ 0.1630` (dummy `0.1488`) vermiştir; ek olarak `2024-12-31` kohortu önceki deneylerde kullanıldığı için bağımsız dış hold-out niteliği taşımaz.
3. **Üretim Kabulü:** Mevcut model **deneysel prototip** statüsündedir; üretim müşteri kaybı kararları için kabul edilmiş değildir. Bu ayrım frontend `/model-versions` kataloğunda da açıkça gösterilir.

---

## 9. İlgili Belgeler

- [Tarihsel Veri ve Model İçe Aktarma](historical-data-import.md)
- [Tarihsel Tahmin Çalıştırma](historical-prediction-execution.md)
