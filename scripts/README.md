# Otomasyon Betikleri (`scripts/`)

## 1. Dizin Amacı

`scripts/` dizini, B2B Churn Intelligence deposunun geliştirme ve CI/CD iş akışlarında tekrarlanabilir hazırlık adımlarını gerçekleştiren kabuk (shell) otomasyon betiklerini barındırır. Uygulamanın çalışma zamanı servislerinin bir parçası değildir; yalnızca geliştirici veya CI ortamında gerekli ön hazırlıkları otomatikleştirir.

---

## 2. Script Envanteri

Git tarafından takip edilen betikler (`git ls-files scripts/`):

| Betik | Amaç | Ne Zaman Kullanılır | Girdiler | Çıktılar | Bağımlılıklar | Çalışma Koşulları |
| --- | --- | --- | --- | --- | --- | --- |
| [`prepare-e2e-model.sh`](prepare-e2e-model.sh) | İzole tam yığın E2E ortamı (`compose.e2e.yaml`) için deterministik prototip model artifact'ını, metadata'sını ve model kartını üretir | Yerel E2E stack'ini başlatmadan önce ve `.github/workflows/docker-ci.yml` içindeki `full-stack-e2e` işinde | Depodaki temizlenmiş/işlenmiş ML verileri ve `ml.src.models.build_final_model` modülü; isteğe bağlı `PYTHON_BIN` ortam değişkeni | `ml/artifacts/e2e/` altında `.joblib`, `model_metadata.json` ve `model_card.md` | `bash`, Python 3.12+ ve `ml/requirements.txt` (CI'da `-c ml/api/requirements.txt` kısıtıyla) | Depo kökünden veya herhangi bir dizinden çalıştırılabilir (`BASH_SOURCE[0]` ile depo kökünü otomatik çözer) |

---

## 3. `prepare-e2e-model.sh` Ayrıntıları

[`scripts/prepare-e2e-model.sh`](prepare-e2e-model.sh) betiği `set -euo pipefail` ile çalışır ve izole E2E ortamının ihtiyaç duyduğu model dosyalarını `ml/artifacts/e2e/` dizini altında hazırlar:

1. **Hedef Çıktı Dosyaları (`ml/artifacts/e2e/`):**
   - `target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib`
   - `model_metadata.json`
   - `model_card.md`
2. **Önceden Mevcut Dosya Kontrolü (Önemli Davranış Notu):**
   - Betik, başlangıçta yukarıdaki üç dosyanın tamamının diskte dosya olarak mevcut olup olmadığını (`[[ -f ... ]]`) kontrol eder.
   - **Üç dosya da önceden mevcutsa betik yeni eğitim çalıştırmadan doğrudan `exit 0` ile başarılı şekilde çıkar.**
   - **Dikkat:** Bu kontrol yalnızca dosyaların varlığını denetler; dosyaların içerik güncelliğini, model sürüm uyumluluğunu veya SHA-256 bütünlüğünü doğrulamaz. Yeniden üretim gerektiğinde `ml/artifacts/e2e/` altındaki ilgili dosyalar silinip betik tekrar çalıştırılmalıdır.
3. **Python Yorumlayıcı Seçimi (`PYTHON_BIN`):**
   - `PYTHON_BIN` ortam değişkeni verilmişse doğrudan o yorumlayıcı kullanılır.
   - Verilmemişse sırasıyla önce depo içindeki `.venv/bin/python` (çalıştırılabilir ise), ardından sistem `PATH` üzerindeki `python3` denenir.
   - İkisi de bulunamazsa hata mesajıyla `exit 1` döner.
4. **Model Üretimi:**
   - `ml/artifacts/e2e/` dizinini oluşturur (`mkdir -p`) ve depo kökünde aşağıdaki modülü çağırır:
     ```bash
     "$PYTHON_BIN" -m ml.src.models.build_final_model \
       --artifact-path "$ARTIFACT_PATH" \
       --metadata-path "$METADATA_PATH" \
       --model-card-path "$MODEL_CARD_PATH"
     ```
   - Bu çağrı Git tarafından izlenen `ml/reports/modeling/final_model/` dosyalarına dokunmaz; yalnızca `.gitignore` kapsamındaki `ml/artifacts/e2e/` dizinine yazar.
5. **Çıktı Doğrulaması:**
   - Modül çağrısından sonra üç çıktı dosyasının da gerçekten oluşturulduğunu (`-f`) tekrar kontrol eder; herhangi biri eksikse `exit 1` ile sonlanır.

---

## 4. Kullanım Örnekleri

Depo kökünden varsayılan Python çözümüyle:

```bash
./scripts/prepare-e2e-model.sh
```

Belirli bir Python yorumlayıcısı ile:

```bash
PYTHON_BIN=.venv/bin/python ./scripts/prepare-e2e-model.sh
```

---

## 5. Güvenlik ve Kapsam Sınırı

Kaynak kod ([`scripts/prepare-e2e-model.sh`](prepare-e2e-model.sh), [`compose.e2e.yaml`](../compose.e2e.yaml) ve [`ml/src/models/build_final_model.py`](../ml/src/models/build_final_model.py)) temelinde bu betiğin kesin sınırları şunlardır:

- **Yalnızca E2E Prototip Artifact Hazırlığı:** Üretilen dosyalar yalnızca tam yığın E2E test ortamında (`compose.e2e.yaml`) `ml-inference` ve `db-bootstrap` servislerine salt-okunur (`:ro`) bağlanmak üzere oluşturulur; Git deposuna eklenmez.
- **Üretim Dağıtımı veya Promotion Değildir:** Betik herhangi bir üretim model dağıtımı (deployment) veya model terfi (promotion) işlemi gerçekleştirmez.
- **Üretim Modelini Aktive Etmez:** Herhangi bir `ModelVersion` kaydını aktif duruma getirmez; E2E ortamındaki izole model aktivasyonu yalnızca `compose.e2e.yaml` içindeki `db-bootstrap` (`ChurnIntelligence.E2EBootstrap`) tarafından yürütülür.
- **Veritabanına Bağlanmaz:** Betik yalnızca yerel dosya sisteminde ML artifact çıktıları üretir; üretim veya harici PostgreSQL/Neon veritabanlarına hiçbir bağlantı kurmaz.

---

## İlgili Dokümanlar

- Tam yığın E2E kurulumu ve doğrulama akışı: [`docs/operations/e2e-and-release-readiness.md`](../docs/operations/e2e-and-release-readiness.md)
- Docker CI ve `full-stack-e2e` hattı: [`.github/workflows/README.md`](../.github/workflows/README.md)
- Çalışma zamanı ve ortam izolasyonu kararı: [`docs/decisions/ADR-0010-runtime-isolation-and-e2e-bootstrap.md`](../docs/decisions/ADR-0010-runtime-isolation-and-e2e-bootstrap.md)
