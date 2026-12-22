# GitHub Actions CI Workflow'ları

Bu dizin, `Fylgja0/b2b-churn-intelligence` deposunun dört ayrı doğrulama hattını içerir. Her workflow yalnızca kendi teknik alanından sorumludur, en düşük yetki prensibiyle (`permissions: contents: read`) çalışır ve `ubuntu-latest` üzerinde yürütülür.

## Workflow Özeti

| Workflow | Dosya | Tetikleyiciler | Runtime / SDK | Kapsam |
| --- | --- | --- | --- | --- |
| **Backend CI** | [`backend-ci.yml`](backend-ci.yml) | `push` (`main`), `pull_request` (`main`) | `.NET 10.0.x` | .NET restore, Release build ve Testcontainers PostgreSQL dahil tüm backend testleri |
| **Frontend CI** | [`frontend-ci.yml`](frontend-ci.yml) | `push` (`main`), `pull_request` (`main`), `workflow_dispatch` | `Node.js 22` | `npm ci`, birim/BFF testleri, ESLint ve Next.js production build |
| **ML CI** | [`ml-ci.yml`](ml-ci.yml) | `push` (`main`), `pull_request` (`main`) | `Python 3.12` | Veri işleme, modelleme, temporal validation ve FastAPI inference `pytest` testleri |
| **Docker CI** | [`docker-ci.yml`](docker-ci.yml) | `push` (`main`), `pull_request` (`main`) | Docker + Compose, Python 3.12, Node.js 22 | Backend, Frontend ve ML API Dockerfile build'leri, `compose.yaml` & `compose.e2e.yaml` doğrulaması ve tam yığın Playwright E2E testi |

---

## 1. Backend CI (`backend-ci.yml`)

- **Tetikleyiciler:** `main` dalına yapılan `push` ve `main` hedefli `pull_request` olayları.
- **Kurulum:** `actions/checkout@v7` ve `actions/setup-dotnet@v6` (`dotnet-version: '10.0.x'`).
- **Yürüttüğü Komutlar:**
  ```bash
  dotnet restore backend/ChurnIntelligence.slnx
  dotnet build backend/ChurnIntelligence.slnx --configuration Release --no-restore
  dotnet test backend/ChurnIntelligence.slnx --configuration Release --no-build
  ```
- **Önemli Özellik:** `ubuntu-latest` üzerinde Docker daemon mevcut olduğundan, `dotnet test` aşaması hem InMemory EF Core testlerini hem de **Testcontainers PostgreSQL** entegrasyon testlerini çalıştırır; dış Neon veritabanına bağlanmaz.

## 2. Frontend CI (`frontend-ci.yml`)

- **Tetikleyiciler:** `main` dalına `push`, `main` hedefli `pull_request` ve manuel `workflow_dispatch`.
- **Çalışma Dizini:** `frontend`
- **Kurulum:** `actions/checkout@v4` ve `actions/setup-node@v4` (`node-version: '22'`, `cache: 'npm'`, `cache-dependency-path: frontend/package-lock.json`).
- **Ortam Değişkenleri (build aşaması):** Üretim gizli bilgisi gerektirmeden `NEXT_TELEMETRY_DISABLED: '1'` ve yer tutucu `BACKEND_API_BASE_URL` / `APP_ORIGIN` değerleri kullanılır.
- **Yürüttüğü Komutlar:**
  ```bash
  npm ci
  npm test
  npm run lint
  npm run build
  ```
- **Diğer Workflow'lardan Farkı:** Docker veya veritabanı bağımlılığı yoktur; manuel tetikleme (`workflow_dispatch`) destekler.

## 3. ML CI (`ml-ci.yml`)

- **Tetikleyiciler:** `main` dalına `push` ve `main` hedefli `pull_request`.
- **Kurulum:** `actions/checkout@v4` ve `actions/setup-python@v5` (`python-version: '3.12'`, `cache: 'pip'`, `cache-dependency-path: ml/requirements.txt`).
- **Yürüttüğü Komutlar:**
  ```bash
  python -m pip install --upgrade pip
  pip install -r ml/requirements.txt
  pytest ml/tests ml/api/tests -v
  ```
- **Önemli Özellik:** FastAPI testleri mock estimator ile çalıştığından Git'te yer almayan yerel `.joblib` model artifact'ına ihtiyaç duymaz.

## 4. Docker CI (`docker-ci.yml`)

- **Tetikleyiciler:** `main` dalına `push` ve `main` hedefli `pull_request`.
- İki sıralı işten (job) oluşur:

### 4.1. `build-and-validate`
- **Kurulum:** `actions/checkout@v4`.
- **Yürüttüğü Komutlar:**
  ```bash
  docker build --file backend/Dockerfile --tag churn-intelligence-api:ci ./backend
  docker build --file frontend/Dockerfile --tag churn-intelligence-frontend:ci ./frontend
  docker build --file ml/api/Dockerfile --tag churn-intelligence-ml:ci .
  docker compose config --quiet
  docker compose --env-file .env.e2e.example -f compose.e2e.yaml config --quiet
  ```
- **Ortam Değişkenleri:** `compose.yaml` doğrulaması yalnızca yer tutucu ortam değişkenleriyle çalıştırılır; gerçek bağlantı dizesi veya gizli anahtar kullanılmaz ve imajlar registry'ye push edilmez.

### 4.2. `full-stack-e2e` (`needs: build-and-validate`)
- **Kurulum:** `actions/checkout@v4`, `actions/setup-python@v5` (`Python 3.12`), `actions/setup-node@v4` (`Node.js 22`).
- **Adımlar:**
  1. `ml/requirements.txt` (`-c ml/api/requirements.txt`) kurulur ve `./scripts/prepare-e2e-model.sh` ile geçici E2E prototip modeli (`ml/artifacts/e2e/`) hazırlanır.
  2. `frontend/` içinde `npm ci` ve `npx playwright install --with-deps chromium` çalıştırılır.
  3. `docker compose --env-file .env.e2e.example -f compose.e2e.yaml up -d --build` ile 5 servisli izole E2E yığını (`postgres`, `db-bootstrap`, `ml-inference`, `api`, `frontend`) başlatılır.
  4. `npm run test:e2e` ile tam yığın Playwright E2E testleri yürütülür.
  5. Hata durumunda Compose logları toplanır ve `playwright-e2e-diagnostics` artifact'ı (`actions/upload-artifact@v4`) yüklenir; iş sonunda yığın `docker compose --env-file .env.e2e.example -f compose.e2e.yaml down --volumes --remove-orphans` ile temizlenir.

## İlgili Dokümanlar

- Yerel test çalıştırma komutları ve doğrulama stratejisi: [`docs/development/testing-and-validation.md`](../../docs/development/testing-and-validation.md)
- Docker Compose çalışma zamanı ve servis detayları: [`docs/operations/runtime-and-docker-deployment.md`](../../docs/operations/runtime-and-docker-deployment.md)
- Tam yığın E2E doğrulama rehberi: [`docs/operations/e2e-and-release-readiness.md`](../../docs/operations/e2e-and-release-readiness.md)
