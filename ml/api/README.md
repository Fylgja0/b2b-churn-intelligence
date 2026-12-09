# B2B Churn Intelligence — FastAPI ML Inference Servisi

Bu servis, mevcut `FinalChurnPredictor` (`ml/src/models/inference.py`) inference sözleşmesini HTTP üzerinden sunan bağımsız, stateless bir FastAPI uygulamasıdır. Veritabanı bağlantısı, tenant çözümleme, kimlik doğrulama veya Top-K müdahale kuralları içermez; bu sorumluluklar .NET API katmanında yönetilir.

## 1. Kurulum

Proje kök dizininde mevcut Python sanal ortamını (`.venv`) kullanarak bağımlılıkları yükleyin:

```bash
.venv/bin/pip install -r ml/requirements.txt
```

## 2. Model Artefaktı Gereksinimi

Servis, varsayılan olarak aşağıdaki yerel dosyaları kullanır:

- **Model artefaktı:** `ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib`
- **Model metadata:** `ml/reports/modeling/final_model/model_metadata.json`

`.joblib` model artefaktı `.gitignore` nedeniyle Git deposuna dahil değildir; servisi çalıştırmadan önce yerel ortamda bulunmalıdır.

Farklı yollar kullanmak için ortam değişkenlerini tanımlayabilirsiniz:

- `CHURN_MODEL_ARTIFACT_PATH`
- `CHURN_MODEL_METADATA_PATH`

## 3. Servisi Başlatma

Yerel geliştirme ortamında servisi `127.0.0.1` üzerinden başlatmak için proje kök dizininden şu komutu çalıştırın:

```bash
.venv/bin/uvicorn ml.api.main:app --host 127.0.0.1 --port 8000
```

Model uygulama başlatılırken (`lifespan`) bir kez yüklenir ve sonraki isteklerde bellekteki `FinalChurnPredictor` örneği kullanılır. Model dosyası bulunamazsa veya yüklenemezse servis ayağa kalkar ancak `/health` ve `/v1/predict` endpointleri `503 Service Unavailable` döner.

## 4. Health Testi

Servisin hazır olup olmadığını ve modelin yüklenme durumunu kontrol etmek için:

```bash
curl -s http://127.0.0.1:8000/health
```

Örnek başarılı yanıt (`200 OK`):

```json
{
  "status": "ok",
  "model_loaded": true,
  "model_version": "1.0.0-prototype",
  "target": "target_churn_365d",
  "error": null
}
```

## 5. Örnek Inference İsteği

`POST /v1/predict` endpointi yalnızca modelin beklediği 6 özelliği kabul eder:

1. `segment` (boş olmayan metin)
2. `acquisition_channel` (boş olmayan metin)
3. `account_age_days_at_t0` (negatif olmayan tam sayı)
4. `subscription_tenure_days_at_t0` (negatif olmayan tam sayı)
5. `subscription_start_month` (`1` ile `12` arasında tam sayı)
6. `plan_name` (boş olmayan metin)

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
  "predictions": [
    {
      "churn_probability": 0.234567
    }
  ]
}
```

> **Not:** Yukarıdaki olasılık değeri yalnızca yanıt şemasını göstermek amacıyla verilmiştir; gerçek model çıktısı değildir.

## 6. Testleri Çalıştırma

FastAPI servis testleri yerel `.joblib` artefaktına ihtiyaç duymaz (sahte/mock estimator ile çalışır):

```bash
.venv/bin/pytest ml/api/tests/test_api.py -v
```

Tüm ML ve API testlerini birlikte çalıştırmak için:

```bash
.venv/bin/pytest ml/tests ml/api/tests -v
```

## 7. Bilinen Prototip Sınırlamaları

- **Model kapsamı:** Kullanılan model `T0=2024-12-31`, `cutoff=2025-12-31` tarihsel kohortu üzerinde eğitilmiş prototip bir `target_churn_365d` modelidir (`region_excluded`, sigmoid kalibrasyonlu).
- **Doğrulama durumu:** Bağımsız bir hold-out test seti veya güncel canlı müşteri verisi üzerinde doğrulanmamıştır.
- **Batch sınırı:** Tek bir `/v1/predict` isteğinde en fazla `1000` kayıt (`MAX_BATCH_SIZE = 1000`) kabul edilir; boş batch (`[]`) reddedilir.
- **Katı şema:** Eksik alan, bilinmeyen ek alan veya `subscription_id`, `account_id`, `target_churn_365d` gibi kimlik/hedef alanları `422 Unprocessable Entity` ile reddedilir.
- **Sorumluluk sınırı:** Servis yalnızca ham kalibre churn olasılığı ve `model_version` üretir; kimlik doğrulama, yetkilendirme, tenant izolasyonu, kalıcı kayıt (`PredictionRun`/`ChurnPrediction`) ve aksiyon önerileri .NET tarafında yönetilir.
- **.NET API entegrasyonu:** .NET API tarafında tarihsel simülasyon çalıştırma (`POST /api/prediction-runs/historical-simulation`), `MlInference__BaseAddress` yapılandırması ve sonuçların `GET` endpoint'lerinden okunması için bkz. [`docs/operations/historical-prediction-execution.md`](../../docs/operations/historical-prediction-execution.md).
