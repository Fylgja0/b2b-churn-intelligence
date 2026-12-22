# Veri Bütünlüğü ve Doğrulama Raporu

## 1. Doğrulama Özeti

- **Toplam Kontrol Sayısı**: 39
- **Başarılı Kontroller**: 39 ✅
- **Başarısız Kontroller**: 0 ❌
- **Genel Bütünlük Durumu**: BAŞARILI

## 2. Detaylı Kontrol Sonuçları

| Kategori | Kontrol Adı | Durum | Açıklama |
|---|---|:---:|---|
| Satır Sayıları | `row_counts_pre_post` | ✅ Geçti | Temizlik öncesi ve sonrası satır sayıları doğrulandı (tablo başına 1 mükerrer kayıt kaldırıldı). |
| Birincil Anahtar | `pk_uniqueness_plans` | ✅ Geçti | `plans` tablosundaki `plan_id` birincil anahtarının tekilliği ve boş olmaması doğrulandı. |
| Birincil Anahtar | `pk_uniqueness_accounts` | ✅ Geçti | `accounts` tablosundaki `account_id` birincil anahtarının tekilliği ve boş olmaması doğrulandı. |
| Birincil Anahtar | `pk_uniqueness_subscriptions` | ✅ Geçti | `subscriptions` tablosundaki `subscription_id` birincil anahtarının tekilliği ve boş olmaması doğrulandı. |
| Birincil Anahtar | `pk_uniqueness_invoices` | ✅ Geçti | `invoices` tablosundaki `invoice_id` birincil anahtarının tekilliği ve boş olmaması doğrulandı. |
| Birincil Anahtar | `pk_uniqueness_payments` | ✅ Geçti | `payments` tablosundaki `payment_id` birincil anahtarının tekilliği ve boş olmaması doğrulandı. |
| Yabancı Anahtar | `fk_subscriptions_account_id_to_accounts_account_id` | ✅ Geçti | `subscriptions.account_id` -> `accounts.account_id` yabancı anahtar (FK) ilişkisi geçti (0 NULL, 0 yetim kayıt). |
| Yabancı Anahtar | `fk_subscriptions_plan_id_to_plans_plan_id` | ✅ Geçti | `subscriptions.plan_id` -> `plans.plan_id` yabancı anahtar (FK) ilişkisi geçti (0 NULL, 0 yetim kayıt). |
| Yabancı Anahtar | `fk_invoices_subscription_id_to_subscriptions_subscription_id` | ✅ Geçti | `invoices.subscription_id` -> `subscriptions.subscription_id` yabancı anahtar (FK) ilişkisi geçti (0 NULL, 0 yetim kayıt). |
| Yabancı Anahtar | `fk_payments_invoice_id_to_invoices_invoice_id` | ✅ Geçti | `payments.invoice_id` -> `invoices.invoice_id` yabancı anahtar (FK) ilişkisi geçti (0 NULL, 0 yetim kayıt). |
| Eksik Değerler | `missing_values_audit` | ✅ Geçti | Eksik değer denetimi tamamlandı. Birincil anahtarlarda 0 NULL bulunmaktadır. |
| Kategorik Alanlar | `categorical_domain_accounts_region` | ✅ Geçti | `accounts` tablosundaki `region` kategorik alanı geçti (geçerli değer kümesi, nullability kuralı sağlandı: `nullable=True`, `nulls=479`). |
| Kategorik Alanlar | `categorical_domain_accounts_segment` | ✅ Geçti | `accounts` tablosundaki `segment` kategorik alanı geçti (geçerli değer kümesi, nullability kuralı sağlandı: `nullable=False`, `nulls=0`). |
| Kategorik Alanlar | `categorical_domain_accounts_acquisition_channel` | ✅ Geçti | `accounts` tablosundaki `acquisition_channel` kategorik alanı geçti (geçerli değer kümesi, nullability kuralı sağlandı: `nullable=False`, `nulls=0`). |
| Kategorik Alanlar | `categorical_domain_subscriptions_status` | ✅ Geçti | `subscriptions` tablosundaki `status` kategorik alanı geçti (geçerli değer kümesi, nullability kuralı sağlandı: `nullable=False`, `nulls=0`). |
| Kategorik Alanlar | `categorical_domain_subscriptions_plan_id` | ✅ Geçti | `subscriptions` tablosundaki `plan_id` kategorik alanı geçti (geçerli değer kümesi, nullability kuralı sağlandı: `nullable=False`, `nulls=0`). |
| Kategorik Alanlar | `categorical_domain_invoices_invoice_status` | ✅ Geçti | `invoices` tablosundaki `invoice_status` kategorik alanı geçti (geçerli değer kümesi, nullability kuralı sağlandı: `nullable=False`, `nulls=0`). |
| Kategorik Alanlar | `categorical_domain_payments_payment_status` | ✅ Geçti | `payments` tablosundaki `payment_status` kategorik alanı geçti (geçerli değer kümesi, nullability kuralı sağlandı: `nullable=False`, `nulls=0`). |
| Kategorik Alanlar | `categorical_domain_plans_plan_id` | ✅ Geçti | `plans` tablosundaki `plan_id` kategorik alanı geçti (geçerli değer kümesi, nullability kuralı sağlandı: `nullable=False`, `nulls=0`). |
| Kategorik Alanlar | `categorical_domain_plans_plan_name` | ✅ Geçti | `plans` tablosundaki `plan_name` kategorik alanı geçti (geçerli değer kümesi, nullability kuralı sağlandı: `nullable=False`, `nulls=0`). |
| Tarih Dönüşümü | `date_conversion_accounts_created_at` | ✅ Geçti | `accounts.created_at` tarih dönüşüm kontrolü GEÇTİ: 1999 dönüştürüldü, 1 ham eksik korundu, 0 hata. |
| Tarih Dönüşümü | `date_conversion_subscriptions_started_at` | ✅ Geçti | `subscriptions.started_at` tarih dönüşüm kontrolü GEÇTİ: 1999 dönüştürüldü, 1 ham eksik korundu, 0 hata. |
| Tarih Dönüşümü | `date_conversion_subscriptions_ended_at` | ✅ Geçti | `subscriptions.ended_at` tarih dönüşüm kontrolü GEÇTİ: 410 dönüştürüldü, 1590 ham eksik korundu, 0 hata. |
| Tarih Dönüşümü | `date_conversion_invoices_invoice_date` | ✅ Geçti | `invoices.invoice_date` tarih dönüşüm kontrolü GEÇTİ: 1999 dönüştürüldü, 1 ham eksik korundu, 0 hata. |
| Tarih Dönüşümü | `date_conversion_invoices_due_date` | ✅ Geçti | `invoices.due_date` tarih dönüşüm kontrolü GEÇTİ: 2000 dönüştürüldü, 0 ham eksik korundu, 0 hata. |
| Tarih Dönüşümü | `date_conversion_payments_attempted_at` | ✅ Geçti | `payments.attempted_at` tarih dönüşüm kontrolü GEÇTİ: 1999 dönüştürüldü, 1 ham eksik korundu, 0 hata. |
| Tarih Tutarlılığı | `date_order_subscriptions_started_vs_ended` | ✅ Geçti | `subscriptions.ended_at >= subscriptions.started_at` tarih tutarlılık kontrolü geçti. |
| Tarih Tutarlılığı | `date_order_account_created_vs_subscription_started` | ✅ Geçti | `subscriptions.started_at >= accounts.created_at` tarih tutarlılık kontrolü geçti. |
| Tarih Tutarlılığı | `date_order_invoice_date_vs_due_date` | ✅ Geçti | `invoices.due_date >= invoices.invoice_date` tarih tutarlılık kontrolü geçti. |
| Tarih Tutarlılığı | `date_order_invoice_date_vs_payment_attempted` | ✅ Geçti | `payments.attempted_at >= invoices.invoice_date` tarih tutarlılık kontrolü geçti. |
| Sayısal Geçerlilik | `numeric_range_plans_monthly_price` | ✅ Geçti | `plans` tablosunda `monthly_price >= 0` sayısal kuralı geçti. |
| Sayısal Geçerlilik | `numeric_range_plans_included_seats` | ✅ Geçti | `plans` tablosunda `included_seats > 0` sayısal kuralı geçti. |
| Sayısal Geçerlilik | `numeric_range_subscriptions_seats` | ✅ Geçti | `subscriptions` tablosunda `seats > 0` sayısal kuralı geçti. |
| Sayısal Geçerlilik | `numeric_range_subscriptions_mrr` | ✅ Geçti | `subscriptions` tablosunda `mrr >= 0` sayısal kuralı geçti. |
| Sayısal Geçerlilik | `numeric_range_invoices_amount_due` | ✅ Geçti | `invoices` tablosunda `amount_due >= 0` sayısal kuralı geçti. |
| Sayısal Geçerlilik | `numeric_range_payments_amount` | ✅ Geçti | `payments` tablosunda `amount >= 0` sayısal kuralı geçti. |
| Kapsam | `coverage_account_subscription_1to1` | ✅ Geçti | Hesap-Abonelik 1:1 ilişkisi doğrulandı (2,000 hesap = 2,000 abonelik, 0 uyumsuzluk). |
| Kapsam | `coverage_invoice_cohort_match` | ✅ Geçti | Fatura kohortu beklenen 120 abonelik ile eşleşiyor (`S000001 - S000120`, %6.0 kapsam). |
| Kapsam | `coverage_payments_and_invoices` | ✅ Geçti | Ödeme kapsamı doğrulandı: 1815 fatura genelinde ödemesi bulunan 118 abonelik, 0 yetim fatura referansı. |

## 3. İlişkisel Bütünlük (Foreign Keys)

- `subscriptions.account_id` → `accounts.account_id`: 0 NULL, 0 yetim kayıt (%100 geçerli)
- `subscriptions.plan_id` → `plans.plan_id`: 0 NULL, 0 yetim kayıt (%100 geçerli)
- `invoices.subscription_id` → `subscriptions.subscription_id`: 0 NULL, 0 yetim kayıt (%100 geçerli)
- `payments.invoice_id` → `invoices.invoice_id`: 0 NULL, 0 yetim kayıt (%100 geçerli)

## 4. Tarih Dönüşüm ve Gerçek Takvim Doğrulaması

Tarihler hem ISO biçimi hem de takvim geçerliliği (`datetime.strptime`) açısından denetlenmiş,
ham ve temizlenmiş tarihlerin aynı takvim gününü temsil ettiği doğrulanmıştır:
- `accounts.created_at`: 1 ham eksik korundu, 0 geçersiz takvim tarihi, 0 uyuşmazlık, 1,999 başarıyla dönüştürüldü.
- `subscriptions.started_at`: 1 ham eksik korundu, 0 geçersiz takvim tarihi, 0 uyuşmazlık, 1,999 başarıyla dönüştürüldü.
- `subscriptions.ended_at`: 1,590 aktif abonelik (doğal eksik) korundu, 0 geçersiz takvim tarihi, 0 uyuşmazlık, 410 başarıyla dönüştürüldü.
- `invoices.invoice_date`: 1 ham eksik korundu, 0 geçersiz takvim tarihi, 0 uyuşmazlık, 1,999 başarıyla dönüştürüldü.
- `invoices.due_date`: 0 ham eksik, 0 geçersiz takvim tarihi, 0 uyuşmazlık, 2,000 başarıyla dönüştürüldü.
- `payments.attempted_at`: 1 ham eksik korundu, 0 geçersiz takvim tarihi, 0 uyuşmazlık, 1,999 başarıyla dönüştürüldü.

## 5. Kategorik Alanlar ve Nullability Politikası

- `accounts.region`: Nullable (479 eksik bölge korundu, geçerli).
- `accounts.segment`: Zorunlu (0 NULL, geçerli).
- `accounts.acquisition_channel`: Zorunlu (0 NULL, geçerli).
- `subscriptions.status`: Zorunlu (0 NULL, geçerli).
- `subscriptions.plan_id`: Zorunlu (0 NULL, geçerli).
- `invoices.invoice_status`: Zorunlu (0 NULL, geçerli).
- `payments.payment_status`: Zorunlu (0 NULL, geçerli).
- `plans.plan_id`: Zorunlu PK (0 NULL, geçerli).
- `plans.plan_name`: Zorunlu (0 NULL, geçerli).

## 6. Tablolar Arası Kapsam ve Bire Bir (1:1) İlişki Doğrulaması

- **Hesap - Abonelik İlişkisi**: 2,000 hesap ve 2,000 abonelik arasında tam bire bir ilişki mevcuttur.
  - Eksik hesap referansı: 0
  - Beklenmeyen hesap referansı: 0
  - Tekrarlı hesap referansı: 0
  - Toplam uyumsuzluk (`mismatch_count`): 0
- **Fatura Kohort Kapsamı**: 2,000 fatura kaydı tam olarak ilk 120 abonelik (`S000001` - `S000120`) ile ilişkilidir (0 uyumsuzluk).
- **Ödeme Kapsamı**: 2,000 faturanın 1,815'i için ödeme denemesi mevcuttur; bu ödemeler 118 farklı abonelikle ilişkilidir (0 yetim fatura referansı).

## 7. Lisans Bildirimi

Atıf: Analytics Engineering, "SaaS Subscriptions & Customer Churn Dataset v1.0.0". https://www.analyticsengineering.com/datasets/saas-subscriptions (CC BY 4.0)