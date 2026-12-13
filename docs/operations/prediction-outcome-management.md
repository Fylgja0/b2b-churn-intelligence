# Tahmin Sonuçlarının Kaydedilmesi ve Gözlem Penceresi

Bu belge, üretilen churn tahminlerinin (`ChurnPrediction`) sonradan gözlemlenen gerçek sonuçlarla (`PredictionOutcome`) eşleştirilmesini, API sözleşmesini ve hedef ufka dayalı gözlem penceresi doğrulama kurallarını açıklar.

---

## 1. Amaç

- `ChurnPrediction`, belirli bir `PredictionRun` kapsamında bir abonelik için üretilen kalibre churn olasılığını temsil eder.
- `PredictionOutcome`, aynı tahmin için sonradan gözlemlenen gerçek churn sonucunu (`observed_churn`) kaydeder.
- Gerçekleşen sonuç henüz bilinmiyorsa `PredictionOutcome` kaydı oluşturulmaz.
- Her tahmin kaydı için en fazla **bir** `PredictionOutcome` kaydı bulunabilir (`uq_prediction_outcomes_tenant_prediction`).

---

## 2. API Sözleşmesi ve Yetkilendirme

**Route:** `/api/prediction-runs/{predictionRunId}/predictions/{predictionId}/outcome`

Tüm istekler tenant kapsamındadır (`[RequireTenant]`, `X-Tenant-Id` zorunlu başlığı ve `Authorization: Bearer <access_token>` gereklidir). Farklı bir kiracıya ait tahmin veya çalıştırma kayıtlarına erişilemez.

### `GET`

- **Yetki:** `TenantPolicies.TenantRead` (`owner`, `admin`, `analyst`, `viewer`)
- **`200 OK`:** Tahmine ait outcome kaydı mevcutsa `PredictionOutcomeDto` döner.
- **`404 Not Found`:** Outcome kaydı yoksa (veya ilgili tahmin aktif tenant kapsamında bulunamıyorsa).

### `POST`

- **Yetki:** `TenantPolicies.TenantWrite` (`owner`, `admin`, `analyst`; `viewer` için `403 Forbidden`)
- **İstek alanları:** `observedChurn` (zorunlu `bool`), `outcomeDate` (koşullu `DateOnly?`), `outcomeSource` (zorunlu `string`).
- **Yanıt kodları:**
  - **`201 Created`:** Outcome başarıyla kaydedildi (`Location` başlığıyla `GET` yoluna işaret eder).
  - **`400 Bad Request`:** Giriş veya tarih doğrulama hatası (`ProblemDetails` / `ValidationProblem`).
  - **`404 Not Found`:** İlgili `predictionRunId` / `predictionId` aktif kiracı kapsamında bulunamadı.
  - **`409 Conflict`:** Aynı tahmin için zaten bir outcome kaydı mevcutsa (`AlreadyExists`), negatif sonuç için gözlem penceresi henüz tamamlanmamışsa (`ObservationWindowIncomplete`) veya ilgili çalıştırma `historical_demo` / doğrulanmamış model çalıştırmasıysa (`NonOperationalPredictionRun`).

`ObservedAt` ve `CreatedAt` zaman damgaları istemciden alınmaz; sunucu tarafında `TimeProvider` (UTC) ile üretilir.

---

## 3. Desteklenen Hedefler ve Gözlem Penceresi Süreleri

Gözlem penceresi süresi sabit 365 gün olarak varsayılmaz; tahminin bağlı olduğu `PredictionRun.ObservationDate` (`T0`) ve ilişkili `ModelVersion.TargetName` alanı üzerinden `TargetHorizonResolver` ile çözümlenir:

| Hedef (`ModelVersion.TargetName`) | Gözlem Penceresi |
|---|---:|
| `target_churn_90d` | 90 gün |
| `target_churn_180d` | 180 gün |
| `target_churn_365d` | 365 gün |

Desteklenmeyen veya bilinmeyen bir hedef adı için sessizce 365 güne düşülmez (fallback yapılmaz); doğrulama hatası (`400 Bad Request`) döndürülür.

---

## 4. Gerçekleşen Churn (`ObservedChurn = true`)

- `OutcomeDate` zorunludur ve `DateOnly.MinValue` olamaz.
- Gerçek churn tarihi `T0` (`PredictionRun.ObservationDate`) tarihinden kesinlikle sonra olmalıdır.
- Tarih, gözlem penceresinin son günü dahil olmak üzere pencere içinde yer almalıdır:
  `T0 < OutcomeDate <= T0 + horizon`
- `OutcomeDate`, mevcut UTC takvim tarihinden ileri olamaz (gelecek tarih reddedilir).
- Tüm koşullar sağlandığında outcome kaydedilir ve `outcome_date` alanında gerçek churn tarihi saklanır.

---

## 5. Gerçekleşmeyen Churn (`ObservedChurn = false`)

- `OutcomeDate` kesinlikle **`null`** olmalıdır (tarih gönderilirse `400 Bad Request` döner).
- Negatif sonuç yalnızca gözlem penceresinin **tamamı** geçtikten sonra kaydedilebilir.
- Pencere bitiş günü (`windowEndDate = T0 + horizon`) dahil olmak üzere pencere içindeki günlerde negatif sonuç kabul edilmez ve **`409 Conflict`** (`ObservationWindowIncomplete`) döndürülür.
- Negatif sonucun kaydedilebileceği ilk geçerli gün, pencere bitiş tarihinden sonraki UTC takvim günüdür (`windowEndDate + 1 gün`).

**Örnek:**
- `T0 = 2024-12-31` ve hedef `target_churn_365d` (365 gün) ise pencere sonu `2025-12-31` tarihidir.
- `2025-12-31` UTC gününde negatif sonuç kaydedilemez (`409 Conflict`).
- Negatif sonucun kaydedilebileceği en erken tarih **`2026-01-01` UTC** günüdür.

---

## 6. Diğer Doğrulamalar

- `OutcomeSource` boş veya yalnızca boşluk karakterlerinden oluşamaz.
- Baştaki ve sondaki boşluklar kırpılır (trim).
- Normalize edilmiş `OutcomeSource` en fazla **64 karakter** olabilir.
- Aynı tahmin için ikinci bir outcome kaydı oluşturulamaz (`409 Conflict` ve veritabanı unique kısıtı `uq_prediction_outcomes_tenant_prediction`).
- Veritabanı `CHECK` kısıtı (`ck_prediction_outcomes_date_consistency`), `observed_churn = true` iken `outcome_date IS NOT NULL`, `observed_churn = false` iken `outcome_date IS NULL` tutarlılığını yerel düzeyde de zorunlu kılar.

---

## 7. Veri Bütünlüğü ve Tarih Aralığı Sınırları

- Gözlem penceresi hesaplanırken `PredictionRun.ObservationDate` ve ilişkili `ModelVersion.TargetName` kullanılır.
- `DateOnly` sınırlarını aşan uç gözlem tarihleri (`T0 + horizon > DateOnly.MaxValue`) kontrollü doğrulama hatası (`400 Bad Request`, `ObservationDate`) olarak ele alınır; sunucu hatası üretilmez.
- Pencere sonunun tam olarak `DateOnly.MaxValue` (`9999-12-31`) olduğu sınır durumunda:
  - **Pozitif sonuç (`ObservedChurn = true`)** için pencere sonu temsil edilebildiğinden geçerli koşullar altında kayıt kabul edilir.
  - **Negatif sonuç (`ObservedChurn = false`)** için pencere sonrası ilk UTC günü (`windowEndDate + 1`) `DateOnly` sınırları içinde temsil edilemediğinden işlem kontrollü doğrulama hatası (`400 Bad Request`) döner.

---

## 8. İlgili Belgeler

- [Tarihsel Tahmin Çalıştırma](historical-prediction-execution.md)
- [Model Sürümü Yönetişimi](model-version-governance.md)
