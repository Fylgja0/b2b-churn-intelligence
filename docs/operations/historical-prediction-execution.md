# Tarihsel Tahmin Çalıştırma (Historical Prediction Execution)

Bu doküman, `POST /api/prediction-runs/historical-simulation` endpoint'i üzerinden tarihsel churn simülasyonu başlatma akışını, yetkilendirme kurallarını, ML inference servis yapılandırmasını ve sonuçların mevcut `GET` endpoint'lerinden okunmasını açıklar.

> [!NOTE]
> Hem `historical_simulation` hem de `historical_demo` akışları yalnızca modelin tarihsel gözlem tarihindeki (`ObservationDate`) geçmiş kohortu skorlar; güncel canlı müşteri portföyü üzerinde ileriye dönük (prospektif) tahmin çalıştırması yapmaz. Mevcut `1.0.0-prototype` modeli deneysel prototip statüsündedir ve üretim kabulü yoktur.

---

## 1. Endpoint Özeti

- **Yöntem ve Yol:** `POST /api/prediction-runs/historical-simulation`
- **İstek Gövdesi:** Gerekmez (isteğe bağlı/boş). Çalışmayı başlatan kullanıcı kimliği (`InitiatedByUserId`) yalnızca doğrulanmış JWT `sub` claim'inden alınır; istek gövdesinden kullanıcı kimliği kabul edilmez.
- **Zorunlu Başlıklar:**
  - `Authorization: Bearer <access_token>`
  - `X-Tenant-Id: <tenant_guid>`
- **Yetkilendirme Politikası (`TenantPolicies.TenantWrite`):**
  - İzin verilen roller: `owner`, `admin`, `analyst`
  - Reddedilen rol: `viewer` (`403 Forbidden`)
  - Erişilemeyen veya geçersiz tenant: `TenantResolutionMiddleware` tarafından `404 Not Found` / `400 Bad Request`

---

## 2. ML Inference Servisi Konfigürasyonu

.NET API, FastAPI ML inference servisine (`POST /v1/predict`) typed `IChurnInferenceClient` (`ChurnInferenceHttpClient`) üzerinden bağlanır. Servis adresi kod içine sabitlenmez; konfigürasyon veya ortam değişkeni ile sağlanır:

```bash
export MlInference__BaseAddress="http://127.0.0.1:8000"
export MlInference__TimeoutSeconds="30"
```

Veya `appsettings` / User Secrets içinde:

```json
{
  "MlInference": {
    "BaseAddress": "http://127.0.0.1:8000",
    "TimeoutSeconds": 30
  }
}
```

FastAPI servisini yerel geliştirme ortamında başlatmak için bkz. [`ml/api/README.md`](../../ml/api/README.md).

---

## 3. Çalışma Akışı, Artifact Bütünlüğü ve Batch Sınırı

1. Aktif `ModelVersion` (`is_active = true`) kaydı tek sorguda seçilir; modelin `Version`, `ValidationStatus` ve `ArtifactSha256` bilgileri aynı kayıt üzerinden alınarak aktif tenant için `T0 = ObservationDate` tarihindeki uygun tarihsel kohort hazırlanır.
   - Aktif model yoksa: **`404 Not Found`** (`ProblemDetails`), `PredictionRun` oluşturulmaz.
   - Birden fazla aktif model varsa veya aktif modelin `validation_status` değeri `"validated"` değilse (`ActiveModelNotValidated`): **`409 Conflict`** (`ProblemDetails`), `PredictionRun` oluşturulmaz.
   - Aktif model sürümünün nasıl seçildiği ve etkinleştirildiği için bkz. [Model Sürümü Yönetişimi](model-version-governance.md).
2. `PredictionRun` kaydı `status = "running"`, `run_type = "historical_simulation"`, `total_scored = 0` ve JSONB `run_config` metaverileri ile PostgreSQL'e kaydedilir.
3. Uygun abonelik sayısı `0` ise FastAPI servisine hiçbir HTTP isteği gönderilmez; çalışma doğrudan `status = "completed"`, `total_scored = 0` olarak tamamlanır.
4. FastAPI inference servisi başlangıçta `.joblib` artifact dosyasını diskten tek seferde byte dizisi olarak okur, bu byte içeriğinden lowercase 64 karakterlik SHA-256 özetini hesaplar ve aynı byte dizisini `joblib.load(BytesIO(...))` ile yükler. `/v1/predict` yanıtı üst seviyede `model_version`, `artifact_sha256` ve `predictions` alanlarını döndürür (`/health` endpoint sözleşmesi değiştirilmemiştir ve `artifact_sha256` içermez).
5. Uygun kayıtlar en fazla **`1000`** kayıtlık (`ChurnInferenceHttpClient.MaxBatchSize = 1000`) sıralı batch'ler halinde FastAPI `/v1/predict` endpoint'ine gönderilir (paralel istek yapılmaz, boş batch gönderilmez). Örneğin 1.242 kayıt için sırasıyla `1000` ve `242` kayıtlık 2 istek yapılır.
6. .NET her batch yanıtında sırasıyla şu doğrulamaları uygular:
   - `model_version` değerinin aktif model sürümüyle birebir ve büyük/küçük harf duyarlı (`StringComparison.Ordinal`) eşleşmesi.
   - `artifact_sha256` değerinin geçerli 64 karakterlik lowercase hexadecimal (`[0-9a-f]{64}`) formatında olması.
   - `artifact_sha256` değerinin aktif `ModelVersion.ArtifactSha256` özetiyle birebir (`StringComparison.Ordinal`) eşleşmesi.
   - Dönen tahmin sayısının gönderilen batch boyutuyla eşleşmesi ve her `churn_probability` değerinin `[0, 1]` aralığında sonlu bir sayı olması.
7. Tüm batch'ler başarıyla doğrulanana kadar tahminler yalnızca bellekte tutulur ve veritabanına yazılmaz.
8. Olasılıklar `numeric(9,6)` hassasiyetine `MidpointRounding.AwayFromZero` politikasıyla yuvarlanır ve deterministik olarak sıralanır:
   1. Yuvarlanmış `churn_probability` azalan (`DESC`)
   2. Eşit olasılıklarda `subscription_id` artan (`ASC`)
   `rank_position` `1`'den başlayarak kesintisiz atanır.
9. Bütün batch'ler başarıyla doğrulandığında tüm `ChurnPrediction` kayıtları ve `PredictionRun` durumunun `completed` olarak güncellenmesi tek bir atomik `SaveChangesAsync` işlemi içinde PostgreSQL'e yazılır.

### Örnek FastAPI `/v1/predict` Yanıtı

Aşağıdaki JSON çıktısındaki `artifact_sha256` değeri yalnızca biçimi göstermek için kullanılan temsili bir 64 karakterlik test özetidir:

```json
{
  "model_version": "1.0.0-prototype",
  "artifact_sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
  "predictions": [
    { "churn_probability": 0.234567 },
    { "churn_probability": 0.781234 }
  ]
}
```

---

## 4. Run Status Değerleri ve Failed Run Davranışı

`prediction_runs.status` alanı şu değerleri alabilir:
- `pending`: Henüz başlamamış çalışma.
- `running`: ML inference ve/veya skorlama devam ediyor.
- `completed`: Tüm kohort başarıyla skorlandı ve tahminler kaydedildi (veya boş kohort `total_scored = 0` ile tamamlandı).
- `failed`: Inference, yanıt doğrulama (`model_version` veya `artifact_sha256` uyuşmazlığı dahil), iptal (cancellation) veya kalıcılık aşamasında hata oluştu.

**Failed Run Veri Bütünlüğü ve HTTP Yanıtı:**
- Herhangi bir batch'te HTTP hatası, `model_version` uyuşmazlığı, `artifact_sha256` uyuşmazlığı veya son `SaveChangesAsync` hatası oluşursa — **1. batch başarılı olup sonraki batch başarısız olsa dahi** — ilk batch'in tahminleri dahil **hiçbir kısmi `ChurnPrediction` kaydı veritabanında bırakılmaz**.
- `PredictionRun` kaydı `status = "failed"`, `total_scored = 0`, `completed_at` dolu ve `error_message` alanında güvenli, okunabilir bir hata özeti (ham stack trace, dosya yolu veya hassas bilgi olmadan) ile güncellenir.
- `PredictionRun` kaynağı oluşturulduğu için `POST /api/prediction-runs/historical-simulation` endpoint'i çalışma `completed` olsa da `failed` olsa da **`201 Created`** (ve `Location` başlığıyla `GET /api/prediction-runs/{id}` bağlantısı) döner. Gerçek terminal durum DTO içindeki `status`, `totalScored` ve `errorMessage` alanlarından okunur.

---

## 5. Örnek İstek ve Yanıtlar

### İstek

```bash
curl -i -X POST http://127.0.0.1:8080/api/prediction-runs/historical-simulation \
  -H "Authorization: Bearer <ACCESS_TOKEN>" \
  -H "X-Tenant-Id: <TENANT_ID>"
```

### Varsayımsal `validated` Model İçin Başarılı Çalışma Yanıtı Sözleşme Örneği (`201 Created`)

```json
{
  "id": "0195a1b2-c3d4-7000-8000-000000000001",
  "tenantId": "01950000-0000-7000-8000-000000000001",
  "modelVersionId": "01950000-0000-7000-8000-000000000010",
  "modelVersion": {
    "version": "<VALIDATED_MODEL_VERSION>",
    "modelName": "<MODEL_NAME>",
    "configurationKey": "<CONFIGURATION_KEY>",
    "targetName": "target_churn_365d",
    "calibrationMethod": "<CALIBRATION_METHOD>",
    "scenario": "<SCENARIO>",
    "validationStatus": "validated",
    "isActive": true
  },
  "runType": "historical_simulation",
  "observationDate": "2024-12-31",
  "status": "completed",
  "totalScored": 1242,
  "errorMessage": null,
  "startedAt": "2026-12-09T11:00:00Z",
  "completedAt": "2026-12-09T11:00:02Z",
  "createdAt": "2026-12-09T11:00:00Z"
}
```

### Varsayımsal `validated` Model İçin Başarısız Çalışma Yanıtı Sözleşme Örneği (`201 Created`, `status: "failed"`)

```json
{
  "id": "0195a1b2-c3d4-7000-8000-000000000002",
  "tenantId": "01950000-0000-7000-8000-000000000001",
  "modelVersionId": "01950000-0000-7000-8000-000000000010",
  "modelVersion": {
    "version": "<VALIDATED_MODEL_VERSION>",
    "modelName": "<MODEL_NAME>",
    "configurationKey": "<CONFIGURATION_KEY>",
    "targetName": "target_churn_365d",
    "calibrationMethod": "<CALIBRATION_METHOD>",
    "scenario": "<SCENARIO>",
    "validationStatus": "validated",
    "isActive": true
  },
  "runType": "historical_simulation",
  "observationDate": "2024-12-31",
  "status": "failed",
  "totalScored": 0,
  "errorMessage": "ML inference service returned HTTP 503.",
  "startedAt": "2026-12-09T11:05:00Z",
  "completedAt": "2026-12-09T11:05:01Z",
  "createdAt": "2026-12-09T11:05:00Z"
}
```

> **Not:** Yukarıdaki örnekler yalnızca `historical_simulation` endpoint'inin `PredictionRunDto` sözleşmesini göstermek amacıyla **varsayımsal yer tutucularla** verilmiştir. Depodaki mevcut model artifact'ı (`version: "1.0.0-prototype"`, `configurationKey: "balanced_gb_region_excluded"`, `validationStatus: "prototype_historical_demo_candidate"`) doğrulanmış bir üretim modeli değildir; bu nedenle `historical_simulation` için promote edilemez ve yalnızca Bölüm 7'de açıklanan `historical_demo` modunda (`isActive: false`) çalıştırılabilir.

---

## 6. Sonuçların Mevcut GET Endpoint'lerinden Okunması ve İlgili Belgeler

Oluşturulan çalışma ve tahminler, mevcut tenant-scoped `TenantRead` (`owner`, `admin`, `analyst`, `viewer`) endpoint'lerinden okunabilir:

- **Çalışma listesi:** `GET /api/prediction-runs?page=1&pageSize=20&status=completed&runType=historical_simulation`
- **Çalışma detayı:** `GET /api/prediction-runs/{predictionRunId}`
- **Sıralı tahmin sonuçları (arama, olasılık filtresi ve sıralama destekli):** `GET /api/prediction-runs/{predictionRunId}/predictions?page=1&pageSize=20`
- **Tekil tahmin detayı:** `GET /api/prediction-runs/{predictionRunId}/predictions/{predictionId}`
- **Doğrulanmış kohort önizleme (skorlama yapmadan):** `GET /api/prediction-runs/historical-cohort/preview`
- **Tarihsel prototip demo önizleme ve çalıştırma (`Development` veya `Exhibition` + açık konfigürasyon):** `GET /api/prediction-runs/historical-demo/preview` (`TenantRead`) ve `POST /api/prediction-runs/historical-demo` (`TenantWrite`)
- **Tamamlanmış `historical_demo` için salt okunur Top-K öneri önizlemesi:** `GET /api/prediction-runs/{predictionRunId}/recommendations/preview?capacityPct=5|10|15|20` (`TenantRead`, veritabanına yazmaz)

İlgili operasyon belgeleri:
- [Model Sürümü Yönetişimi](model-version-governance.md)
- [Müdahale Karar Motoru ve Yaşam Döngüsü](intervention-decision-workflow.md)
- [Tahmin Sonuçlarının Kaydedilmesi ve Gözlem Penceresi](prediction-outcome-management.md)
- [Proje Sergisi (Exhibition) Kullanım Rehberi](exhibition-demo-runbook.md)

---

## 7. Tarihsel Prototip Demo Modu (`Development` ve `Exhibition`)

Üretim için doğrulanmamış prototip modellerin (`validation_status = "prototype_historical_demo_candidate"`) geliştirme ve sergi ortamlarında güvenle gösterilebilmesi için, standart doğrulamalı tarihsel simülasyondan tamamen izole edilmiş bir **Tarihsel Prototip Demo** akışı bulunur:

- **Doğrulanmış Tarihsel Simülasyon (`historical_simulation`):** Yalnızca `IsActive = true` ve `ValidationStatus = "validated"` olan tek bir aktif model sürümünü kabul eder. Etkin bir doğrulanmış model yoksa pasif prototip adaylarına sessizce düşmez.
- **Tarihsel Prototip Demo (`historical_demo`):** Yalnızca `ASPNETCORE_ENVIRONMENT` değeri `Development` veya `Exhibition` iken **ve** `PredictionRuns:EnableHistoricalDemo=true` (varsayılan `false`) aynı anda sağlandığında etkinleşir (`Production`/`Staging`'de kod seviyesinde engellidir). Yalnızca `IsActive = false` ve `ValidationStatus = "prototype_historical_demo_candidate"` olan tek bir pasif prototip adayını seçer; modeli hiçbir zaman aktif (`IsActive = true`) yapmaz.
- **Neden Prototip Modeller Terfi Ettirilmez:** `1.0.0-prototype` gibi prototip modeller bağımsız tutma (holdout) veya güncel üretim verisi üzerinde doğrulanmadığı için model yönetişim kuralları (`ModelValidationStatuses.IsPromotionEligible`) yalnızca `"validated"` durumundaki modellerin üretime terfi etmesine izin verir.
- **Operasyonel İş Akışlarından İzolasyon ve Salt Okunur Önizleme:** Tamamlanmış `historical_demo` çalıştırmalarının tahmin skorları gösterim amacıyla incelenebilir ve `GET /api/prediction-runs/{predictionRunId}/recommendations/preview` ucu üzerinden salt okunur Top-K müdahale önerisi önizlemesi (`%5`, `%10`, `%15`, `%20`) üretilebilir. Buna karşılık `InterventionDecisionService`, `InterventionEventService` ve `PredictionOutcomeService` hem `RunType == "historical_demo"` olan çalıştırmaları hem de `ValidationStatus != "validated"` olan modellerle üretilen çalıştırmaları HTTP `409 Conflict` ile reddeder; böylece prototip skorları veritabanındaki operasyonel müdahale önerilerine veya gerçek tahmin sonuç kayıtlarına asla karışmaz.
