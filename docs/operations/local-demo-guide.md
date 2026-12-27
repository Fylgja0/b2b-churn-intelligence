# Yerel MVP Demo Kurulum ve Sunum Rehberi

Bu rehber, **B2B Churn Intelligence** MVP platformunun yerel bilgisayarda yalnızca `localhost` (`127.0.0.1`) üzerinden, izole yerel PostgreSQL ve sentetik veri setiyle güvenli ve tekrarlanabilir biçimde çalıştırılmasını açıklar.

> [!IMPORTANT]
> **Prototip ve Güvenlik Sınırları:**
> - Bu rehber yalnızca yerel sunum/demo amaçlı **`compose.demo.yaml`** dosyasını kullanır; üretim (`compose.yaml`) ve E2E test (`compose.e2e.yaml`) yapılandırmalarından tamamen ayrıdır.
> - Demo ortamı `ASPNETCORE_ENVIRONMENT=Development` ve `PredictionRuns__EnableHistoricalDemo=true` ile çalışır.
> - Depodaki `1.0.0-prototype` modeli **pasif** (`is_active = false`, `validation_status = prototype_historical_demo_candidate`) olarak kaydedilir; `validated` olarak işaretlenmez ve aktif üretime terfi ettirilmez.
> - Tahminler **`T0 = 2024-12-31`** tarihsel senaryosuna (kesim tarihi `2025-12-31`, 365 günlük ufuk) dayanır. `historical_demo` çalıştırmaları üzerinde operasyonel müdahale üretimi ve sonuç kaydı model yönetişimi gereği **`409 Conflict`** ile engellenmeye devam eder.

---

## 1. Gerekli Yazılımlar

- **Docker Engine** ve **Docker Compose v2** (`docker compose version`)
- **.NET 10 SDK** ve **`dotnet-ef`** CLI aracı (yerel migration ve pasif prototip model kaydı için)
- **Python 3.12** (yalnızca `.joblib` artifact yerel diskte yoksa yeniden üretmek için)
- **`openssl`** (güvenli Base64 JWT anahtarı üretmek için)

---

## 2. Ortam Dosyasının Hazırlanması (`.env.demo`)

`.env.demo.example` şablonunu `.env.demo` olarak kopyalayın (`.env.demo` dosyası `.gitignore` içindedir; asla Git'e eklemeyin):

```bash
cp .env.demo.example .env.demo
```

Güvenli bir JWT imzalama anahtarı üretin (`openssl rand -base64 48`) ve `.env.demo` içindeki iki yer tutucuyu doldurun:
- `DEMO_POSTGRES_PASSWORD`: Yerel demo PostgreSQL parolası
- `Jwt__SigningKey`: Decode edildiğinde en az 32 byte olan Base64 anahtar

---

## 3. Model Artifact Kontrolü (Gerekirse Üretme)

Demo `ml-inference` servisi şu salt-okunur (`:ro`) model dosyasını kullanır:

```text
ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib
```

Dosya yerel diskte mevcut değilse üretin:

```bash
.venv/bin/python -m ml.src.models.build_final_model
```

---

## 4. Demo Servislerini Başlatma

Tüm servisler (`postgres`, `ml-inference`, `api`, `frontend`) yalnızca `127.0.0.1` arayüzüne bağlı olarak başlatılır:

```bash
docker compose --env-file .env.demo -f compose.demo.yaml up -d --build --wait
```

Varsayılan yerel adresler:
- **Frontend (Tarayıcı):** `http://localhost:3000`
- **Backend API (Health/Loopback):** `http://127.0.0.1:8081`
- **PostgreSQL (Migration/CLI):** `127.0.0.1:5433`
- **ML Inference:** Yalnızca Docker iç ağı (`http://ml-inference:8000`)

---

## 5. Veritabanı Migration İşlemi

Demo PostgreSQL container'ı sağlıklı olduktan sonra EF Core migration'larını uygulayın (`.env.demo` içindeki parolayla):

```bash
set -a && source .env.demo && set +a
ConnectionStrings__MigrationConnection="Host=127.0.0.1;Port=${DEMO_POSTGRES_PORT};Database=${DEMO_POSTGRES_DB};Username=${DEMO_POSTGRES_USER};Password=${DEMO_POSTGRES_PASSWORD};SSL Mode=Disable" \
dotnet ef database update \
  --project backend/src/ChurnIntelligence.Infrastructure/ChurnIntelligence.Infrastructure.csproj \
  --startup-project backend/src/ChurnIntelligence.Api/ChurnIntelligence.Api.csproj
```

Sağlık kontrollerini doğrulayın:

```bash
curl -s http://127.0.0.1:8081/health/live
curl -s http://127.0.0.1:8081/health/ready
curl -I http://127.0.0.1:3000/login
```

---

## 6. Sunum / Kullanıcı Akışı

### Adım 1 — Kayıt, Giriş ve Workspace Oluşturma
1. Tarayıcıda `http://localhost:3000/register` adresini açın ve yeni bir kullanıcı oluşturun (en az 12 karakterli parola).
2. `http://localhost:3000/tenants` ekranında yeni bir workspace oluşturup seçin (ör. `Demo SaaS Workspace`).

### Adım 2 — Sentetik CSV Dosyalarının Önizlenmesi ve İçe Aktarılması
1. Sol menüden **Veri İçe Aktarma** (`/data-imports`) sayfasına gidin.
2. Mevcut temizlenmiş sentetik veri dosyalarını seçin (kişisel veri içermez):
   - **Plans:** `ml/data/processed/tables/plans.csv` (4 plan)
   - **Accounts:** `ml/data/processed/tables/accounts.csv` (2.000 satır; eksik tarihli `A000030` otomatik atlanır → 1.999 hesap)
   - **Subscriptions:** `ml/data/processed/tables/subscriptions.csv` (2.000 satır; eksik tarihli `S000030` otomatik atlanır → 1.999 abonelik)
3. Önce **Önizle (Preview)**, ardından **İçe Aktar (Apply)** adımlarını çalıştırın.

### Adım 3 — Pasif Prototip Model Sürümünün Kaydı (`1.0.0-prototype`)
`historical_demo` çalıştırması için `1.0.0-prototype` modelini global `model_versions` kataloğuna **pasif** (`is_active = false`) ve SHA-256 doğrulamalı olarak kaydedin (`<TENANT_ID>` yerine oluşturduğunuz workspace'in GUID'ini yazın; önceden CSV ile aktarılan hesap ve abonelikler idempotent biçimde atlanır):

```bash
set -a && source .env.demo && set +a
ConnectionStrings__DefaultConnection="Host=127.0.0.1;Port=${DEMO_POSTGRES_PORT};Database=${DEMO_POSTGRES_DB};Username=${DEMO_POSTGRES_USER};Password=${DEMO_POSTGRES_PASSWORD};SSL Mode=Disable" \
dotnet run --project backend/tools/ChurnIntelligence.HistoricalImport -- \
  --tenant-id <TENANT_ID> \
  --apply
```

### Adım 4 — Dashboard, Tarihsel Demo Tahmini ve Model Yönetişimi
1. **Dashboard (`/dashboard`):** Aktif/iptal abonelik özetlerini ve MRR dağılımını inceleyin.
2. **Model Sürümleri (`/model-versions`):** `1.0.0-prototype` sürümünün `prototype_historical_demo_candidate` (pasif, üretim doğrulaması yok) statüsünü gösterin.
3. **Tahmin Çalıştırmaları (`/prediction-runs`):** **Tarihsel Prototip Demo** akışını önizleyip çalıştırın (`T0 = 2024-12-31`, 1.242 uygun abonelik).
4. **Tahmin Sonuçları (`/prediction-runs/<runId>/results`):** Sıralı 1.242 tahmin sonucunu, olasılık filtrelerini ve tarihsel prototip uyarı etiketini inceleyin.

#### Neden 1.999 Aboneliğe Karşılık 1.242 Tahmin Üretilir?
`ChurnIntelligence.HistoricalImport` ve CSV içe aktarma akışı toplam 2.000 satırdan geçerli **1.999** hesap ve aboneliği (`A000030` / `S000030` eksik tarih nedeniyle atlanır) veritabanına aktarır. Ancak `HistoricalCohortService`, **`T0 = 2024-12-31`** gözlem tarihinde zaman sızıntısını önlemek için yalnızca o tarihte fiilen aktif olan kohortu skorlar ve 1.999 aboneliği üç ayrık gruba böler:
- **Skorlanan uygun kohort (`1.242`):** `SubscriptionStartDate <= 2024-12-31` ve (`SubscriptionEndDate == null` veya `SubscriptionEndDate > 2024-12-31`).
- **Kapsam dışı — `T0` sonrasında başlayanlar (`571`):** `SubscriptionStartDate > 2024-12-31` (`T0` anında henüz başlamamış abonelikler).
- **Kapsam dışı — `T0` veya öncesinde sonlananlar (`186`):** `SubscriptionStartDate <= 2024-12-31` ve `SubscriptionEndDate <= 2024-12-31` (`T0` anında zaten kapanmış abonelikler).
- **Toplam:** `1.242 + 571 + 186 = 1.999`.

#### Salt Okunur Top-K Demo Önizlemesi ve `409 Conflict` Yönetişim Kısıtı
5. **Müdahale Modülü (`/interventions`):**
   - Sol menüden **Operasyon → Müdahaleler** ekranına gidin ve tamamlanan `historical_demo` çalıştırmasını seçin.
   - Ekranda **`Tarihsel Prototip Top-K Müdahale Önerisi Önizlemesi`** açılır; `%5`, `%10`, `%15` ve `%20` kapasite dilimleri seçilerek açıklanabilir kural motorunun ürettiği 5 öneri tipi (`executive_outreach`, `csm_check_in`, `onboarding_check_in`, `plan_value_review`, `retention_review`), gerekçeleri ve önerilen aksiyonları **salt okunur** olarak incelenebilir (`GET /api/prediction-runs/{runId}/recommendations/preview`). Bu önizleme veritabanına hiçbir öneri veya olay kaydı yazmaz.
   - Buna karşılık kalıcı operasyonel müdahale yönetimi (Top-K öneri üretimi `POST .../recommendations/generate`, kullanıcıya atama, durum geçişleri, iletişim kaydı ve sonuç kaydı) **uygulamada eksiksiz olarak mevcuttur**, ancak yalnızca aktif + doğrulanmış (`validated`) bir modelle üretilen operasyonel tahmin çalıştırmaları üzerinde çalışır.
   - `1.0.0-prototype` pasif ve doğrulanmamış bir prototip olduğundan `historical_demo` çalıştırmaları üzerinde kalıcı yazma işlemleri model yönetişimi (`InterventionDecisionService`) gereği kasıtlı olarak **`409 Conflict`** ile engellenir.
   - Sunumda bu ayrımın bir uygulama eksikliği değil, doğrulanmamış prototip modelle gerçek operasyonel karar üretilmesini önleyen **model yönetişimi koruması** olduğu açıkça vurgulanmalıdır.


---

## 7. Durdurma ve Demo Veritabanını Sıfırlama

### Servisleri durdurma (veriyi koruyarak)
```bash
docker compose --env-file .env.demo -f compose.demo.yaml down
```

### Servisleri durdurma ve demo veritabanını tamamen sıfırlama
```bash
docker compose --env-file .env.demo -f compose.demo.yaml down --volumes --remove-orphans
```
