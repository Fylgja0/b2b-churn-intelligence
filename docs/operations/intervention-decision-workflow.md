# Müdahale Karar Motoru ve Yaşam Döngüsü (Intervention Decision Workflow)

Bu doküman, tamamlanmış bir `PredictionRun` sonucunu **Top-K kapasite politikaları** ile müdahale önerilerine (`InterventionRecommendation`) dönüştürme, önerileri tenant üyelerine atama, durum geçişlerini yönetme ve append-only müdahale olay geçmişini (`InterventionEvent`) izleme akışını açıklar.

> [!IMPORTANT]
> **Prototip ve Karar Destek Kapsamı:** Mevcut churn modeli (`1.0.0-prototype`), `T0 = 2024-12-31` / `cutoff = 2025-12-31` tarihsel kohortu üzerinde eğitilmiş bir prototiptir ve bağımsız bir hold-out doğrulama seti bulunmamaktadır. Bu modül **otomatik indirim, kampanya veya müşteri aksiyonu üretmez**; yalnızca öncelikli elde tutma incelemesi (`recommendation_type = "retention_review"`) için karar destek sağlar.

---

## 1. Yetkilendirme ve Tenant İzolasyonu

Tüm endpoint'ler `[RequireTenant]` kapsamındadır ve şu başlıkları zorunlu kılar:
- `Authorization: Bearer <access_token>`
- `X-Tenant-Id: <tenant_guid>`

| İşlem | Politika | İzin Verilen Roller |
| --- | --- | --- |
| Okuma (`GET`) | `TenantPolicies.TenantRead` | `owner`, `admin`, `analyst`, `viewer` |
| Yazma (`POST`, `PATCH`) | `TenantPolicies.TenantWrite` | `owner`, `admin`, `analyst` (`viewer` → `403 Forbidden`) |

- `ActorUserId` yalnızca doğrulanmış JWT `sub` claim'inden okunur; istek gövdesinden kabul edilmez ve taklit (spoof) edilemez.
- Tüm sorgu ve yazma işlemleri `AppDbContext` global query filter ve tenant yazma korumasıyla izole edilir; başka tenant veya başka run'a ait öneriler için `404 Not Found` dönülür.

---

## 2. Top-K Karar Motoru ve Idempotency

Desteklenen kapasite yüzdeleri: **`5`**, **`10`**, **`15`**, **`20`** (diğer değerler `400 Bad Request` ile reddedilir).

Seçim formülü:

$$
K = \max\left(
1,
\left\lfloor
\frac{\text{total\_scored} \times \text{capacity\_pct}}{100}
\right\rfloor
\right)
$$

- Örnek: `total_scored = 1242`, `capacity_pct = 10` için $K = 124$ öneri üretilir (`rule_code = "TOP_K_10_PERCENT"`).
- Yalnızca `status = "completed"` ve `total_scored > 0` olan `PredictionRun` kayıtları kullanılabilir; tahmin sayısı ve `1..N` kesintisiz `rank_position` sırası doğrulanır.
- Tahminler `rank_position ASC, id ASC` sırasıyla deterministik olarak seçilir; her önerinin `priority_rank` değeri orijinal `churn_predictions.rank_position` değerini korur.
- `rule_context` JSONB alanında politika snapshot'ı saklanır (`policy`, `policy_version`, `capacity_pct`, `total_scored`, `selected_count`, `cutoff_probability`).

### Idempotency ve Eşzamanlılık

- `uq_recommendations_pred_rule (tenant_id, churn_prediction_id, rule_code)` benzersiz indeksi aynı tahmin ve politika için çift kayıt oluşmasını engeller.
- İlk geçerli istek önerileri ve `created` olaylarını tek atomik `SaveChangesAsync` işleminde yazar ve **`201 Created`** (`alreadyGenerated: false`) döner.
- Aynı `PredictionRun` ve aynı `capacityPct` tekrar istendiğinde mevcut küme beklenen seçimle birebir eşleşiyorsa yeni kayıt oluşturulmaz ve **`200 OK`** (`alreadyGenerated: true`, `createdCount: 0`) döner.
- Mevcut küme beklenen seçimle tutarsızsa **`409 Conflict`** döner.
- Farklı kapasite yüzdeleri (örn. `%5` ve `%10`) aynı run için ayrı `rule_code` ile ayrı öneri kümeleri üretebilir.
- Eşzamanlı aynı isteklerde `uq_recommendations_pred_rule` ihlali kontrollü olarak yakalanır, bekleyen eklemeler detach edilir ve mevcut küme doğrulanarak idempotent yanıt dönülür.

---

## 3. Durum Geçişleri ve Olay Türleri

### İzin Verilen Durum Geçişleri

| Mevcut Durum | Hedef Durum | Üretilen Olay (`event_type`) |
| --- | --- | --- |
| `pending` | `in_progress` | `status_changed` |
| `pending` | `dismissed` | `dismissed` |
| `in_progress` | `completed` | `completed` |
| `in_progress` | `dismissed` | `dismissed` |

- `completed` ve `dismissed` **terminal** durumlardır; geriye dönüşe ve atama değişikliğine izin verilmez (`409 Conflict`).
- Geçersiz tüm durum geçişleri `409 Conflict` döner.

### Müdahale Olay Türleri ve Kanallar

- **Sistem/yaşam döngüsü olayları (`channel = "system"`):** `created`, `assigned`, `status_changed`, `completed`, `dismissed` (yalnızca ilgili iş akışı endpoint'leri tarafından atomik olarak oluşturulur; kullanıcı event endpoint'inden taklit edilemez).
- **Kullanıcı kaynaklı olaylar:** `contacted`, `offer_sent`.
- **Kullanıcı kanalları:** `email`, `call`, `meeting`, `in_app` (`system` kanalı kullanıcı isteklerinde `400 Bad Request` ile reddedilir).
- `intervention_events` tablosu **append-only** kuralıyla korunur; güncelleme ve silme işlemleri `AppDbContext` seviyesinde engellenir.

---

## 4. API Endpoint'leri

> [!NOTE]
> **Prototip / Demo Yazma Koruması:** Aşağıdaki tüm yazma uçları (`POST` / `PATCH`), `run_type = "historical_demo"` veya `validation_status != "validated"` olan çalıştırmalarda **`409 Conflict`** (`NonOperationalPredictionRun`) ile reddedilir. Mevcut öneri listesi ve detayını okumak için `GET /api/prediction-runs/{predictionRunId}/recommendations` ve `GET /api/prediction-runs/{predictionRunId}/recommendations/{recommendationId}` (`TenantRead`) uçları kullanılır.

### 4.1. Top-K Öneri Üretimi

`POST /api/prediction-runs/{predictionRunId}/recommendations/generate` (`TenantWrite`)

İstek:
```json
{
  "capacityPct": 10
}
```

Yanıt (`201 Created` ilk üretim / `200 OK` tekrarlı idempotent istek):
```json
{
  "predictionRunId": "0195a1b2-c3d4-7000-8000-000000000001",
  "capacityPct": 10,
  "ruleCode": "TOP_K_10_PERCENT",
  "totalScored": 1242,
  "selectedCount": 124,
  "createdCount": 124,
  "alreadyGenerated": false,
  "cutoffProbability": 0.456789
}
```

Hata kodları: `400` (geçersiz kapasite), `404` (run bulunamadı), `409` (run tamamlanmamış / boş / operasyonel olmayan demo veya doğrulanmamış model çalıştırması / mevcut küme uyuşmazlığı).

### 4.2. Öneri Atama / Atamayı Kaldırma

`PATCH /api/prediction-runs/{predictionRunId}/recommendations/{recommendationId}/assignee` (`TenantWrite`)

İstek (`null` gönderilirse atama kaldırılır):
```json
{
  "assignedToUserId": "01950000-0000-7000-8000-000000000099"
}
```

- Atanan kullanıcı aktif tenant'ın aktif bir `TenantMember` kaydı olmalıdır (aksi halde `400 Bad Request`).
- Aynı kullanıcı zaten atanmışsa (veya zaten boş atama tekrar boşaltılırsa) no-op kabul edilir: `concurrency_version` artırılmaz ve gereksiz `assigned` olayı oluşturulmaz.
- Terminal durumlarda (`completed`, `dismissed`) `409 Conflict` döner.
- Eşzamanlı güncelleme çakışmalarında (`DbUpdateConcurrencyException`) `409 Conflict` döner ve başarısız işlemin olayı veritabanına yazılmaz.

### 4.3. Öneri Durumu Güncelleme

`PATCH /api/prediction-runs/{predictionRunId}/recommendations/{recommendationId}/status` (`TenantWrite`)

İstek (`notes` opsiyonel, en fazla `2000` karakter):
```json
{
  "status": "in_progress",
  "notes": "Müşteri incelemesi başlatıldı."
}
```

- Başarılı güncelleme güncel `InterventionRecommendationDto` (`200 OK`) döner ve `event_payload` içinde `previous_status` / `new_status` bilgisini kaydeder.
- Geçerli her durum geçişi `concurrency_version` alanını `1` artırır; eşzamanlı güncelleme çakışmasında (`DbUpdateConcurrencyException`) `409 Conflict` döner ve başarısız geçiş için event kaydı bırakılmaz.
- Hata kodları: `400` (geçersiz durum veya 2000 karakteri aşan not), `404` (öneri bulunamadı), `409` (geçersiz geçiş veya optimistic concurrency çakışması).

### 4.4. Müdahale Olayı Kaydetme

`POST /api/prediction-runs/{predictionRunId}/recommendations/{recommendationId}/events` (`TenantWrite`)

İstek (`notes` ve `eventPayload` opsiyonel):
```json
{
  "eventType": "contacted",
  "channel": "email",
  "notes": "Müşteriyle yenileme süreci hakkında görüşüldü."
}
```

- Yanıt: `201 Created` ve `InterventionEventDto`.
- `completed` ve `dismissed` terminal durumlarındaki öneriler yeni kullanıcı müdahale olaylarına (`contacted`, `offer_sent`) kapalıdır ve **`409 Conflict`** döner.
- Hata kodları: `400` (geçersiz `eventType`, `channel`, not uzunluğu veya geçersiz JSON `eventPayload`), `404` (öneri bulunamadı), `409` (öneri terminal durumda).

### 4.5. Olay Geçmişini Okuma

`GET /api/prediction-runs/{predictionRunId}/recommendations/{recommendationId}/events?page=1&pageSize=20` (`TenantRead`)

- Tenant-scoped, sayfalı (`PagedResult<InterventionEventDto>`) ve kronolojik (`occurred_at ASC, id ASC`) olay geçmişi döner.
- Yanlış `predictionRunId` veya başka tenant'a ait öneri için `404 Not Found` döner.

---

## 5. Optimistic Concurrency ve Veritabanı Migration Bilgisi

- `intervention_recommendations.concurrency_version` (`bigint NOT NULL DEFAULT 1`) alanı EF Core concurrency token olarak yapılandırılmıştır.
- Gerçek bir atama veya durum değişikliği yapıldığında öneri kaydıyla birlikte `concurrency_version` atomik olarak `1` artırılır; eşzamanlı çakışmada `DbUpdateConcurrencyException` yakalanır, bekleyen tracked değişiklikler temizlenir ve istemciye `409 Conflict` (`ProblemDetails`) döndürülür.
- Bu PR kapsamında iki EF Core migration oluşturulmuştur:
  1. `20261209162641_AddInterventionEventStatusChangedType` — `ck_intervention_events_type` check constraint'ine `'status_changed'` ekler.
  2. `20261209165201_AddInterventionRecommendationConcurrencyVersion` — `intervention_recommendations` tablosuna `concurrency_version bigint NOT NULL DEFAULT 1` kolonunu ekler.
- Mevcut önceki migration'lar değiştirilmemiştir; migration'lar gerçek Neon veritabanında çalıştırılmamış, temiz PostgreSQL Testcontainers veritabanları üzerinde doğrulanmıştır.
