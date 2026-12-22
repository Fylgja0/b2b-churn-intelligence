# Test ve Doğrulama Stratejisi

Bu belge, platformun dört teknik katmanındaki otomatik test paketlerini, yerel çalıştırma komutlarını, Testcontainers ile canlı ortam farklarını ve bilinen test sınırlarını açıklar.

## 1. Katman Bazlı Test Komutları

### 1.1. Backend (.NET 10 / xUnit)

```bash
# Tüm backend testleri (birim, API ve PostgreSQL Testcontainers dahil)
dotnet test backend/ChurnIntelligence.slnx

# Yalnızca PostgreSQL Testcontainers entegrasyon testleri
dotnet test backend/ChurnIntelligence.slnx --filter "FullyQualifiedName~PostgreSqlTests"
```

**Doğrulanan Davranışlar:**
- **Birim ve API Testleri (`WebApplicationFactory` + InMemory EF Core):** Kimlik doğrulama, JWT doğrulaması, `TenantResolutionMiddleware`, `TenantRead` / `TenantWrite` / `TenantManageMembers` / `TenantOwner` yetki sınırları, hesap/abonelik CRUD, tahmin filtreleme/sıralama/sayfalama, Top-K öneri üretimi ve yaşam döngüsü, `PredictionOutcome` gözlem penceresi doğrulaması, `historical_demo` kısıtları, `HistoricalImport` ve `ModelGovernance` CLI argüman/iş kuralları.
- **PostgreSQL Testcontainers Entegrasyon Testleri (`ChurnPredictionPostgreSqlTests`, `TenantMemberPostgreSqlTests` vb.):** Gerçek PostgreSQL üzerinde migration uygulanabilirliği, `snake_case` şema, composite foreign key tenant izolasyonu, benzersiz aktif model kısıtı (`uq_model_versions_single_active`), `IsolationLevel.Serializable` eşzamanlı üyelik işlemleri ve son/tüm `owner` koruma kuralları.

### 1.2. Frontend (Next.js / Node.js Test Runner / ESLint)

```bash
cd frontend
npm test
npm run lint
npm run build
```

**Doğrulanan Davranışlar:**
- Node.js yerleşik test runner (`node --import ./scripts/register-ts-paths.mjs --test "src/**/*.test.ts"`) ile BFF CSRF `Origin` kontrolü, query/form Zod doğrulamaları (virgül/nokta ondalık olasılık dönüşümü dahil), üye yönetimi ve müdahale/sonuç BFF hata/doğrulama kuralları.
- ESLint statik kod analizi ve Next.js production build derlemesi.

### 1.3. ML Pipeline ve FastAPI Inference (`pytest`)

```bash
.venv/bin/pytest ml/tests ml/api/tests -v
```

**Doğrulanan Davranışlar:**
- Veri temizleme, 39 maddelik veri bütünlüğü doğrulaması, 2 aşamalı dataset birleştirme ve EDA istatistiksel varsayım kontrolleri.
- Point-in-time özellik mühendisliği, target leakage izolasyonu, baseline/imbalance/calibration/threshold/HPO deney determinizmi ve `FinalChurnPredictor` sözleşmesi.
- Account-disjoint temporal validation split (`0` hesap/abonelik çakışması) ve temporal backtest kuralları.
- Mock estimator kullanan FastAPI `/health` ve `/v1/predict` (6-feature şema, 1–1000 batch sınırı, `artifact_sha256` zorunluluğu, `422`/`500`/`503` hata yanıtları) testleri.

### 1.4. Docker ve Compose Doğrulaması

```bash
docker build --file backend/Dockerfile --tag churn-intelligence-api:local ./backend
docker build --file frontend/Dockerfile --tag churn-intelligence-frontend:local ./frontend
docker build --file ml/api/Dockerfile --tag churn-intelligence-ml:local .
docker compose config --quiet
docker compose --env-file .env.e2e.example -f compose.e2e.yaml config --quiet
```

GitHub Actions CI hatlarının tam detayları için bkz. [`.github/workflows/README.md`](../../.github/workflows/README.md).

---

## 2. Testcontainers PostgreSQL vs Gerçek Neon Veritabanı

| Özellik | Testcontainers PostgreSQL (Otomatik Testler) | Gerçek Neon / Harici PostgreSQL |
| --- | --- | --- |
| **Amaç** | Her test koşumunda izole, geçici ve tekrarlanabilir ilişkisel doğrulama | Uygulama çalışma zamanı ve manuel uçtan uca doğrulama |
| **Veri Güvenliği** | Geçici konteyner; test bitiminde yok edilir, gerçek/workspace verisine dokunmaz | Kalıcı veri barındırır; otomatik testler asla dış Neon'a yönlendirilmez |
| **Ön Koşul** | Yerel Docker daemon (`ubuntu-latest` CI'da hazır gelir) | `.env` içinde geçerli `ConnectionStrings__DefaultConnection` |

---

## 3. Kontrollü Uçtan Uca Smoke Testleri ve Bilinen Sınırlar

- **Tam Yığın Tarayıcı E2E Paketi (Playwright):** İzole 5 servisli `compose.e2e.yaml` stack'i (`postgres` → `db-bootstrap` → `ml-inference` + `api` → `frontend`) üzerinde gerçek PostgreSQL ve FastAPI ML Inference ile `cd frontend && npm run test:e2e` (`frontend/e2e/full-stack.spec.ts`) çalıştırılır. Ayrıntılar için bkz. [`../operations/e2e-and-release-readiness.md`](../operations/e2e-and-release-readiness.md).
- **Oturum / Çerez ve Veritabanı Yazma Ayrımı:**
  - **Oturum ve Çerez Değiştiren Adımlar:** Oturum açma (`POST /api/auth/login`) ve workspace/tenant seçimi salt okunur işlemler değildir; Next.js BFF üzerinde `HttpOnly` oturum ve aktif tenant çerezlerini (`ci_access_token`, `ci_active_tenant`) oluşturur veya günceller.
  - **Veritabanında Kayıt Oluşturan Adımlar:** Tahmin çalıştırmaları (`POST /api/prediction-runs/historical-simulation` veya geliştirme ortamında `POST /api/prediction-runs/historical-demo`) salt okunur değildir; veritabanında `prediction_runs` ve `churn_predictions` kayıtları oluşturur.
  - **Okuma Odaklı Adımlar:** Mevcut tahmin çalıştırmalarını listeleme, detay görüntüleme, Churn Results ekranında birleşik filtre/sıralama/sayfalama kontrolleri ve yetkisiz/bulunamadı yanıt doğrulamaları veritabanını değiştirmeden yürütülür.
- **Demo Korumaları ve Operasyonel Yazma Kısıtları:** `historical_demo` modu varsayılan olarak kapalıdır ve yalnızca `Development` ortamında açık konfigürasyonla (`PredictionRuns__EnableHistoricalDemo=true`) çalışır. Hem `historical_demo` hem de `validation_status != "validated"` olan çalıştırmalar üzerinde müdahale önerisi üretme, atama, durum değiştirme, olay ekleme ve `PredictionOutcome` kaydı backend tarafından `409 Conflict` (`NonOperationalPredictionRun`) ile engellenir; bu operasyonel yazma akışları ağırlıklı olarak izole backend ve BFF testlerinde doğrulanır.
- **Dokümantasyon Değişiklikleri:** Yalnızca Markdown/Mermaid dokümantasyon dosyalarının güncellendiği çalışmalarda uygulama test paketlerinin yeniden koşulması zorunlu değildir; bunun yerine `git diff --check`, link doğrulaması ve kod-doküman tutarlılık denetimi uygulanır.
