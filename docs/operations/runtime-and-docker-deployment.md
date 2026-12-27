# Yerel Docker Runtime ve Dağıtım Rehberi (Runtime & Deployment Foundation)

Bu doküman, B2B Churn Intelligence **.NET 10 ASP.NET Core API**, **Python 3.12 FastAPI ML Inference** ve **Next.js 16 Frontend + BFF** servislerinin Docker ve Docker Compose (`compose.yaml`) ile birlikte çalıştırılmasını açıklar.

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
| `ASPNETCORE_ENVIRONMENT` | Çalışma ortamı (`Production` varsayılan; geliştirme amaçlı `Development`; sergi dağıtımı için `Exhibition`) |
| `ConnectionStrings__DefaultConnection` | Harici Neon PostgreSQL bağlantı dizesi (`SSL Mode=Require`) |
| `Jwt__Issuer` | JWT issuer değeri (örn. `https://auth.churn-intelligence.local`) |
| `Jwt__Audience` | JWT audience değeri (örn. `churn-intelligence-api`) |
| `Jwt__SigningKey` | Decode edildiğinde en az 32 byte olan Base64 anahtar |
| `Jwt__AccessTokenMinutes` | Access token geçerlilik süresi (dakika, varsayılan `15`) |
| `Session__IdleTimeoutMinutes` | Sunucu taraflı boşta kalma oturum zaman aşımı (dakika, varsayılan `120`) |
| `Session__AbsoluteLifetimeMinutes` | Mutlak oturum üst sınırı (dakika, varsayılan `720`; aktivite/refresh ile uzatılmaz) |
| `Session__RotationIdempotencyWindowSeconds` | Eşzamanlı meşru refresh idempotency penceresi (saniye, varsayılan `15`, aralık `1..60`) |
| `Session__AllowLegacyTokensWithoutSid` | `sid` claim'i olmayan eski JWT uyumluluğu (geçiş sonrası `false` önerilir) |
| `DataProtection__PersistKeysToDatabase` | DataProtection key ring'in `data_protection_keys` tablosunda kalıcı saklanması (varsayılan `true`) |
| `DataProtection__CertificateBase64` | Opsiyonel: key ring XML şifrelemesi için Base64 PKCS#12 (`.pfx`) sertifikası (+ `CertificatePassword`, rotasyon için `PreviousCertificate*`) |
| `Email__Enabled` | Varsayılan `false`; `true` yapıldığında Resend HTTPS API (`Email__ResendApiKey`, `Email__FromAddress`, `PasswordReset__FrontendBaseUrl`) ile parola sıfırlama e-postası açılır |
| `OpenApi__Enabled` | Opsiyonel; ayarlanmadığında OpenAPI yalnızca `Development`'ta map edilir, `Exhibition`/`Production`'da map edilmez (`404`) |
| `MlInference__BaseAddress` | Docker ağı içindeki ML servis adresi (`http://ml-inference:8000`) |
| `MlInference__TimeoutSeconds` | Tahmin HTTP zaman aşımı süresi (saniye, varsayılan `30`) |
| `PredictionRuns__EnableHistoricalDemo` | Varsayılan `false`; `compose.yaml` üzerinden kapalıdır, yalnızca `Development` veya `Exhibition` ortamında açık konfigürasyonla etkinleştirilir |
| `AuthSecurity__AllowPublicRegistration` | Varsayılan `false` (`compose.yaml` içinde); üretimde açık kendi kendine kayıt kapalı tutulmalıdır |
| `AuthSecurity__EnableRateLimiting` | Varsayılan `true`; `auth` (`register`, `login`, `forgot-password`, `reset-password`) ve `auth-refresh` (`refresh`, `activity`, `logout`, `logout-all`) politikaları için IP bazlı sabit pencere hız sınırlaması |
| `AuthSecurity__PermitLimit` | `auth` politikası pencere başına izin verilen istek sayısı (üretim Compose varsayılanı `15`, uygulama varsayılanı `60`) |
| `AuthSecurity__WindowSeconds` | Hız sınırlama pencere süresi (saniye, varsayılan `60`; refresh için `RefreshPermitLimit` / `RefreshWindowSeconds`) |
| `FRONTEND_PORT` | Next.js frontend host portu (varsayılan `3000`, yalnızca `127.0.0.1` arayüzüne bağlı) |
| `APP_ORIGIN` | CSRF Origin doğrulaması için izin verilen uygulama kökeni (örn. `https://app.example.com`) |

> [!CAUTION]
> `.env` dosyasını asla Git'e eklemeyin. Gerçek Neon bağlantı dizelerini veya JWT anahtarlarını dokümanlara veya commit'lere yazmayın.

---

## 5. Docker Compose Başlatma ve Servis Adresleri

İmajları derleyip tüm servisleri (`ml-inference`, `api`, `frontend`) başlatmak için repo kök dizininde:

```bash
docker compose up --build -d
```

**Ağ ve Adresler:**
- **Next.js Frontend (host loopback):** `http://127.0.0.1:3000` (üretimde yalnızca HTTPS reverse proxy arkasından dışarıya açılmalıdır)
- **.NET API (host loopback):** `http://127.0.0.1:8080` (yerel health kontrolü için loopback; üretimde dış trafiğe kapalı tutulur, frontend `http://api:8080` üzerinden iç ağda haberleşir)
- **FastAPI ML Inference (yalnızca Docker ağı içi):** `http://ml-inference:8000` (host'a dış port yayınlanmaz)
- `frontend`, `api` ve `ml-inference` standart `bridge` ağı (`churn-net`) üzerinde haberleşir.

> [!IMPORTANT]
> **E2E Compose Ayrımı**: `compose.e2e.yaml` yalnızca izole E2E testleri içindir (`db-bootstrap`, sentetik test veritabanı ve `ml/artifacts/e2e/`). Hiçbir koşulda üretim veya staging yapılandırması olarak kullanılmamalıdır.

---

## 6. Health Kontrolleri

- **Frontend Health:** `GET http://127.0.0.1:3000/login` -> `200 OK`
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

## 7. HTTPS / Reverse Proxy, Loglama ve Hata Yönetimi

- **HTTPS ve Reverse Proxy**: Üretim ortamında `frontend` servisi (`127.0.0.1:3000`) önüne Nginx, Caddy veya bulut load balancer ile TLS 1.2+ sonlandırması konumlandırılmalıdır. `APP_ORIGIN` gerçek HTTPS alan adına (`https://app.example.com`) ayarlanmalı; `api` ve `ml-inference` dış internete kapatılmalıdır.
- **Loglama ve Hata Yönetimi**: `ASPNETCORE_ENVIRONMENT=Production` ortamında OpenAPI uç noktası kapalıdır, istisna yığın izleri (stack trace) istemciye dönülmez ve tüm API hataları standart `ProblemDetails` formatında sunulur.
- **Model Artifact Bütünlüğü**: Her tahmin çalıştırmasında backend, ML servisinin bildirdiği `model_version` ve `artifact_sha256` değerlerini veritabanındaki `ModelVersion` kaydıyla karşılaştırarak doğrular.

```bash
# Tüm servis loglarını canlı izleme
docker compose logs -f

# Tek servis logları
docker compose logs -f frontend
docker compose logs -f api
docker compose logs -f ml-inference

# Servisleri durdurma ve container'ları kaldırma
docker compose down
```

---

## 8. Veritabanı Yedekleme ve Geri Yükleme Notları

- **Neon PostgreSQL (Önerilen)**: Point-in-Time Recovery (PITR) ve branch snapshot özellikleri üzerinden otomatik yedekleme yönetilmelidir.
- **Mantıksal Yedekleme (`pg_dump`)**:
  ```bash
  pg_dump --format=custom --no-owner --dbname="$ConnectionStrings__MigrationConnection" --file="backup_$(date +%Y%m%d_%H%M%S).dump"
  ```
- **Geri Yükleme (`pg_restore`)**: Önce boş hedef veritabanı oluşturulup `pg_restore --clean --if-exists --no-owner --dbname="<target_conn>" backup_file.dump` çalıştırılmalı, ardından `GET /health/ready` ve temel tenant okuma kontrolleri doğrulanmalıdır.

---

## 9. Yaygın Hata Senaryoları

1. **`ml-inference` container'ı `unhealthy` kalıyor ve `api` başlamıyor:**
   - `ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib` dosyasının host üzerinde bulunduğunu ve okunabilir olduğunu doğrulayın (`docker compose logs ml-inference`).
2. **`GET /health/ready` `503 Service Unavailable` dönüyor:**
   - `checks` dizisinde hangi bağımlılığın (`postgresql` veya `ml_inference`) `Unhealthy` olduğuna bakın.
   - `postgresql` başarısızsa `.env` içindeki `ConnectionStrings__DefaultConnection` değerini, Neon ağ erişimini ve `SSL Mode=Require` ayarını kontrol edin.
3. **`api` başlangıçta `JwtOptions` doğrulama hatasıyla kapanıyor:**
   - `Jwt__SigningKey` değerinin geçerli Base64 olduğunu ve decode edildiğinde en az 32 byte ürettiğini doğrulayın (`openssl rand -base64 48`).
4. **Compose başlatılırken eksik değişken hatası:**
   - Kök dizinde `.env` dosyasının oluşturulduğundan ve zorunlu değişkenlerin doldurulduğundan emin olun.

---

## 10. Canlı Ortam (Production) Öncesi Dış Altyapı ve Blokaj Listesi

Aşağıdaki öğeler bu repoda kodla çözülemez; gerçek bir canlı dağıtım öncesinde kullanıcı/altyapı tarafında sağlanmalıdır:
- Alan adı (DNS), HTTPS sertifikası ve reverse proxy yapılandırması.
- Yönetilen PostgreSQL (örn. Neon) üretim örneği, bağlantı gizli anahtarları ve yedekleme politikası.
- Parola sıfırlama e-postaları için doğrulanmış gönderici alan adı (*verified sending domain*) ve Resend yapılandırması (`Email__Enabled=true`, `Email__ResendApiKey`, `Email__FromAddress`, `PasswordReset__FrontendBaseUrl`) — `forgot-password` ve `reset-password` uçları kodda uygulanmıştır ancak `Email__Enabled=false` iken kapalıdır (`503`); e-posta doğrulama (*email verification*) akışı ise uygulanmamıştır.
- Bağımsız dış holdout üzerinde doğrulanmış, üretim onaylı (`validated`) ML model sürümü (mevcut `1.0.0-prototype` yalnızca tarihsel demo adayıdır).
