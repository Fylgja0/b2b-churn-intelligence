# ML Veri Hazırlık ve Zaman Noktası (Point-in-Time) Denetim Raporu

## 1. Hazırlık Kararları

- **Keşifsel Araştırma Durumu:** `allowed_with_constraints`
- **Üretim Adayı Durumu (Genel Modeller):** `blocked`
- **Faturalandırma Özelliği Uygunluğu:** `restricted_to_subset_only` (tüm popülasyon için uygunluk: `False`)
- **Kaynak Kapsamı Bağımsız Doğrulandı mı?:** `False`
- **Bağımsız Dış Tutma (External Holdout) Mevcut mu?:** `False`

### Engelleyici Nedenler (Üretim Adayı)
- `source_coverage.independently_verified` değeri `false` durumundadır: kesim tarihine kadar etiket gözlemlenebilirliği bağımsız olarak doğrulanmamış, yalnızca kaynak beyanına dayanmaktadır.
- Dokunulmamış bağımsız bir dış tutma (external holdout) veri seti bulunmamaktadır; mevcut 2024 kohortu önceki deneylerde yeniden kullanılmıştır.
- Model özellikleri bağımsız kaynak güvenilirliği veya tarihsel anlık görüntü (historical snapshot) doğrulamasından yoksundur: `region`, `region_missing_flag`, `segment`, `acquisition_channel`, `account_age_days_at_t0`, `subscription_tenure_days_at_t0`, `subscription_start_month`, `plan_name`

### Faturalandırma Özelliği Uygunluk Notu
- Faturalandırma kayıtları `120/2000` (%6.00) aboneliği kapsamaktadır; yalnızca belirli bir alt kümeyle sınırlı olduğundan tüm popülasyona yönelik faturalandırma özelliklerini desteklemez. Ancak faturalandırma dışındaki modeller yalnızca bu kapsam eksikliği nedeniyle engellenmemektedir.

### Keşifsel Araştırma Kısıtları
- Özellik ve model keşfi için yalnızca eğitim verisine dayalı çapraz doğrulama (training-only CV) kullanın; 2024 kohortunu bağımsız bir dış tutma (holdout) seti olarak değerlendirmeyin.
- Kapsanan alt kümeden türetilen faturalandırma özelliklerini tüm popülasyona genellemeyin.
- Tüm raporlarda `T0` sınırına bağlı tarih türetimi ile bağımsız kaynak olay güvenilirliğini açıkça birbirinden ayırın.

## 2. Faturalandırma Kapsamı ve Sıralı Kimlik (Sorted-ID) Özeti (Tanımlayıcı)

- **Faturalar (Invoices):** `120/2000` (`%6.00`), sıra aralığı `0`–`119`, öncü blok oranı `%100.00`, sezgisel kimlik-sırası yoğunlaşması: `True`
- **Ödemeler (faturalar üzerinden birleştirilmiş):** `118/2000` (`%5.90`), sıra aralığı `0`–`117`, öncü blok oranı `%100.00`, sezgisel kimlik-sırası yoğunlaşması: `True`
- *Sözlüksel (lexicographical) `subscription_id` sıralamasının gerçek kaynak oluşturma sırasını temsil ettiği doğrulanmamıştır; sezgisel yoğunlaşma nedensellik veya seçim yanlılığı (selection bias) kanıtı değildir.*

| Kohort $T_0$ | Uygun Abonelik | $T_0$ Öncesi/Anı Fatura | Abonelik Fatura Kapsamı | $T_0$ Öncesi/Anı Ödeme | Abonelik Ödeme Kapsamı |
|---|---:|---:|---:|---:|---:|
| 2023-12-31 | 660 | 210 | 33/660 (%5.00) | 202 | 30/660 (%4.55) |
| 2024-12-31 | 1242 | 917 | 78/1242 (%6.28) | 946 | 76/1242 (%6.12) |

## 3. Özelliklerin Zaman Noktası (Point-in-Time) Türetimi ve Kaynak Olay Güvenilirliği

| Özellik | Manifest Beyanı | Zaman Noktası (Point-in-Time) Türetimi | Kaynak Olay Güvenilirliği |
|---|---|---|---|
| `region` | `assumed` | `not_date_anchored_static_attribute` | `unverified_without_historical_snapshot` |
| `region_missing_flag` | `assumed` | `not_date_anchored_static_attribute` | `unverified_without_historical_snapshot` |
| `segment` | `assumed` | `not_date_anchored_static_attribute` | `unverified_without_historical_snapshot` |
| `acquisition_channel` | `verified` | `not_date_anchored_static_attribute` | `unverified_without_historical_snapshot` |
| `account_age_days_at_t0` | `verified` | `verified_from_t0_bounded_source_date` | `unverified_source_capture` |
| `subscription_tenure_days_at_t0` | `verified` | `verified_from_t0_bounded_source_date` | `unverified_source_capture` |
| `subscription_start_month` | `verified` | `verified_from_t0_bounded_source_date` | `unverified_source_capture` |
| `plan_name` | `assumed` | `not_date_anchored_static_attribute` | `unverified_without_historical_snapshot` |

## 4. Beyan Edilen Kapsam Penceresi Boyunca Zamansal Yoğunluk

| Tarih Sütunu | Geçerli | Eksik | En Erken Tarih | En Geç Tarih | Beyan Edilen Bitişten Önceki Gün | Sondaki Sıfır Çeyrekler | Ara Sıfır Çeyrekler |
|---|---:|---:|---|---|---:|---|---|
| `accounts.created_at` | 1999 | 1 | 2023-01-01 | 2025-09-30 | 92 | 2025Q4 | Yok |
| `subscriptions.started_at` | 1999 | 1 | 2023-01-08 | 2025-10-25 | 67 | Yok | Yok |
| `subscriptions.ended_at` | 410 | 1590 | 2023-04-26 | 2025-12-30 | 1 | Yok | Yok |
| `invoices.invoice_date` | 1999 | 1 | 2023-01-21 | 2025-12-28 | 3 | Yok | Yok |
| `payments.attempted_at` | 1999 | 1 | 2023-01-24 | 2025-12-27 | 4 | Yok | Yok |
