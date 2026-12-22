# Sistem Genel Bakışı

Bu belge, B2B Churn Intelligence platformunun uçtan uca bileşen mimarisini, servisler arası sorumluluk sınırlarını ve senkron HTTP veri akışlarını özetler.

## 1. Uçtan Uca Mimari Diyagram

```mermaid
flowchart LR
    Browser["Tarayıcı<br/>(React / Next.js UI)"]
    BFF["Next.js App Router + BFF<br/>(localhost:3000)"]
    Api[".NET 10 Backend API<br/>(127.0.0.1:8080)"]
    Db[("PostgreSQL / Neon<br/>(Dış Veritabanı)")]
    MlApi["FastAPI ML Inference<br/>(Dahili Port 8000)"]
    Model["Model Artifact (.joblib)<br/>+ model_metadata.json"]

    Browser -->|"HTTP (HttpOnly Cookie + Origin)"| BFF
    BFF -->|"HTTP JSON (Bearer JWT + X-Tenant-Id)"| Api
    Api -->|"EF Core / Npgsql (SSL)"| Db
    Api -->|"HTTP POST /v1/predict<br/>(<= 1000 kayıt, 6 feature)"| MlApi
    MlApi --> Model
```

## 2. Servis Sorumluluk Sınırları

| Bileşen | Sorumluluklar | Bilinçli Olarak Kapsam Dışı Olanlar |
| --- | --- | --- |
| **Next.js Frontend + BFF (`frontend/`)** | App Router ekranları, yetki farkındalıklı navigasyon, Zod doğrulaması, `HttpOnly` cookie oturumu (`ci_access_token`, `ci_active_tenant`), CSRF `Origin` kontrolü ve sunucu taraflı BFF Route Handler'ları | Doğrudan veritabanı erişimi, doğrudan FastAPI çağrısı, tarayıcıda JWT saklama, nihai iş/yetki otoritesi |
| **.NET 10 Backend API (`backend/`)** | Kimlik doğrulama (Identity + JWT), veritabanı tabanlı tenant/rol çözümleme, EF Core global query filter ve write isolation, hesap/abonelik CRUD, model kataloğu, tahmin çalıştırma orkestrasyonu, SHA-256 doğrulama, Top-K müdahale ve sonuç yaşam döngüsü | ML modeli eğitimi veya pickle/joblib deserializasyonu |
| **FastAPI ML Inference (`ml/api/`)** | Startup (`lifespan`) sırasında `.joblib` artifact ve metadata yükleme, `GET /health`, katı 6-feature şemasıyla `POST /v1/predict` (1–1000 kayıt) ve `model_version` + `artifact_sha256` + `churn_probability` döndürme | Veritabanı bağlantısı, tenant çözümleme, authentication, authorization, Top-K veya müdahale iş kuralları |
| **PostgreSQL / Neon** | Çok kiracılı ilişkisel şema (`snake_case`), composite foreign key'ler, tek aktif model kısıtı (`uq_model_versions_single_active`), optimistic concurrency (`concurrency_version`) ve benzersiz e-posta indeksi | Uygulama seviyesi RLS politikaları (mevcut sürümde kullanılmamaktadır) |
| **Operasyonel CLI Araçları (`backend/tools/`)** | `HistoricalImport` (dry-run / `--apply` tarihsel veri ve pasif model içe aktarma), `ModelGovernance` (yalnızca `validated` model `promote`) ve `E2EBootstrap` (izole E2E migration + model aktivasyonu) | HTTP API üzerinden model promotion veya ham tarihsel veri seti + pasif model tohumlama (kiracı CSV içe aktarma `DataImportsController` üzerinden `TenantWrite` yetkisiyle desteklenir) |

## 3. Temel Senkron Veri Akışları

Platformda tüm bileşenler arası iletişim senkron olarak yürür; mevcut sistemde arka plan kuyruğu veya mesaj aracısı bulunmaz:
- **Next.js BFF ↔ .NET API:** Senkron **HTTP/JSON**
- **.NET API ↔ FastAPI ML Inference:** Senkron **HTTP/JSON**
- **.NET API ↔ PostgreSQL / Neon:** **EF Core / Npgsql** (SSL bağlantılı ilişkisel veritabanı protokolü)

### 3.1. Oturum Açma ve Workspace Seçimi

1. Tarayıcı `POST /api/auth/login` (Next.js BFF) çağrısı yapar; BFF `Origin` başlığını doğrular ve .NET API `POST /api/auth/login` endpoint'ini çağırır.
2. .NET API geçerli kullanıcı için JWT üretir; BFF belirteci yalnızca `HttpOnly` `ci_access_token` çerezine yazar ve tarayıcı JavaScript'ine token dönmez.
3. Kullanıcı `/tenants` ekranında erişebildiği workspace'lerden birini seçtiğinde BFF, `ci_active_tenant` çerezini günceller.
4. Sonraki korumalı ekranlarda BFF, `Authorization: Bearer <token>` ve `X-Tenant-Id` başlıklarını yalnızca çerezlerden okuyarak .NET API'ye iletir.

### 3.2. Tarihsel Tahmin Çalıştırma (`historical_simulation` / `historical_demo`)

1. Yetkili kullanıcı (`TenantWrite`: `owner`, `admin`, `analyst`) tahmin çalıştırmasını başlatır.
2. .NET API, `historical_simulation` için aktif ve `validation_status = "validated"` olan modeli; `historical_demo` için ise yalnızca `Development` ortamında ve açık konfigürasyonla (`PredictionRuns__EnableHistoricalDemo=true`) izin verilen prototip modeli çözümler.
3. Tarihsel kohort veritabanından okunur, 6 zorunlu özellik hazırlanır ve en fazla `1000` kayıtlık sıralı batch'ler halinde FastAPI `POST /v1/predict` endpoint'ine gönderilir.
4. .NET API her batch yanıtındaki `model_version` ve `artifact_sha256` değerlerini veritabanındaki `ModelVersion` kaydıyla doğrular.
5. Tüm batch'ler hatasız tamamlandığında tahminler `numeric(9,6)` hassasiyetine yuvarlanır, deterministik olarak sıralanır ve tek atomik işlemde `churn_predictions` tablosuna yazılır. Herhangi bir hata oluşursa kısmi kayıt bırakılmaz ve `PredictionRun` güvenli bir `error_message` ile `failed` durumuna alınır.

### 3.3. İnsan Denetimli Müdahale ve Sonuç Kaydı

1. Yalnızca **operasyonel** (yani `historical_demo` olmayan ve `validated` modelle üretilmiş) tamamlanmış tahmin çalıştırmaları için `POST .../recommendations/generate` ile Top-K (`%5`, `%10`, `%15`, `%20`) `retention_review` önerileri üretilir.
2. Ekip üyeleri öneriyi aktif tenant üyelerinden birine atar, durumunu günceller (`pending` → `in_progress` → `completed` / `dismissed`) ve müşteri temas olaylarını (`contacted`, `offer_sent`) append-only `intervention_events` tablosuna kaydeder.
3. Gözlem penceresi tamamlandığında gerçek churn sonucu `POST .../outcome` ile kaydedilir.

## 4. Dağıtım Topolojisi Özeti

- **Docker Compose (`compose.yaml`):** `ml-inference` (dahili ağ, port `8000`), `api` (`127.0.0.1:8080`) ve `frontend` (`127.0.0.1:${FRONTEND_PORT:-3000}:3000`, `frontend/Dockerfile`) servislerini birlikte ayağa kaldırır.
- **Veritabanı:** Dış PostgreSQL / Neon sunucusu (`ConnectionStrings__DefaultConnection`).
- **Yerel Geliştirme Alternatifi:** Next.js uygulaması istenirse yerel hot-reload için `cd frontend && npm run dev` (port `3000`) ile de bağımsız çalıştırılabilir.

Ayrıntılar için bkz. [`security-and-tenancy.md`](security-and-tenancy.md), [`database-design.md`](database-design.md) ve [`../operations/runtime-and-docker-deployment.md`](../operations/runtime-and-docker-deployment.md).
