# B2B Churn Intelligence

Çok kiracılı (**multi-tenant**) B2B abonelik churn tahmini ve tarihsel karar simülasyonu platformu.

## Teknoloji Yığını

- **Backend API:** .NET 10 / ASP.NET Core Web API, EF Core 10, Npgsql
- **Veritabanı:** PostgreSQL / Neon (tüm şema ve kolonlar `snake_case`)
- **ML Inference Servisi:** Python / FastAPI (`ml/api`)
- **Testler:** xUnit, ASP.NET Core `WebApplicationFactory`, PostgreSQL Testcontainers

## Temel Konfigürasyon Değişkenleri (.NET API)

| Değişken | Açıklama |
| --- | --- |
| `ConnectionStrings__DefaultConnection` | PostgreSQL bağlantı dizesi |
| `Jwt__Issuer`, `Jwt__Audience`, `Jwt__SigningKey`, `Jwt__AccessTokenMinutes` | JWT kimlik doğrulama ayarları |
| `MlInference__BaseAddress` | FastAPI ML inference servisi kök URL'i (örn. `http://127.0.0.1:8000`) |
| `MlInference__TimeoutSeconds` | ML inference HTTP zaman aşımı süresi (varsayılan `30`) |

## Prediction Run ve Historical Simulation API

Tüm tenant kapsamlı endpoint'lerde `Authorization: Bearer <token>` ve `X-Tenant-Id: <tenant_guid>` başlıkları zorunludur.

- `GET /api/prediction-runs/historical-cohort/preview` (`TenantRead`): Aktif model sürümü için tarihsel kohort özetini (müşteri kaydı sızdırmadan) döner.
- `POST /api/prediction-runs/historical-simulation` (`TenantWrite`: `owner`, `admin`, `analyst`): Tarihsel kohortu hazırlar, `PredictionRun` oluşturur, FastAPI servisine en fazla `1000` kayıtlık sıralı batch'ler gönderir, tahminleri `numeric(9,6)` hassasiyetine yuvarlayıp sıralar ve tek atomik işlemde kaydeder. Çalışma oluşturulduğunda (`completed` veya `failed`) `201 Created` ve `PredictionRunDto` döner; başarısız çalışmalarda kısmi tahmin kaydı bırakılmaz.
- `GET /api/prediction-runs` ve `GET /api/prediction-runs/{id}` (`TenantRead`): Çalışma listesi ve detayını (başarısız çalışmalarda güvenli `errorMessage` dahil) döner.
- `GET /api/prediction-runs/{predictionRunId}/predictions` ve `GET /api/prediction-runs/{predictionRunId}/predictions/{predictionId}` (`TenantRead`): Çalışmaya ait sıralı churn tahminlerini döner.

## Dokümantasyon

- [Veritabanı Tasarım Dokümanı](docs/architecture/database-design.md)
- [Tarihsel Veri ve Model İçe Aktarma](docs/operations/historical-data-import.md)
- [Tarihsel Tahmin Çalıştırma (Historical Prediction Execution)](docs/operations/historical-prediction-execution.md)
- [FastAPI ML Inference Servisi](ml/api/README.md)
- [ML Pipeline ve Modelleme](ml/README.md)
