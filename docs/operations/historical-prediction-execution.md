# Tarihsel Tahmin Çalıştırma (Historical Prediction Execution)

Bu doküman, `POST /api/prediction-runs/historical-simulation` endpoint'i üzerinden tarihsel churn simülasyonu başlatma akışını, yetkilendirme kurallarını, ML inference servis yapılandırmasını ve sonuçların mevcut `GET` endpoint'lerinden okunmasını açıklar.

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

## 3. Çalışma Akışı ve Batch Sınırı

1. Aktif `ModelVersion` (`is_active = true`) çözümlenir ve aktif tenant için `T0 = ObservationDate` tarihindeki uygun tarihsel kohort hazırlanır.
   - Aktif model yoksa: **`404 Not Found`** (`ProblemDetails`), `PredictionRun` oluşturulmaz.
   - Birden fazla aktif model varsa: **`409 Conflict`** (`ProblemDetails`), `PredictionRun` oluşturulmaz.
2. `PredictionRun` kaydı `status = "running"`, `run_type = "historical_simulation"`, `total_scored = 0` ve JSONB `run_config` metaverileri ile PostgreSQL'e kaydedilir.
3. Uygun abonelik sayısı `0` ise FastAPI servisine hiçbir HTTP isteği gönderilmez; çalışma doğrudan `status = "completed"`, `total_scored = 0` olarak tamamlanır.
4. Uygun kayıtlar varsa en fazla **`1000`** kayıtlık (`ChurnInferenceHttpClient.MaxBatchSize = 1000`) sıralı batch'ler halinde FastAPI `/v1/predict` endpoint'ine gönderilir (ilk sürümde paralel istek yapılmaz, boş batch gönderilmez). Örneğin 1.242 kayıt için sırasıyla `1000` ve `242` kayıtlık 2 istek yapılır.
5. Her yanıt için `model_version` birebir (büyük/küçük harf duyarlı) doğrulanır, tahmin sayısı ve `[0, 1]` sonlu olasılık aralığı kontrol edilir.
6. Olasılıklar `numeric(9,6)` hassasiyetine `MidpointRounding.AwayFromZero` politikasıyla yuvarlanır ve deterministik olarak sıralanır:
   1. Yuvarlanmış `churn_probability` azalan (`DESC`)
   2. Eşit olasılıklarda `subscription_id` artan (`ASC`)
   `rank_position` `1`'den başlayarak kesintisiz atanır.
7. Tüm `ChurnPrediction` kayıtları ve `PredictionRun` durumunun `completed` olarak güncellenmesi tek bir atomik `SaveChangesAsync` işlemi içinde PostgreSQL'e yazılır.

---

## 4. Run Status Değerleri ve Failed Run Davranışı

`prediction_runs.status` alanı şu değerleri alabilir:
- `pending`: Henüz başlamamış çalışma.
- `running`: ML inference ve/veya skorlama devam ediyor.
- `completed`: Tüm kohort başarıyla skorlandı ve tahminler kaydedildi (veya boş kohort `total_scored = 0` ile tamamlandı).
- `failed`: Inference, yanıt doğrulama, iptal (cancellation) veya kalıcılık aşamasında hata oluştu.

**Failed Run Veri Bütünlüğü ve HTTP Yanıtı:**
- Herhangi bir batch başarısız olursa (ör. 1. batch başarılı, 2. batch başarısız) veya son `SaveChangesAsync` başarısız olursa **hiçbir kısmi `ChurnPrediction` kaydı veritabanında bırakılmaz**.
- `PredictionRun` kaydı `status = "failed"`, `total_scored = 0`, `completed_at` dolu ve `error_message` alanında güvenli, okunabilir bir hata özeti (ham stack trace veya hassas bilgi olmadan) ile güncellenir.
- `PredictionRun` kaynağı oluşturulduğu için `POST /api/prediction-runs/historical-simulation` endpoint'i çalışma `completed` olsa da `failed` olsa da **`201 Created`** (ve `Location` başlığıyla `GET /api/prediction-runs/{id}` bağlantısı) döner. Gerçek terminal durum DTO içindeki `status`, `totalScored` ve `errorMessage` alanlarından okunur.

---

## 5. Örnek İstek ve Yanıtlar

### İstek

```bash
curl -i -X POST http://localhost:5277/api/prediction-runs/historical-simulation \
  -H "Authorization: Bearer <ACCESS_TOKEN>" \
  -H "X-Tenant-Id: <TENANT_ID>"
```

### Başarılı Çalışma Yanıtı (`201 Created`)

```json
{
  "id": "0195a1b2-c3d4-7000-8000-000000000001",
  "tenantId": "01950000-0000-7000-8000-000000000001",
  "modelVersionId": "01950000-0000-7000-8000-000000000010",
  "modelVersion": {
    "version": "1.0.0-prototype",
    "modelName": "gradient_boosting",
    "configurationKey": "balanced_gb_region_excluded",
    "targetName": "target_churn_365d",
    "calibrationMethod": "sigmoid",
    "scenario": "region_excluded",
    "validationStatus": "prototype_historical_demo_candidate",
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

### Başarısız Çalışma Yanıtı (`201 Created`, `status: "failed"`)

```json
{
  "id": "0195a1b2-c3d4-7000-8000-000000000002",
  "tenantId": "01950000-0000-7000-8000-000000000001",
  "modelVersionId": "01950000-0000-7000-8000-000000000010",
  "modelVersion": {
    "version": "1.0.0-prototype",
    "modelName": "gradient_boosting",
    "configurationKey": "balanced_gb_region_excluded",
    "targetName": "target_churn_365d",
    "calibrationMethod": "sigmoid",
    "scenario": "region_excluded",
    "validationStatus": "prototype_historical_demo_candidate",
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

---

## 6. Sonuçların Mevcut GET Endpoint'lerinden Okunması

Oluşturulan çalışma ve tahminler, mevcut tenant-scoped `TenantRead` (`owner`, `admin`, `analyst`, `viewer`) endpoint'lerinden okunabilir:

- **Çalışma listesi:** `GET /api/prediction-runs?page=1&pageSize=20&status=completed&runType=historical_simulation`
- **Çalışma detayı:** `GET /api/prediction-runs/{predictionRunId}`
- **Sıralı tahmin sonuçları:** `GET /api/prediction-runs/{predictionRunId}/predictions?page=1&pageSize=20`
- **Tekil tahmin detayı:** `GET /api/prediction-runs/{predictionRunId}/predictions/{predictionId}`
- **Kohort önizleme (skorlama yapmadan):** `GET /api/prediction-runs/historical-cohort/preview`
