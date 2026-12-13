# B2B Churn Intelligence — FastAPI ML Inference Servisi

Bu servis, [`FinalChurnPredictor`](../src/models/inference.py) inference sözleşmesini HTTP üzerinden sunan bağımsız ve stateless bir FastAPI uygulamasıdır. Veritabanı bağlantısı, tenant çözümleme, kimlik doğrulama, yetkilendirme veya Top-K müdahale kuralları içermez; bu sorumluluklar .NET API katmanında yönetilir.

## 1. Sorumluluk Sınırları

- Yalnızca eğitilmiş model artifact'ını belleğe yükler ve `POST /v1/predict` üzerinden kalibre churn olasılığı üretir.
- Her tahmin yanıtında `model_version` ile birlikte yüklenen `.joblib` dosyasının 64 karakterlik küçük harfli SHA-256 özetini (`artifact_sha256`) döndürür; .NET API katmanı bu değerleri kayıtlı `ModelVersion` metadata'sıyla karşılaştırarak bütünlük doğrulaması yapar.
- Tenant verisi, kullanıcı oturumu, PostgreSQL erişimi veya müdahale yaşam döngüsü barındırmaz.

## 2. Kurulum

### Yalnızca inference runtime bağımlılıkları (önerilen / Docker uyumlu)

`ml/api/requirements.txt` dosyası yalnızca FastAPI inference çalışması için gereken paketleri içerir ve `model_metadata.json` ile uyumlu sürümleri sabitler (`scikit-learn==1.9.1`, `joblib==1.6.0`):

```bash
python3 -m venv .venv
.venv/bin/pip install -r ml/api/requirements.txt
```

### Geliştirme ve test ortamı (tüm ML + API bağımlılıkları)

`pytest` ve ML pipeline araçlarını da kurmak için:

```bash
.venv/bin/pip install -r ml/requirements.txt
```

> **Not:** `ml/api/Dockerfile`, eğitim ve EDA bağımlılıklarını imaja dahil etmeden pickle uyumluluğunu korumak için `ml/api/probability_calibration_experiment_shim.py` dosyasını `/app/ml/src/models/probability_calibration_experiment.py` yoluna kopyalar.

## 3. Model Artifact'ı ve Yaşam Döngüsü

Servis varsayılan olarak aşağıdaki yerel dosyaları kullanır:

- **Model artifact'ı:** `ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib`
- **Model metadata:** `ml/reports/modeling/final_model/model_metadata.json`

`.joblib` binary dosyası `.gitignore` nedeniyle Git deposunda yer almaz; servisi çalıştırmadan önce yerel ortamda mevcut olmalıdır (üretmek için `python -m ml.src.models.build_final_model`).

Farklı yollar tanımlamak için aşağıdaki ortam değişkenleri kullanılır:

| Değişken | Açıklama |
| --- | --- |
| `CHURN_MODEL_ARTIFACT_PATH` | `.joblib` model artifact dosya yolu |
| `CHURN_MODEL_METADATA_PATH` | `model_metadata.json` dosya yolu |

### Yükleme Yaşam Döngüsü

Model, FastAPI `lifespan` başlatma aşamasında bir kez yüklenir ve `.joblib` dosyasının SHA-256 özeti hesaplanarak bellekte tutulur. Sonraki tüm istekler bellekteki `FinalChurnPredictor` örneğini kullanır. Model dosyası eksikse veya yükleme sırasında hata oluşursa servis süreç olarak ayakta kalır; ancak `/health` (`status: "degraded"`) ve `/v1/predict` endpoint'leri `503 Service Unavailable` döndürür.

## 4. Servisi Başlatma

Proje kök dizininden:

```bash
.venv/bin/uvicorn ml.api.main:app --host 127.0.0.1 --port 8000
```

Docker Compose ile çalıştırıldığında `ml-inference` servisi yalnızca dahili Docker ağı üzerinden `8000` portunda dinler ve dışarıya port açmaz (bkz. [`docs/operations/runtime-and-docker-deployment.md`](../../docs/operations/runtime-and-docker-deployment.md)).

## 5. Endpoint Sözleşmeleri

### `GET /health`

Servisin ve belleğe yüklenmiş modelin durumunu döner:

```bash
curl -s http://127.0.0.1:8000/health
```

Başarılı yanıt (`200 OK`):

```json
{
  "status": "ok",
  "model_loaded": true,
  "model_version": "1.0.0-prototype",
  "target": "target_churn_365d",
  "error": null
}
```

Model yüklü değilse `503 Service Unavailable` ile `status: "degraded"`, `model_loaded: false` ve `error` açıklaması döner.

### `POST /v1/predict`

Tek bir istekte **en az 1, en fazla 1000 kayıt** (`MAX_BATCH_SIZE = 1000`) kabul eder. Her kayıt tam olarak aşağıdaki **6 özelliği** katı tip kurallarıyla içermelidir:

1. `segment`: Boş/sadece boşluk olmayan metin (`StrictStr`, en fazla 64 karakter)
2. `acquisition_channel`: Boş/sadece boşluk olmayan metin (`StrictStr`, en fazla 64 karakter)
3. `account_age_days_at_t0`: Negatif olmayan tam sayı (`StrictInt`, `>= 0`; float ve boolean reddedilir)
4. `subscription_tenure_days_at_t0`: Negatif olmayan tam sayı (`StrictInt`, `>= 0`; float ve boolean reddedilir)
5. `subscription_start_month`: `1` ile `12` arasında tam sayı (`StrictInt`)
6. `plan_name`: Boş/sadece boşluk olmayan metin (`StrictStr`, en fazla 64 karakter)

`ConfigDict(extra="forbid")` ayarı nedeniyle bilinmeyen ek alanlar ile `subscription_id`, `account_id`, `region`, `target_churn_365d` gibi kimlik/hedef alanları reddedilir.

Örnek istek:

```bash
curl -s -X POST http://127.0.0.1:8000/v1/predict \
  -H "Content-Type: application/json" \
  -d '{
    "records": [
      {
        "segment": "enterprise",
        "acquisition_channel": "referral",
        "account_age_days_at_t0": 730,
        "subscription_tenure_days_at_t0": 450,
        "subscription_start_month": 3,
        "plan_name": "Growth"
      }
    ]
  }'
```

Örnek yanıt (`200 OK`):

```json
{
  "model_version": "1.0.0-prototype",
  "artifact_sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
  "predictions": [
    {
      "churn_probability": 0.234567
    }
  ]
}
```

> **Not:** Yukarıdaki `artifact_sha256` ve `churn_probability` değerleri yalnızca `PredictResponse` şemasını göstermek için örneklenmiştir; gerçek artifact hash'i veya model çıktısı değildir. `PredictResponse` şemasında `artifact_sha256` zorunludur.

### Hata Davranışları

| HTTP Kodu | Durum |
| --- | --- |
| `422 Unprocessable Entity` | Eksik/fazla alan, geçersiz tip (ör. tam sayı yerine float/boolean), 64 karakteri aşan veya boşluktan ibaret metin, boş `records` listesi ya da `1000` kayıt sınırının aşılması |
| `503 Service Unavailable` | Model artifact'ı yüklenmemiş veya başlatma sırasında hata oluşmuş (`detail: "Model is currently unavailable."`) |
| `500 Internal Server Error` | Inference çalıştırma hatası, geçersiz olasılık üretimi veya tahmin sayısı uyuşmazlığı (`detail: "Model inference failed due to an internal error."`) |

## 6. Testler

FastAPI testleri mock estimator kullandığı için yerel `.joblib` artifact'ına ihtiyaç duymaz:

```bash
.venv/bin/pytest ml/api/tests/test_api.py -v
```

Tüm ML ve API testlerini birlikte çalıştırmak için:

```bash
.venv/bin/pytest ml/tests ml/api/tests -v
```

## 7. Prototip Sınırlamaları ve İlgili Dokümanlar

- Kullanılan model `T0 = 2024-12-31`, `cutoff = 2025-12-31` tarihsel kohortu üzerinde eğitilmiş prototip bir `target_churn_365d` adayıdır (`1.0.0-prototype`, `region_excluded`, sigmoid kalibrasyonlu). Bağımsız dış holdout veya canlı üretim müşteri verisiyle doğrulanmış değildir.
- ML deneyleri ve temporal backtest sonuçları için: [`ml/README.md`](../README.md)
- .NET API tarafındaki tarihsel tahmin yürütme ve SHA-256 doğrulama akışı için: [`docs/operations/historical-prediction-execution.md`](../../docs/operations/historical-prediction-execution.md)
