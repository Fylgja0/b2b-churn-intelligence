# Kiracı CSV Veri İçe Aktarma API Rehberi (`DataImportsController`)

## 1. Amaç ve Kapsam

`DataImportsController`, kimliği doğrulanmış ve yazma yetkisine sahip kiracı kullanıcılarının (`owner`, `admin`, `analyst`) kendi kiracılarına (`Account` ve `Subscription`) RFC 4180 uyumlu CSV dosyalarını HTTP API üzerinden önizlemesini (`preview`) ve atomik olarak içe aktarmasını (`apply`) sağlar.

- Bu iş akışı **yalnızca aktif kiracı kapsamındaki `Account` ve `Subscription` kayıtlarını** işler.
- `ModelVersion` metadata veya artifact aktarımı yapmaz; model yönetimi CLI araçlarıyla yapılır.
- CLI tabanlı `ChurnIntelligence.HistoricalImport` aracının davranışı değiştirilmez.

---

## 2. Endpoint Sözleşmesi ve Yetkilendirme

| Method | Route | Policy | Zorunlu Başlıklar | İçerik Türü |
| --- | --- | --- | --- | --- |
| `POST` | `/api/data-imports/preview` | `TenantWrite` (`owner`, `admin`, `analyst`) | `Authorization: Bearer <jwt>`, `X-Tenant-Id: <guid>` | `multipart/form-data` |
| `POST` | `/api/data-imports/apply` | `TenantWrite` (`owner`, `admin`, `analyst`) | `Authorization: Bearer <jwt>`, `X-Tenant-Id: <guid>` | `multipart/form-data` |

### Güvenlik Kuralları

- İstek gövdesinden veya form alanlarından `tenantId`, kullanıcı kimliği, rol, veritabanı bilgisi veya dosya yolu kabul edilmez.
- Aktif kiracı kimliği yalnızca `TenantResolutionMiddleware` tarafından doldurulan `ITenantContext` üzerinden çözülür.
- `viewer` rolü `403 Forbidden` alır; kimliksiz istekler `401 Unauthorized`, eksik `X-Tenant-Id` `400 Bad Request`, erişilemeyen/geçersiz kiracı `404 Not Found` döner.

---

## 3. Multipart Form Alanları ve Yükleme Sınırları

Her iki endpoint de üç zorunlu `.csv` dosyası bekler:

| Form Alanı | Açıklama | Zorunlu |
| --- | --- | --- |
| `plansFile` | `plan_id` → `plan_name` eşleştirme tablosu (ayrı Plan tablosu oluşturulmaz) | Evet |
| `accountsFile` | Kiracı hesap kayıtları | Evet |
| `subscriptionsFile` | Kiracı abonelik kayıtları | Evet |

### Sınırlar

- **Maksimum toplam multipart istek boyutu:** `10 MiB` (`10.485.760` byte). Bu sınır üç dosyanın toplam boyutunu ve multipart form başlık/sınır yükünü (overhead) kapsar; dosya başına ayrı 10 MiB kotası değildir. Aşılması durumunda `400` veya `413` döner.
- **Maksimum satır sayısı:** Dosya başına `50.000` veri satırı (`TenantDataImportService.MaxRowsPerFile`).
- **Dosya doğrulaması ve akış işleme:** Boş dosyalar (`0` byte) ve `.csv` uzantısı taşımayan dosya adları `400 Bad Request` ile reddedilir. Uygulama yüklenen dosyaları kullanıcı dosya adıyla diske kaydetmez ve kalıcı dosya oluşturmaz; akışlar (`Stream`) doğrudan okunur. (Not: ASP.NET Core multipart form işleme katmanı, yapılandırmaya ve yük boyutuna bağlı olarak istek işleme sırasında geçici dosya tamponlaması yapabilir.)

---

## 4. CSV Şablonları ve Doğrulama Kuralları

### `plans.csv`

```csv
plan_id,plan_name
PLN_STARTER,Starter
PLN_PRO,Pro
```

### `accounts.csv`

```csv
account_id,created_at,region,segment,acquisition_channel
A1,2024-01-10,EMEA,SMB,organic
A2,2024-02-15,,Mid-Market,paid_search
```

### `subscriptions.csv`

```csv
subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr
S1,A1,PLN_STARTER,2024-01-15,,active,5,49.00
S2,A2,PLN_PRO,2024-02-20,2024-06-20,cancelled,12,199.50
```

### Doğrulama Semantiği

- Tüm zorunlu başlıklar eksiksiz olmalıdır.
- Dosya içi yinelenen `plan_id`, `account_id` veya `subscription_id` değerleri reddedilir (`400`).
- Bilinmeyen `account_id` veya `plan_id` referansları reddedilir (`400`).
- `status` değeri yalnızca `active`, `cancelled`, `paused`, `trial` olabilir (`SubscriptionStatuses.Allowed`).
- `mrr` değeri `0` ile `9999999999.99` arasında ve en fazla 2 ondalık basamaklı olmalıdır.
- `seats` (verilmişse) pozitif tam sayı olmalıdır.
- Tarihler `yyyy-MM-dd` ISO biçiminde olmalıdır; `ended_at`, `started_at` tarihinden önce olamaz.
- `created_at` veya `started_at` tarihi eksik olan satırlar sessizce gizlenmez; `skippedRecords` listesinde nedeni ile raporlanır (atlanan hesaba bağlı abonelikler de atlanır).

---

## 5. Preview, Apply ve Çift Kayıt Politikası

- **Preview (`POST /api/data-imports/preview`):** CSV'leri doğrular, mevcut kiracı kayıtlarını okur, oluşturulacak ve atlanacak sayıları hesaplar. Veritabanına **hiçbir yazma yapmaz** (`applied: false`, `accountsCreated: 0`, `subscriptionsCreated: 0`).
- **Apply (`POST /api/data-imports/apply`):** Önceki bir preview sonucuna güvenmez; yüklenen dosyaları yeniden doğrular ve tüm yeni `Account` / `Subscription` eklemelerini **tek bir veritabanı transaction'ı içinde atomik olarak** yazar. Herhangi bir hata durumunda tüm yazmalar geri alınır (rollback).
- **Idempotency ve Mevcut Kayıtların Korunması:** Mevcut `external_account_id` ve `external_subscription_id` kayıtları atlanır ve **üzerine yazılmaz**. Mevcut bir aboneliğin kaynak CSV'de farklı bir hesaba bağlanması `400 Bad Request` ile reddedilir.
- **Eşzamanlı Çakışma Koruması:** Veritabanındaki benzersiz indeksler (`uq_accounts_tenant_external`, `uq_subscriptions_tenant_external`) eşzamanlı içe aktarmalarda son savunma hattıdır; ihlal durumunda transaction geri alınır ve `409 Conflict` (`ProblemDetails`) dönülür.

---

## 6. Örnek Yanıt (`TenantDataImportReport`)

### Preview Yanıtı (`200 OK`)

```json
{
  "tenantId": "01941234-5678-7abc-8def-0123456789ab",
  "applied": false,
  "totalPlanRows": 2,
  "totalAccountRows": 2,
  "importableAccounts": 1,
  "existingAccounts": 0,
  "accountsToCreate": 1,
  "accountsCreated": 0,
  "totalSubscriptionRows": 2,
  "importableSubscriptions": 1,
  "existingSubscriptions": 0,
  "subscriptionsToCreate": 1,
  "subscriptionsCreated": 0,
  "skippedRecords": [
    {
      "entityType": "Account",
      "externalId": "A_SKIP",
      "reason": "Missing required created_at date in accounts.csv."
    },
    {
      "entityType": "Subscription",
      "externalId": "S_SKIP",
      "reason": "References account 'A_SKIP' which was skipped due to missing created_at date."
    }
  ]
}
```

### Apply Yanıtı (`200 OK`)

```json
{
  "tenantId": "01941234-5678-7abc-8def-0123456789ab",
  "applied": true,
  "totalPlanRows": 2,
  "totalAccountRows": 2,
  "importableAccounts": 2,
  "existingAccounts": 0,
  "accountsToCreate": 2,
  "accountsCreated": 2,
  "totalSubscriptionRows": 2,
  "importableSubscriptions": 2,
  "existingSubscriptions": 0,
  "subscriptionsToCreate": 2,
  "subscriptionsCreated": 2,
  "skippedRecords": []
}
```

---

## 7. Frontend (`/data-imports`) ve BFF Akışı

- **Sayfa ve Yetki:** `/data-imports` sayfası yalnızca `owner`, `admin` ve `analyst` rollerine işlem kontrollerini gösterir; `viewer` rolü salt okunur uyarı görür ve doğrudan BFF istekleri de backend tarafından `403 Forbidden` ile reddedilir.
- **BFF Uçları:** `POST /api/data-imports/preview` ve `POST /api/data-imports/apply` Next.js Route Handler'ları CSRF `Origin` doğrulaması, HttpOnly oturum/tenant çerez kontrolü (`ci_access_token`, gerektiğinde `ci_refresh_token` / `ci_refresh_idempotency_key` ile şeffaf yenileme ve `ci_active_tenant`) ve `Cache-Control: no-store` uygular; istemciden gelen `FormData` yalnızca üç CSV dosya alanını içerecek şekilde backend'e iletilir (`Content-Type` sınırı runtime tarafından oluşturulur).
- **Önizleme Geçersizleştirme ve Onay:** Seçilen dosyalarda herhangi bir değişiklik yapıldığında önceki önizleme raporu sıfırlanır. `Veritabanına Uygula` işlemi öncesinde onay penceresi gösterilir ve backend uygulama sırasında dosyaları yeniden doğrular.
