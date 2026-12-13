# ADR-0005: .NET Orkestrasyonu ile Stateless FastAPI ML Inference Sorumluluk Ayrımı

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-09

## Bağlam

Eğitilen churn modeli Python / scikit-learn ekosistemindedir (`.joblib` artifact), buna karşılık platformun çok kiracılı iş kuralları, kimlik doğrulaması ve PostgreSQL kalıcılığı .NET 10 üzerindedir. Python servisine veritabanı erişimi, tenant mantığı veya iş kuralları eklemek iki ayrı sistemde güvenlik ve şema çoğaltmasına yol açacaktır.

## Karar

- **FastAPI ML Inference Servisi (`ml/api/`):** Tamamen stateless, dar sorumluluklu bir tahmin servisi olarak tasarlanmıştır. Yalnızca `GET /health` ve `POST /v1/predict` (en fazla `1000` kayıt, tam 6 özellik, `extra="forbid"`) sunar; veritabanı, tenant, authentication veya müdahale mantığı barındırmaz. Docker Compose üzerinde dışarıya port açmaz (yalnızca dahili ağ `8000`).
- **.NET Backend API (`backend/`):** Tarihsel kohort hazırlığı, sıralı `1000` kayıtlık batch gönderimi, her batch yanıtında `model_version` ve `artifact_sha256` doğrulaması, `numeric(9,6)` yuvarlama, deterministik sıralama ve tüm batch'ler doğrulanmadan kısmi sonuç yazmama (atomik kayıt veya `failed` işaretleme) sorumluluğunu üstlenir.

## Gerekçe

- Güvenlik ve tenant izolasyonu tek bir otoritede (.NET API + PostgreSQL) toplanır.
- FastAPI servisi yalnızca `scikit-learn==1.9.1` ve `joblib==1.6.0` runtime bağımlılıklarıyla yalın kalır ve bağımsız test edilebilir (mock estimator ile `.joblib` gerektirmeden).
- `artifact_sha256` doğrulaması, .NET'in veritabanında beklediği model artifact'ı ile FastAPI'nin belleğe yüklediği dosyanın birebir aynı olmasını garanti eder.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Net servis sınırı, düşük saldırı yüzeyi, artifact bütünlük garantisi ve kısmi yazma koruması.
- **Ödünleşim:** Tahmin çalıştırmaları senkron HTTP batch çağrılarıyla yürür; çok büyük kohortlarda HTTP zaman aşımı (`MlInference__TimeoutSeconds`) dikkate alınmalıdır.

## İlgili PR ve Kaynaklar

- **PR:** PR #23 (FastAPI ML inference service), PR #25 (Typed ML HTTP client), PR #26 (Historical prediction execution), PR #32 (Artifact SHA-256 verification)
- **Kaynak:** [`ml/api/README.md`](../../ml/api/README.md), [`docs/operations/historical-prediction-execution.md`](../operations/historical-prediction-execution.md)
