# Tam Yığın E2E Entegrasyon ve Sürüm Hazırlığı Rehberi

Bu rehber, 5 servisli izole E2E Docker Compose ortamının (`postgres` → `db-bootstrap` → `ml-inference` + `api` → `frontend`) yerel olarak hazırlanmasını, çalıştırılmasını, Playwright tarayıcı testlerinin yürütülmesini ve sürüm hazırlığı kontrol listesini belgeler.

---

## 1. `compose.yaml` ile `compose.e2e.yaml` Farkları

| Özellik | `compose.yaml` (Harici DB / Neon) | `compose.e2e.yaml` (İzole Yerel / CI E2E) |
| --- | --- | --- |
| **PostgreSQL** | Harici yönetilen Neon / PostgreSQL | İzole `postgres:17-alpine` container (`e2e_pgdata` volume) |
| **Migration & Model Bootstrap** | Otomatik yapılmaz; harici DB'de önceden uygulanmış olmalıdır | `db-bootstrap` servisi migration uygular ve E2E modelini kaydedip aktive eder |
| **Servisler** | `ml-inference`, `api`, `frontend` | `postgres`, `db-bootstrap`, `ml-inference`, `api`, `frontend` |
| **Ortam Dosyası** | `.env` (`.env.example`) | `.env.e2e` (`.env.e2e.example`) |
| **Portlar** | `127.0.0.1:3000` (`frontend`), `127.0.0.1:8080` (`api` loopback) | Yalnızca `127.0.0.1:3000` (`frontend`); `postgres`, `ml-inference` ve `api` yalnızca iç ağda (`e2e-net`) erişilir |

> [!CAUTION]
> `ChurnIntelligence.E2EBootstrap`, `CHURN_E2E_BOOTSTRAP_ALLOWED=true` olmadan çalışmaz ve katı izin listesi (`Host=postgres`, `Port=5432`) dışındaki tüm adresleri (IP adresleri, çoklu host dizeleri ve `neon.tech`, `amazonaws.com`, `azure.com`, `supabase.co` gibi dış barındırılan veritabanları dahil) reddeder. Üretim API başlangıcı (`ChurnIntelligence.Api`) otomatik migration veya seed yapmaz.

---

## 2. Ön Koşullar

- Docker Engine ve Docker Compose v2
- Node.js 22+ (`frontend/` bağımlılıkları ve Playwright için)
- Model artifact mevcut değilse Python 3.12+ ve ML bağımlılıkları (`ml/requirements.txt`)

---

## 3. Model Artifact Hazırlığı

`.joblib` prototip model dosyası Git deposunda izlenmez. E2E stack'i başlatılmadan önce dosyanın mevcut olduğunu doğrulayın veya üretin:

```bash
./scripts/prepare-e2e-model.sh
```

Bu betik:
- `ml/artifacts/e2e/` altında E2E'ye özel `.joblib`, `model_metadata.json` ve `model_card.md` dosyalarını kontrol eder; mevcutsa doğrulayıp çıkar.
- Eksikse mevcut tekrarlanabilir ML pipeline'ını (`python -m ml.src.models.build_final_model --artifact-path ... --metadata-path ... --model-card-path ...`) çalıştırır; Git'te izlenen `ml/reports/modeling/final_model/` dosyalarını değiştirmez.
- Üretilen dosyalar Compose üzerinden `ml-inference` ve `db-bootstrap` servislerine salt okunur (`:ro`) bağlanır ve Git'e eklenmez.

---

## 4. Ortam Dosyası ve Stack'i Başlatma

```bash
cp .env.e2e.example .env.e2e
docker compose --env-file .env.e2e -f compose.e2e.yaml up -d --build --wait
```

Başlatma sırası:
1. `postgres` sağlıklı (`pg_isready`) olur.
2. `db-bootstrap` EF Core migration'larını uygular, model metadata/SHA-256 doğrulamasını yapar ve `ModelVersionPromotionService` üzerinden aktif E2E modelini aktive eder (`service_completed_successfully`).
3. `ml-inference` (`/health`) ile eşzamanlı olarak hazır hale gelir; ardından `api` (`/health/ready`) başlar.
4. `frontend` (`http://localhost:3000/login`) hazır olur.

---

## 5. Sağlık Durumu ve Log Kontrolü

```bash
# Tüm servislerin sağlık ve durumunu görüntüle
docker compose --env-file .env.e2e -f compose.e2e.yaml ps

# Servis loglarını incele
docker compose --env-file .env.e2e -f compose.e2e.yaml logs --tail=100
```

---

## 6. Playwright E2E Tarayıcı Testlerini Çalıştırma

İlk kurulumda `frontend/` içinde Playwright Chromium kurulumunu yapın:

```bash
cd frontend
npm ci
npx playwright install chromium
```

Ardından çalışan izole Compose stack'e karşı tam E2E paketini çalıştırın:

```bash
cd frontend
npm run test:e2e
```

---

## 7. Stack'i Durdurma ve Test Veritabanı Volume'ünü Temizleme

```bash
docker compose --env-file .env.e2e -f compose.e2e.yaml down --volumes --remove-orphans
```

---

## 8. Sürüm Hazırlığı Kontrol Listesi (Release Readiness Checklist)

- [ ] `dotnet build backend/ChurnIntelligence.slnx --configuration Release` hatasız ve uyarısız derlendi.
- [ ] `dotnet test backend/ChurnIntelligence.slnx --configuration Release` (PostgreSQL Testcontainers dahil) %100 geçti.
- [ ] `frontend/`: `npm test`, `npm run lint` ve `npm run build` (`output: "standalone"`) geçti.
- [ ] `pytest ml/tests ml/api/tests -v` geçti.
- [ ] `compose.yaml` (harici DB) ve `compose.e2e.yaml` (izole E2E) `docker compose config --quiet` doğrulamasını geçti.
- [ ] İzole 5 servisli stack üzerinde `npm run test:e2e` (kayıt, tenant, CSV preview/apply, canlı dashboard, tahmin çalıştırması, Top-K müdahale, sonuç kaydı, `viewer` kısıtı, tenant izolasyonu) geçti.
- [ ] `.env`, `.env.e2e` ve `.joblib` dosyaları Git çalışma ağacına eklenmedi.
