# Yerel Docker Runtime ve Dağıtım Rehberi (Runtime & Deployment Foundation)

Bu doküman, B2B Churn Intelligence **.NET 10 ASP.NET Core API** ve **Python 3.12 FastAPI ML Inference** servislerinin Docker ve Docker Compose ile birlikte çalıştırılmasını açıklar.

> [!IMPORTANT]
> Bu kurulum harici **Neon PostgreSQL** veritabanına bağlanır; varsayılan `compose.yaml` dosyasında yerel PostgreSQL container'ı bulunmaz ve container başlangıcında otomatik EF Core migration **çalıştırılmaz**. Veritabanı şeması önceden uygulanmış olmalıdır.

---

## 1. Ön Koşullar

- Docker Engine ve Docker Compose v2 (`docker compose version`)
- Manuel veritabanı migration'ları için **.NET 10 SDK** ve EF Core 10 ile uyumlu **`dotnet-ef`** CLI aracı
- Erişilebilir bir **Neon PostgreSQL** veritabanı ve mevcut EF Core migration'larının uygulanmış olması
- Yerel makinede mevcut `.joblib` prototip model dosyası (Git deposunda bulunmaz; yoksa Python 3.12 ile aşağıda anlatıldığı şekilde üretilebilir)
- JWT imzalama anahtarı üretmek için `openssl` (veya eşdeğeri Base64 rastgele bayt üreticisi)

---

## 2. Veritabanı Şeması ve Manuel Migration Süreci

Docker Compose başlatılmadan önce hedef PostgreSQL veritabanında tüm EF Core migration'ları uygulanmış olmalıdır. Container başlangıcında otomatik migration uygulanmaz.

Migration uygulamak için (gerçek bağlantı dizesini yalnızca ortam değişkeni veya User Secrets üzerinden sağlayarak):

```bash
export ConnectionStrings__MigrationConnection="Host=<neon-host>;Port=5432;Database=<db_name>;Username=<user>;Password=<password>;SSL Mode=Require"

dotnet ef database update \
  --project backend/src/ChurnIntelligence.Infrastructure/ChurnIntelligence.Infrastructure.csproj \
  --startup-project backend/src/ChurnIntelligence.Api/ChurnIntelligence.Api.csproj
```

---

## 3. Model Artifact Gereksinimi ve Yerel Üretimi

`.joblib` model dosyası `.gitignore` ve `.dockerignore` kuralları gereği **ne Git deposuna ne de Docker imajına dahil edilir**. `ml/reports/modeling/final_model/model_metadata.json` dosyası imaj içinde gelir; `.joblib` dosyası ise yalnızca Compose üzerinden host'tan container'a **salt-okunur (`:ro`)** volume ile bağlanır.

Host dizininde şu dosyanın bulunması gerekir:

```text
ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib
```

### Model Dosyası Mevcut Değilse Yerelde Üretme

Host üzerinde `.joblib` dosyası yoksa Python 3.12 sanal ortamı oluşturup `ml/api/requirements.txt` dosyasını constraints olarak vererek (`scikit-learn==1.9.1` ve `joblib==1.6.0` sürümlerini korumak için) bağımlılıkları kurun ve final modeli üretin:

```bash
python3.12 -m venv .venv
.venv/bin/pip install --upgrade pip
.venv/bin/pip install -r ml/requirements.txt -c ml/api/requirements.txt
.venv/bin/python -m ml.src.models.build_final_model
```

> [!NOTE]
> `.venv/bin/python -m ml.src.models.build_final_model` komutu `.joblib` artifact dosyasının yanı sıra `ml/reports/modeling/final_model/model_metadata.json` ve `ml/reports/modeling/final_model/model_card.md` dosyalarını da üretir.
> - Üretilen `model_metadata.json` içindeki `runtime_versions` (`scikit_learn: "1.9.1"`, `joblib: "1.6.0"`) alanlarının Docker runtime imajıyla uyumlu olduğunu doğrulayın.
> - `model_metadata.json` veya `model_card.md` dosyalarında beklenmedik bir fark oluşursa incelemeden commit etmeyin.
> - Üretilen `.joblib` dosyası `.gitignore` nedeniyle Git'e eklenmez ve Docker imajına kopyalanmaz; yalnızca `compose.yaml` içindeki `:ro` mount ile kullanılır.

- Model dosyası eksikse veya yüklenemezse `ml-inference` container'ı ayakta kalır ancak `GET /health` endpoint'i **`503 Service Unavailable`** döner; buna bağlı olarak `api` servisinin `/health/ready` kontrolü de hazır sayılmaz.
- Runtime imajı, `model_metadata.json` ile uyumlu olacak şekilde **`scikit-learn==1.9.1`** ve **`joblib==1.6.0`** sürümlerini sabitler.

---

## 4. `.env` Dosyasının Hazırlanması

Kök dizindeki `.env.example` şablonunu `.env` olarak kopyalayın:

```bash
cp .env.example .env
```

En az 32 byte decode uzunluğuna sahip güvenli bir Base64 `Jwt__SigningKey` üretin:

```bash
openssl rand -base64 48
```

`.env` dosyasını kendi ortam değerlerinizle güncelleyin:

| Değişken | Açıklama |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | Çalışma ortamı (`Production` varsayılan; geliştirme amaçlı `Development`) |
| `ConnectionStrings__DefaultConnection` | Harici Neon PostgreSQL bağlantı dizesi (`SSL Mode=Require`) |
| `Jwt__Issuer` | JWT issuer değeri (örn. `https://auth.churn-intelligence.local`) |
| `Jwt__Audience` | JWT audience değeri (örn. `churn-intelligence-api`) |
| `Jwt__SigningKey` | Decode edildiğinde en az 32 byte olan Base64 anahtar |
| `Jwt__AccessTokenMinutes` | Access token geçerlilik süresi (dakika, varsayılan `15`) |
| `MlInference__BaseAddress` | Docker ağı içindeki ML servis adresi (`http://ml-inference:8000`) |
| `MlInference__TimeoutSeconds` | Tahmin HTTP zaman aşımı süresi (saniye, varsayılan `30`) |
| `PredictionRuns__EnableHistoricalDemo` | Varsayılan `false`; `compose.yaml` üzerinden kapalıdır, yalnızca `Development` ortamında açık konfigürasyonla etkinleştirilir |

> [!CAUTION]
> `.env` dosyasını asla Git'e eklemeyin. Gerçek Neon bağlantı dizelerini veya JWT anahtarlarını dokümanlara veya commit'lere yazmayın.

---

## 5. Docker Compose Başlatma ve Servis Adresleri

İmajları derleyip servisleri başlatmak için repo kök dizininde:

```bash
docker compose up --build -d
```

**Ağ ve Adresler:**
- **.NET API (host erişimi):** `http://127.0.0.1:8080` (yalnızca `127.0.0.1` arayüzüne bağlıdır)
- **FastAPI ML Inference (yalnızca Docker ağı içi):** `http://ml-inference:8000` (host'a dış port yayınlanmaz)
- `api` ve `ml-inference` standart `bridge` ağı (`churn-net`) üzerinde haberleşir; böylece `api` hem `ml-inference` servisine hem harici Neon PostgreSQL sunucusuna erişebilir.

---

## 6. Health Kontrolleri

- **API Liveness (yalnızca süreç canlılığı, dış bağımlılık yok, `AllowAnonymous`):**
  ```bash
  curl -i http://127.0.0.1:8080/health/live
  ```
  Beklenen yanıt: `200 OK` (`{"status":"Healthy","checks":[]}`)

- **API Readiness (PostgreSQL + ML `/health`, kısa bağımsız timeout, `AllowAnonymous`):**
  ```bash
  curl -i http://127.0.0.1:8080/health/ready
  ```
  - Her iki bağımlılık da sağlıklıysa: `200 OK`
  - PostgreSQL veya ML servisi kullanılamıyorsa: `503 Service Unavailable` (bağlantı dizesi veya iç exception detayı sızdırılmaz)

- **Container durumlarını görüntüleme:**
  ```bash
  docker compose ps
  ```

---

## 7. Log ve Durdurma Komutları

```bash
# Tüm servis loglarını canlı izleme
docker compose logs -f

# Tek servis logları
docker compose logs -f api
docker compose logs -f ml-inference

# Servisleri durdurma ve container'ları kaldırma
docker compose down
```

---

## 8. Yaygın Hata Senaryoları

1. **`ml-inference` container'ı `unhealthy` kalıyor ve `api` başlamıyor:**
   - `ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib` dosyasının host üzerinde bulunduğunu ve okunabilir olduğunu doğrulayın (`docker compose logs ml-inference`).
2. **`GET /health/ready` `503 Service Unavailable` dönüyor:**
   - `checks` dizisinde hangi bağımlılığın (`postgresql` veya `ml_inference`) `Unhealthy` olduğuna bakın.
   - `postgresql` başarısızsa `.env` içindeki `ConnectionStrings__DefaultConnection` değerini, Neon ağ erişimini ve `SSL Mode=Require` ayarını kontrol edin.
3. **`api` başlangıçta `JwtOptions` doğrulama hatasıyla kapanıyor:**
   - `Jwt__SigningKey` değerinin geçerli Base64 olduğunu ve decode edildiğinde en az 32 byte ürettiğini doğrulayın (`openssl rand -base64 48`).
4. **Compose başlatılırken eksik değişken hatası:**
   - Kök dizinde `.env` dosyasının oluşturulduğundan ve zorunlu değişkenlerin doldurulduğundan emin olun.
