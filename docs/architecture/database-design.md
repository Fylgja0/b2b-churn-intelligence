# Veritabanı Tasarım Dokümanı — B2B Churn Intelligence

Bu doküman, **B2B Churn Intelligence** platformunun ilk aşamadaki **tarihsel churn karar simülasyonu** ve çok kiracılı (**multi-tenant**) iş akışları için **Neon PostgreSQL** veritabanı şemasını tanımlar.

---

## 1. Mimari Bağlam ve Teknoloji Yığını

- **Backend API & Application Katmanı**: ASP.NET Core Web API / **.NET 10**
- **ORM & Veritabanı Sürücüsü**: Entity Framework Core + **Npgsql**
- **Kimlik Yönetimi**: ASP.NET Core Identity (`IdentityUser<Guid>` ve `Guid` tabanlı `IdentityDbContext`)
- **Veritabanı**: **Neon PostgreSQL** (PostgreSQL 16+ uyumlu)
- **ML Inference Servisi**: **FastAPI** (Python; `ml/src/models/inference.py` üzerinden `.joblib` prototip modelini servis eder)
- **Frontend**: **Next.js**
- **Kapsam Notu**: İlk aşamada sistem, `T0 = 2024-12-31` ve `cutoff = 2025-12-31` tarihsel kohortu üzerinde çalışan bir **tarihsel churn karar simülasyonu** olarak konumlandırılmıştır.

---

## 2. Temel Tasarım Kuralları

1. **İsimlendirme Standardı (`snake_case`)**:
   - ASP.NET Core Identity tabloları/kolonları ve EF Core migration geçmişi tablosu (`ef_migrations_history`) dahil **tüm veritabanı nesnelerinde** (tablolar, kolonlar, indeksler, kısıtlar) tutarlı **`snake_case`** isimlendirme standardı uygulanır.
   - `ef_migrations_history`, EF Core tarafından yönetilen teknik bir tablodur (`migration_id`, `product_version`); 10 domain + 7 ASP.NET Core Identity + 3 platform altyapı tablosundan (`data_protection_keys`, `user_sessions`, `user_session_refresh_tokens`) oluşan **20 uygulama tablosu** sayımına ve domain ERD diyagramına dahil değildir.
2. **Primary Key Stratejisi (`uuid` / `Guid`)**:
   - `tenant_members` ve `data_protection_keys` hariç tüm uygulama tablolarında tekil **`uuid`** primary key kullanılır (`.NET 10` `Guid.CreateVersion7()` veya PostgreSQL `gen_random_uuid()` uyumlu).
   - ASP.NET Core Identity kullanıcı anahtarı **`Guid`** tipindedir (`IdentityUser<Guid>`, PostgreSQL `uuid`).
   - `tenant_members` tablosunda **`(tenant_id, user_id)`** bileşik primary key; ASP.NET Core DataProtection şemasıyla gelen `data_protection_keys` tablosunda ise **`integer` identity** primary key kullanılır.
3. **Tarih / Saat ve İş Tarihleri**:
   - Tüm sistem zaman damgaları (`created_at`, `updated_at`, `started_at`, `completed_at`, `scored_at`, `observed_at`, `occurred_at`, `last_activity_at`, `absolute_expires_at`, `rotated_at`, `revoked_at`, `used_at`, `idempotency_expires_at` vb.) **`timestamptz`** (UTC) tipindedir.
   - İş tarihleri (`observation_date`, `dataset_cutoff_date`, `account_created_date`, `subscription_start_date`, `subscription_end_date`, `outcome_date`) **`date`** tipindedir.
4. **Sayısal ve Parasal Alanlar**:
   - Para alanlarında (`mrr_amount`) kesinlikle `float` / `double precision` kullanılmaz; **`numeric(12, 2)`** kullanılır.
   - Kalibre edilmiş churn olasılığı (`churn_probability`) **`numeric(9, 6)`** olarak saklanır (`0.000000` – `1.000000`).
5. **Esnek Metadata Alanları**:
   - Modele gönderilen girdi özellikleri (`churn_predictions.input_features`), model hiperparametreleri, run konfigürasyonu, kural bağlamı ve müdahale olay yükleri **`jsonb`** olarak saklanır.
6. **Model Artefaktı Depolama İlkesi**:
   - `.joblib` model binary dosyası **PostgreSQL içine kaydedilmez**.
   - `model_versions` tablosu ortak/paylaşımlı model kayıtlarını tutar (ilk sürümde tenant bazında ayrı model kayıtları tutulmaz) ve model dosyasının konumunu (`artifact_location`) ile **SHA-256** özetini (`artifact_sha256`) saklar.
7. **Risk Seviyeleri Yerine Olasılık ve Sıralama**:
   - Sabit `Low / Medium / High` risk kategorileri tanımlanmaz.
   - Değerlendirme ve karar destek süreçleri doğrudan kalibre edilmiş **`churn_probability`** ve çalıştırma içi sıralama (**`rank_position`**) üzerinden ilerler.
8. **İş Kurallarının Konumu**:
   - Top-K kapasite seçimi ve açıklanabilir müdahale öneri kuralları **C# Application katmanında** çalışır; Python ML servisi yalnızca ham kalibre olasılık ve `model_version` üretir. Operasyonel çalıştırmalarda üretilen öneriler `intervention_recommendations` tablosunda kalıcı hale getirilir; `historical_demo` çalıştırmalarındaki Top-K önizlemeleri salt okunurdur ve veritabanına yazılmaz.
   - `intervention_events` tablosu, bu öneriler ve abonelikler üzerinde gerçekleştirilen müdahale geçmişini (*append-only* olay günlüğü olarak) saklar.

---

## 3. Çok Kiracılı (Multi-Tenant) İzolasyon Kuralları

1. **Tenant Kapsamı (`tenant_id`)**:
   - `tenants` (kök kiracı), `asp_net_users` (global kimlik tablosu), `model_versions` (ortak prototip/model kataloğu) ve 3 platform altyapı tablosu (`data_protection_keys`, `user_sessions`, `user_session_refresh_tokens`) dışındaki **tüm domain tablolarında** (`tenant_members`, `accounts`, `subscriptions`, `prediction_runs`, `churn_predictions`, `prediction_outcomes`, `intervention_recommendations`, `intervention_events`) `tenant_id uuid NOT NULL` bulunur.
   - **Tenant-Scoped Olmayan Platform Altyapı Tabloları**: `data_protection_keys`, `user_sessions` ve `user_session_refresh_tokens` tabloları kiracı kapsamlı (*tenant-scoped*) değildir. Kullanıcı oturumları global kullanıcı kimliğine (`asp_net_users.id`) bağlıdır ve kullanıcı oturum boyunca aktif çalışma alanları arasında geçiş yapabilir; bu nedenle bu tablolara `tenant_id` eklenmez.
2. **Bileşik Foreign Key ile Veritabanı Düzeyinde İzolasyon**:
   - Tenant kapsamındaki ana tablolarda `UNIQUE (tenant_id, id)` kısıtı tanımlanır (`accounts`, `subscriptions`, `prediction_runs`, `churn_predictions`, `intervention_recommendations`).
   - Alt tablolar üst tablolara yalnızca `id` üzerinden değil **`(tenant_id, parent_id)`** bileşik foreign key'leri ile bağlanır. Böylece Tenant A'ya ait bir `prediction_runs`, `churn_predictions` veya `prediction_outcomes` kaydının Tenant B'ye ait bir kayda referans vermesi **PostgreSQL katmanında imkansız hale getirilir**.
3. **Kullanıcı Referansları (`tenant_members` Üzerinden)**:
   - Tenant kapsamındaki tüm kullanıcı referanslarında (`prediction_runs.initiated_by_user_id`, `intervention_recommendations.assigned_to_user_id`, `intervention_events.actor_user_id`) doğrudan `asp_net_users(id)` FK yerine **`tenant_members(tenant_id, user_id)`** bileşik foreign key ilişkisi kullanılır. Bu sayede yalnızca ilgili tenant'ın üyesi olan kullanıcılar işlem başlatabilir, öneriye atanabilir veya müdahale kaydı oluşturabilir.
4. **Uygulama Katmanı İzolasyonu**:
   - EF Core `AppDbContext` üzerinde `tenant_id` tabanlı Global Query Filter yapılandırılmıştır (`ModelVersion`, Identity tabloları ve 3 platform altyapı tablosu hariç).

---

## 4. ML Model Sözleşmesi Doğrulaması

`ml/reports/modeling/final_model/model_metadata.json` ve `ml/reports/modeling/final_model/model_card.md` dosyaları incelenerek final prototip modelin girdi sözleşmesi doğrulanmıştır:

- **Model Version**: `1.0.0-prototype`
- **Algoritma / Konfigürasyon**: `gradient_boosting` / `balanced_gb_region_excluded` (`BalancedSampleWeightClassifier` + `sigmoid` kalibrasyon, 5-fold `StratifiedKFold`, `CalibratedClassifierCV(ensemble=False)`)
- **Hedef (`target`)**: `target_churn_365d`
- **Senaryo (`scenario`)**: `region_excluded`
- **Tarihsel Kohort**: `observation_date = 2024-12-31`, `dataset_cutoff_date = 2025-12-31` (`1.242` gözlem, `182` pozitif churn, bağımsız hold-out test yok; `validation_status = prototype_historical_demo_candidate`)
- **Artifact Konumu**: `ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib`

Modelin beklediği **6 giriş özelliği** (sırasıyla) metadata ve model card ile **birebir uyumludur**:

1. `segment` (`categorical` / string)
2. `acquisition_channel` (`categorical` / string)
3. `account_age_days_at_t0` (`numeric` / integer)
4. `subscription_tenure_days_at_t0` (`numeric` / integer)
5. `subscription_start_month` (`numeric` / integer)
6. `plan_name` (`categorical` / string)

> [!NOTE]
> `subscription_id`, `account_id`, `region`, `region_missing_flag` ve hedef sütunları (`target_churn_365d` dahil) FastAPI ML inference girdisine **verilmez**. `churn_predictions.input_features` (`jsonb`) alanı yalnızca bu 6 özelliğin anlık görüntüsünü saklar; gerçekleşen churn sonucu ise ayrı olarak `prediction_outcomes` tablosunda tutulur.

---

## 5. Tablo Tasarımları

### 5.1. `tenants` (Entity: `Tenant`)

**İş Amacı**: Platformdaki kiracı organizasyonları (B2B SaaS müşteri şirketleri veya simülasyon çalışma alanları) temsil eder. Tüm çok kiracılı izolasyon sınırının köküdür.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Kiracı birincil anahtarı |
| `name` | `text` | `NOT NULL` | — | Kiracı görünen adı |
| `slug` | `text` | `NOT NULL` | — | URL/API uyumlu benzersiz kısa ad |
| `status` | `text` | `NOT NULL` | — | Kiracı durumu (`active`, `suspended`, `archived`) |
| `created_at` | `timestamptz` | `NOT NULL` | — | Kayıt oluşturulma zamanı (UTC) |
| `updated_at` | `timestamptz` | `NOT NULL` | — | Son güncelleme zamanı (UTC) |

- **Primary Key**: `pk_tenants (id)`
- **Foreign Keys**: Yok
- **Unique Constraints**: `uq_tenants_slug (slug)`
- **Check Constraints**:
  - `ck_tenants_name_nonempty`: `char_length(btrim(name)) > 0`
  - `ck_tenants_status`: `status IN ('active', 'suspended', 'archived')`
- **İndeksler**:
  - `uq_tenants_slug` (unique B-tree on `slug`)
  - `ix_tenants_status` (B-tree on `status`)

---

### 5.2. `asp_net_users` (ASP.NET Core Identity — `IdentityUser<Guid>`)

**İş Amacı**: ASP.NET Core Identity tarafından yönetilen global kullanıcı kimlik doğrulama tablosudur. Uygulama yapılandırmasında **`IdentityUser<Guid>`** ve **`Guid` tabanlı `IdentityDbContext`** kullanılır; `asp_net_users.id` alanı PostgreSQL `uuid` tipindedir.

> [!NOTE]
> Identity'nin diğer standart tabloları (`asp_net_roles`, `asp_net_user_roles`, `asp_net_user_claims`, `asp_net_user_logins`, `asp_net_user_tokens`, `asp_net_role_claims`) da aynı **`snake_case`** isimlendirme standardı ve `uuid` (`Guid`) anahtar tipiyle açıkça eşleştirilmiştir; `asp_net_roles` üzerindeki `normalized_name` unique indeksi `ix_asp_net_roles_normalized_name` olarak adlandırılmıştır.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Identity kullanıcı UUID birincil anahtarı (`AppUser : IdentityUser<Guid>`) |
| `user_name` | `varchar(256)` | `NULL` | — | Kullanıcı adı |
| `normalized_user_name` | `varchar(256)` | `NULL` | — | Büyük harfe normalize edilmiş kullanıcı adı |
| `email` | `varchar(256)` | `NULL` | — | E-posta adresi |
| `normalized_email` | `varchar(256)` | `NULL` | — | Büyük harfe normalize edilmiş e-posta |
| `email_confirmed` | `boolean` | `NOT NULL` | — | E-posta doğrulama durumu |
| `password_hash` | `text` | `NULL` | — | Parola özeti |
| `security_stamp` | `text` | `NULL` | — | Güvenlik damgası |
| `concurrency_stamp` | `text` | `NULL` | — | İyimser eşzamanlılık damgası |
| `phone_number` | `text` | `NULL` | — | Telefon numarası |
| `phone_number_confirmed` | `boolean` | `NOT NULL` | — | Telefon doğrulama durumu |
| `two_factor_enabled` | `boolean` | `NOT NULL` | — | 2FA etkin mi |
| `lockout_end` | `timestamptz` | `NULL` | — | Hesap kilit bitiş zamanı |
| `lockout_enabled` | `boolean` | `NOT NULL` | — | Kilitleme etkin mi |
| `access_failed_count` | `integer` | `NOT NULL` | — | Başarısız giriş sayacı |
| `created_at` | `timestamptz` | `NOT NULL` | — | Kayıt oluşturulma zamanı (UTC) |

- **Primary Key**: `pk_asp_net_users (id)`
- **Foreign Keys**: Yok
- **Unique Constraints**:
  - `ix_asp_net_users_normalized_user_name (normalized_user_name)` (`WHERE normalized_user_name IS NOT NULL`)
  - `ix_asp_net_users_normalized_email (normalized_email)` (`WHERE normalized_email IS NOT NULL`) *(`EnforceUniqueNormalizedEmail` migration'ı ile benzersiz yapılmıştır)*
- **Check Constraints**: `ck_asp_net_users_access_failed_nonneg`: `access_failed_count >= 0`
- **İndeksler**:
  - `ix_asp_net_users_normalized_user_name` (unique filtered B-tree on `normalized_user_name`)
  - `ix_asp_net_users_normalized_email` (unique filtered B-tree on `normalized_email`)

---

### 5.3. `tenant_members` (Entity: `TenantMember`)

**İş Amacı**: `tenants` ile `asp_net_users` arasındaki çoktan-çoğa üyelik, rol ve durum ilişkisini yönetir. Tenant kapsamındaki tüm kullanıcı aksiyonlarının yetkili üyelik referans noktasıdır.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `tenant_id` | `uuid` | `NOT NULL` | PK, FK | Kiracı kimliği |
| `user_id` | `uuid` | `NOT NULL` | PK, FK | Identity kullanıcı kimliği (`asp_net_users.id`) |
| `role` | `text` | `NOT NULL` | — | Kiracı içi rol (`owner`, `admin`, `analyst`, `viewer`) |
| `status` | `text` | `NOT NULL` | — | Üyelik durumu (`active`, `invited`, `disabled`) |
| `joined_at` | `timestamptz` | `NOT NULL` | — | Kiracıya katılma / davet zamanı |
| `updated_at` | `timestamptz` | `NOT NULL` | — | Son güncelleme zamanı |

- **Primary Key**: `pk_tenant_members (tenant_id, user_id)`
- **Foreign Keys**:
  - `fk_tenant_members_tenant`: `(tenant_id) REFERENCES tenants(id) ON DELETE CASCADE`
  - `fk_tenant_members_user`: `(user_id) REFERENCES asp_net_users(id) ON DELETE CASCADE`
- **Unique Constraints**: Bileşik PK `(tenant_id, user_id)` doğal benzersizliği sağlar.
- **Check Constraints**:
  - `ck_tenant_members_role`: `role IN ('owner', 'admin', 'analyst', 'viewer')`
  - `ck_tenant_members_status`: `status IN ('active', 'invited', 'disabled')`
- **İndeksler**:
  - `ix_tenant_members_user_id` (B-tree on `user_id` — kullanıcının üye olduğu kiracıları listelemek için)
  - `ix_tenant_members_tenant_status` (B-tree on `(tenant_id, status)`)

---

### 5.4. `accounts` (Entity: `Account`)

**İş Amacı**: Kiracıya ait B2B müşteri hesaplarını (segment, edinim kanalı, bölge, hesap açılış tarihi) saklar. `segment`, `acquisition_channel` ve `account_created_date` (`account_age_days_at_t0` türetimi için) alanlarının kaynağıdır.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Hesap birincil anahtarı |
| `tenant_id` | `uuid` | `NOT NULL` | FK | Kiracı kimliği |
| `external_account_id` | `text` | `NOT NULL` | — | Kaynak sistem / CSV hesap kimliği (örn. `A000001`) |
| `account_name` | `text` | `NULL` | — | Müşteri şirket adı (simülasyonda opsiyonel) |
| `segment` | `text` | `NOT NULL` | — | Şirket segmenti (örn. `SMB`, `Mid-Market`, `Enterprise`) |
| `acquisition_channel` | `text` | `NOT NULL` | — | Edinim kanalı (örn. `organic`, `paid`, `partner`, `referral`, `outbound`) |
| `region` | `text` | `NULL` | — | Coğrafi bölge (analiz/raporlama amaçlı; `region_excluded` modeline verilmez) |
| `account_created_date` | `date` | `NOT NULL` | — | Hesabın kaynak sistemdeki oluşturulma tarihi (`T0` yaş hesabı için) |
| `metadata` | `jsonb` | `NULL` | — | Ek esnek hesap öznitelikleri |
| `created_at` | `timestamptz` | `NOT NULL` | — | Kayıt oluşturulma zamanı (UTC) |
| `updated_at` | `timestamptz` | `NOT NULL` | — | Son güncelleme zamanı (UTC) |

- **Primary Key**: `pk_accounts (id)`
- **Foreign Keys**:
  - `fk_accounts_tenant`: `(tenant_id) REFERENCES tenants(id) ON DELETE CASCADE`
- **Unique Constraints**:
  - `uq_accounts_tenant_id`: `(tenant_id, id)` *(alt tablo bileşik FK izolasyonu için)*
  - `uq_accounts_tenant_external`: `(tenant_id, external_account_id)`
- **Check Constraints**:
  - `ck_accounts_external_id_nonempty`: `char_length(btrim(external_account_id)) > 0`
  - `ck_accounts_segment_nonempty`: `char_length(btrim(segment)) > 0`
  - `ck_accounts_channel_nonempty`: `char_length(btrim(acquisition_channel)) > 0`
- **İndeksler**:
  - `ix_accounts_tenant_segment` (B-tree on `(tenant_id, segment)`)
  - `ix_accounts_tenant_channel` (B-tree on `(tenant_id, acquisition_channel)`)

---

### 5.5. `subscriptions` (Entity: `Subscription`)

**İş Amacı**: Hesaplara bağlı abonelik sözleşmelerini, plan bilgisini (`plan_name`), MRR tutarını (`numeric`), koltuk sayısını ve başlangıç/bitiş iş tarihlerini (`subscription_tenure_days_at_t0` ve `subscription_start_month` türetimi için) saklar.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Abonelik birincil anahtarı |
| `tenant_id` | `uuid` | `NOT NULL` | FK | Kiracı kimliği |
| `account_id` | `uuid` | `NOT NULL` | FK | Bağlı hesap kimliği |
| `external_subscription_id` | `text` | `NOT NULL` | — | Kaynak sistem / CSV abonelik kimliği (örn. `S000001`) |
| `plan_name` | `text` | `NOT NULL` | — | Fiyatlandırma planı (örn. `Starter`, `Growth`, `Scale`, `Enterprise`) |
| `status` | `text` | `NOT NULL` | — | Abonelik yaşam döngüsü durumu (`active`, `cancelled`, `paused`, `trial`) |
| `mrr_amount` | `numeric(12, 2)` | `NOT NULL` | — | Aylık tekrarlayan gelir (para birimi; `float` kullanılmaz) |
| `seats` | `integer` | `NULL` | — | Satın alınan koltuk sayısı (raporlama/iş kuralı bağlamı için) |
| `subscription_start_date` | `date` | `NOT NULL` | — | Abonelik başlangıç tarihi |
| `subscription_end_date` | `date` | `NULL` | — | Abonelik bitiş/iptal tarihi (aktifse `NULL`) |
| `metadata` | `jsonb` | `NULL` | — | Ek esnek abonelik öznitelikleri |
| `created_at` | `timestamptz` | `NOT NULL` | — | Kayıt oluşturulma zamanı (UTC) |
| `updated_at` | `timestamptz` | `NOT NULL` | — | Son güncelleme zamanı (UTC) |

- **Primary Key**: `pk_subscriptions (id)`
- **Foreign Keys**:
  - `fk_subscriptions_tenant`: `(tenant_id) REFERENCES tenants(id) ON DELETE CASCADE`
  - `fk_subscriptions_account`: `(tenant_id, account_id) REFERENCES accounts(tenant_id, id) ON DELETE RESTRICT`
- **Unique Constraints**:
  - `uq_subscriptions_tenant_id`: `(tenant_id, id)` *(alt tablo bileşik FK izolasyonu için)*
  - `uq_subscriptions_tenant_external`: `(tenant_id, external_subscription_id)`
- **Check Constraints**:
  - `ck_subscriptions_mrr_nonneg`: `mrr_amount >= 0`
  - `ck_subscriptions_seats_positive`: `seats IS NULL OR seats > 0`
  - `ck_subscriptions_dates_order`: `subscription_end_date IS NULL OR subscription_end_date >= subscription_start_date`
  - `ck_subscriptions_status`: `status IN ('active', 'cancelled', 'paused', 'trial')`
- **İndeksler**:
  - `ix_subscriptions_tenant_account` (B-tree on `(tenant_id, account_id)`)
  - `ix_subscriptions_tenant_status` (B-tree on `(tenant_id, status)`)
  - `ix_subscriptions_tenant_start_date` (B-tree on `(tenant_id, subscription_start_date)`)

---

### 5.6. `model_versions` (Entity: `ModelVersion`)

**İş Amacı**: Sistem genelinde paylaşılan ML model sürümlerinin kataloğunu tutar (ilk sürümde tenant bazında ayrılmaz). Model dosyasının kendisini değil, konumunu ve SHA-256 özetini, eğitim kohort tarihlerini, parametrelerini ve özellik şemasını saklar.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Model sürümü birincil anahtarı |
| `model_version` | `text` | `NOT NULL` | — | Semantik model sürümü (örn. `1.0.0-prototype`) |
| `model_name` | `text` | `NOT NULL` | — | Algoritma adı (örn. `gradient_boosting`) |
| `configuration_key` | `text` | `NOT NULL` | — | Deney/model yapılandırma anahtarı (örn. `balanced_gb_region_excluded`) |
| `target_name` | `text` | `NOT NULL` | — | Tahmin hedefi (örn. `target_churn_365d`) |
| `calibration_method` | `text` | `NOT NULL` | — | Kalibrasyon yöntemi (örn. `sigmoid`) |
| `scenario` | `text` | `NOT NULL` | — | Özellik senaryosu (örn. `region_excluded`) |
| `artifact_location` | `text` | `NOT NULL` | — | `.joblib` artifact konumu (göreli yol veya object storage URI) |
| `artifact_sha256` | `text` | `NOT NULL` | — | `.joblib` dosyasının 64 karakterlik hex SHA-256 özeti |
| `observation_date` | `date` | `NOT NULL` | — | Eğitim gözlem tarihi (`T0`, örn. `2024-12-31`) |
| `dataset_cutoff_date` | `date` | `NOT NULL` | — | Eğitim veri seti kesim tarihi (örn. `2025-12-31`) |
| `validation_status` | `text` | `NOT NULL` | — | Doğrulama durumu (örn. `prototype_historical_demo_candidate`) |
| `is_active` | `boolean` | `NOT NULL` | — | Varsayılan aktif model sürümü mü |
| `feature_schema` | `jsonb` | `NOT NULL` | — | Beklenen giriş özellikleri ve tipleri (6 özellik sözleşmesi) |
| `model_parameters` | `jsonb` | `NOT NULL` | — | Model hiperparametreleri (`n_estimators`, `learning_rate`, vb.) |
| `created_at` | `timestamptz` | `NOT NULL` | — | Kayıt oluşturulma zamanı (UTC) |

- **Primary Key**: `pk_model_versions (id)`
- **Foreign Keys**: Yok (global ortak katalog)
- **Unique Constraints**:
  - `uq_model_versions_version (model_version)`
  - `uq_model_versions_single_active (is_active)` (`WHERE is_active = true`) *(global katalogda en fazla bir aktif model sürümü)*
- **Check Constraints**:
  - `ck_model_versions_sha256_format`: `artifact_sha256 ~ '^[0-9a-f]{64}$'`
  - `ck_model_versions_cutoff_after_obs`: `dataset_cutoff_date >= observation_date`
- **İndeksler**:
  - `uq_model_versions_version` (unique B-tree on `model_version`)
  - `uq_model_versions_single_active` (unique partial B-tree on `(is_active) WHERE is_active = true`)

> [!IMPORTANT]
> **Tek Aktif Model Sürümü Yönetişimi (`20261210224234_EnforceSingleActiveModelVersion`):**
> - Global `model_versions` kataloğunda aynı anda **sıfır veya en fazla bir** aktif model (`is_active = true`) bulunabilir; birden fazla aktif kayıt PostgreSQL unique partial index (`uq_model_versions_single_active`) tarafından engellenir.
> - Aktif model bulunmaması (`0` aktif kayıt) geçerli bir veritabanı durumudur.
> - Yeni import edilen model sürümleri `is_active = false` ile pasif başlar; aktif model değişimi ayrı promotion operasyonudur (bkz. [Model Sürümü Yönetişimi](../operations/model-version-governance.md)).
> - `20261210224234_EnforceSingleActiveModelVersion` migration'ı uygulanırken veritabanında birden fazla aktif kayıt varsa otomatik olarak rastgele birini devre dışı bırakmaz; manuel uzlaştırma gerektiren açıklayıcı bir hata ile durur.

---

### 5.7. `prediction_runs` (Entity: `PredictionRun`)

**İş Amacı**: Belirli bir kiracı için belirli bir `model_versions` kaydı ve gözlem tarihi (`observation_date`) kullanılarak başlatılan toplu veya tekil tahmin çalıştırmasını temsil eder. Top-K varsayılan/çalıştırma parametreleri `run_config` içinde saklanır.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Çalıştırma birincil anahtarı |
| `tenant_id` | `uuid` | `NOT NULL` | FK | Kiracı kimliği |
| `model_version_id` | `uuid` | `NOT NULL` | FK | Kullanılan model sürümü |
| `initiated_by_user_id` | `uuid` | `NULL` | FK | Çalıştırmayı tetikleyen tenant üyesi (`tenant_members` üzerinden; sistem işi ise `NULL`) |
| `run_type` | `text` | `NOT NULL` | — | Çalıştırma tipi (`historical_simulation`, `historical_demo`, `batch_scoring`, `ad_hoc`) |
| `observation_date` | `date` | `NOT NULL` | — | Tahmin referans tarihi (`T0`, simülasyonda `2024-12-31`) |
| `status` | `text` | `NOT NULL` | — | Çalıştırma durumu (`pending`, `running`, `completed`, `failed`) |
| `total_scored` | `integer` | `NOT NULL` | — | Skorlanan abonelik sayısı (varsayılan `0`) |
| `run_config` | `jsonb` | `NULL` | — | Çalıştırma parametreleri (merkezi Top-K varsayılanları vb.) |
| `error_message` | `text` | `NULL` | — | Hata durumunda hata özeti |
| `started_at` | `timestamptz` | `NULL` | — | Başlama zamanı |
| `completed_at` | `timestamptz` | `NULL` | — | Tamamlanma zamanı |
| `created_at` | `timestamptz` | `NOT NULL` | — | Kayıt oluşturulma zamanı (UTC) |

- **Primary Key**: `pk_prediction_runs (id)`
- **Foreign Keys**:
  - `fk_prediction_runs_tenant`: `(tenant_id) REFERENCES tenants(id) ON DELETE CASCADE`
  - `fk_prediction_runs_model_version`: `(model_version_id) REFERENCES model_versions(id) ON DELETE RESTRICT`
  - `fk_prediction_runs_initiator`: `(tenant_id, initiated_by_user_id) REFERENCES tenant_members(tenant_id, user_id) ON DELETE RESTRICT` *(nullable FK: `initiated_by_user_id IS NULL` olduğunda `MATCH SIMPLE` ile izin verilir)*
- **Unique Constraints**:
  - `uq_prediction_runs_tenant_id`: `(tenant_id, id)` *(alt tablo bileşik FK izolasyonu için)*
- **Check Constraints**:
  - `ck_prediction_runs_type`: `run_type IN ('historical_simulation', 'historical_demo', 'batch_scoring', 'ad_hoc')` *(`AddHistoricalDemoRunType` migration'ı ile `historical_demo` eklenmiştir)*
  - `ck_prediction_runs_status`: `status IN ('pending', 'running', 'completed', 'failed')`
  - `ck_prediction_runs_total_scored_nonneg`: `total_scored >= 0`
  - `ck_prediction_runs_times_order`: `completed_at IS NULL OR started_at IS NULL OR completed_at >= started_at`
- **İndeksler**:
  - `ix_prediction_runs_tenant_created` (B-tree on `(tenant_id, created_at DESC)`)
  - `ix_prediction_runs_tenant_status` (B-tree on `(tenant_id, status)`)
  - `ix_prediction_runs_model_version_id` (B-tree on `(model_version_id)`)
  - `ix_prediction_runs_tenant_id_initiated_by_user_id` (B-tree on `(tenant_id, initiated_by_user_id)`)

---

### 5.8. `churn_predictions` (Entity: `ChurnPrediction`)

**İş Amacı**: Bir `prediction_runs` çalıştırması kapsamında her abonelik için üretilen kalibre churn olasılığını (`churn_probability`), çalıştırma içi sıralamayı (`rank_position`) ve modele gönderilen gerçek 6 özelliği (`input_features`) saklar. Sabit risk seviyesi etiketi tutulmaz.

> [!NOTE]
> **Normalizasyon Kararı**: `account_id` ve `model_version_id` kolonları bu tabloda **tutulmaz**. Müşteri hesabına `subscription_id -> subscriptions.account_id` üzerinden, kullanılan model sürümüne ise `prediction_run_id -> prediction_runs.model_version_id` üzerinden ulaşılır. Böylece bir tahmin kaydının aboneliğinden farklı bir hesabı veya çalıştırmasından farklı bir model sürümünü göstermesi veri tabanı düzeyinde engellenir.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Tahmin kaydı birincil anahtarı |
| `tenant_id` | `uuid` | `NOT NULL` | FK | Kiracı kimliği |
| `prediction_run_id` | `uuid` | `NOT NULL` | FK | Bağlı çalıştırma kimliği |
| `subscription_id` | `uuid` | `NOT NULL` | FK | Tahmin üretilen abonelik |
| `churn_probability` | `numeric(9, 6)` | `NOT NULL` | — | Kalibre edilmiş churn olasılığı (`0.000000` – `1.000000`) |
| `rank_position` | `integer` | `NOT NULL` | — | Çalıştırma içi risk sıralaması (`1` = en yüksek olasılık) |
| `input_features` | `jsonb` | `NOT NULL` | — | Modele verilen gerçek 6 özelliğin anlık görüntüsü |
| `scored_at` | `timestamptz` | `NOT NULL` | — | Tahminin üretilme zamanı (UTC) |
| `created_at` | `timestamptz` | `NOT NULL` | — | Kayıt oluşturulma zamanı (UTC) |

- **Primary Key**: `pk_churn_predictions (id)`
- **Foreign Keys**:
  - `fk_churn_predictions_tenant`: `(tenant_id) REFERENCES tenants(id) ON DELETE CASCADE`
  - `fk_churn_predictions_run`: `(tenant_id, prediction_run_id) REFERENCES prediction_runs(tenant_id, id) ON DELETE CASCADE`
  - `fk_churn_predictions_subscription`: `(tenant_id, subscription_id) REFERENCES subscriptions(tenant_id, id) ON DELETE RESTRICT`
- **Unique Constraints**:
  - `uq_churn_predictions_tenant_id`: `(tenant_id, id)` *(alt tablo bileşik FK izolasyonu için)*
  - `uq_churn_predictions_run_sub`: `(tenant_id, prediction_run_id, subscription_id)` *(bir çalıştırmada aynı abonelik en fazla bir kez skorlanır)*
  - `uq_churn_predictions_run_rank`: `(tenant_id, prediction_run_id, rank_position)` *(her çalıştırmada deterministik tekil sıralama; unique B-tree indeksi çalıştırma içi `rank_position ASC` sorgularını da destekler)*
- **Check Constraints**:
  - `ck_churn_predictions_prob_range`: `churn_probability >= 0 AND churn_probability <= 1`
  - `ck_churn_predictions_rank_positive`: `rank_position >= 1`
  - `ck_churn_predictions_features_object`: `jsonb_typeof(input_features) = 'object'`
  - `ck_churn_predictions_required_features`: `input_features ?& array['segment', 'acquisition_channel', 'account_age_days_at_t0', 'subscription_tenure_days_at_t0', 'subscription_start_month', 'plan_name']`
- **İndeksler**:
  - `ix_churn_predictions_run_prob` (B-tree on `(tenant_id, prediction_run_id, churn_probability DESC)`)
  - `ix_churn_predictions_sub_scored` (B-tree on `(tenant_id, subscription_id, scored_at DESC)`)

---

### 5.9. `prediction_outcomes` (Entity: `PredictionOutcome`)

**İş Amacı**: Üretilen bir `churn_predictions` kaydını gerçekleşen churn sonucu (`observed_churn`) ile karşılaştırmak amacıyla kullanılır. Gerçekleşen sonuç henüz bilinmiyorsa `prediction_outcomes` kaydı oluşturulmaz.

> [!IMPORTANT]
> - Gerçekleşen churn bilgisi (`observed_churn`) **hiçbir zaman model inference girdisine dahil edilmez**.
> - **Gözlem Penceresi ve Tarih Semantiği**:
>   - `observed_churn = true` ise `outcome_date` **gerçek churn tarihi (`NOT NULL`)** olmalıdır.
>   - `observed_churn = false` ise `outcome_date` **`NULL`** olmalıdır (churn olmayan kayıtlar için `outcome_date` alanına cutoff tarihi yazılmaz).
>   - 365 günlük gözlem penceresi tamamlanmadan `observed_churn = false` kaydı **oluşturulmamalıdır**.
> - **Tarihsel Veri Seti (`target_churn_365d`) Aktarımı Notu**: Mevcut `ChurnIntelligence.HistoricalImport` CLI aracı yalnızca hesapları, abonelikleri ve pasif `ModelVersion` metadata'sını aktarır; `prediction_outcomes` kayıtlarını otomatik oluşturmaz. Tarihsel kohort (`T0 = 2024-12-31`, `cutoff = 2025-12-31`) sonuçları `POST .../outcome` veya ayrı bir tekrarlanabilir geri doldurma (backfill) işlemiyle kaydedildiğinde `observed_churn` (`1 -> true`, `0 -> false`), `outcome_source` (örn. `historical_dataset_365d` veya `historical_backfill`) ve yalnızca `observed_churn = true` kayıtlarında gerçek churn tarihi (`outcome_date`) yazılır; `observed_churn = false` kayıtlarında `outcome_date` alanı `NULL` bırakılır.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Sonuç kaydı birincil anahtarı |
| `tenant_id` | `uuid` | `NOT NULL` | FK | Kiracı kimliği |
| `churn_prediction_id` | `uuid` | `NOT NULL` | FK | Değerlendirilen tahmin kaydı |
| `observed_churn` | `boolean` | `NOT NULL` | — | Gözlemlenen gerçek churn sonucu (`true` / `false`) |
| `outcome_date` | `date` | `NULL` | — | Gerçek churn tarihi (`observed_churn = true` iken zorunlu; `false` iken `NULL`) |
| `observed_at` | `timestamptz` | `NOT NULL` | — | Sonucun sisteme işlenme/gözlemlenme zamanı (UTC) |
| `outcome_source` | `varchar(64)` | `NOT NULL` | — | Sonuç kaynağı (örn. `historical_dataset_365d`, `crm_sync`, `manual_review`) |
| `created_at` | `timestamptz` | `NOT NULL` | — | Kayıt oluşturulma zamanı (UTC) |

- **Primary Key**: `pk_prediction_outcomes (id)`
- **Foreign Keys**:
  - `fk_prediction_outcomes_tenant`: `(tenant_id) REFERENCES tenants(id) ON DELETE CASCADE`
  - `fk_prediction_outcomes_prediction`: `(tenant_id, churn_prediction_id) REFERENCES churn_predictions(tenant_id, id) ON DELETE CASCADE`
- **Unique Constraints**:
  - `uq_prediction_outcomes_tenant_prediction`: `(tenant_id, churn_prediction_id)` *(her tahmin kaydı için en fazla bir gerçekleşen sonuç kaydı bulunur)*
- **Check Constraints**:
  - `ck_prediction_outcomes_source_nonempty`: `char_length(btrim(outcome_source)) > 0`
  - `ck_prediction_outcomes_date_consistency`: `(observed_churn = true AND outcome_date IS NOT NULL) OR (observed_churn = false AND outcome_date IS NULL)`
- **İndeksler**:
  - `uq_prediction_outcomes_tenant_prediction` (unique B-tree on `(tenant_id, churn_prediction_id)`)
  - `ix_prediction_outcomes_tenant_observed` (B-tree on `(tenant_id, observed_churn, outcome_date)`)

---

### 5.10. `intervention_recommendations` (Entity: `InterventionRecommendation`)

**İş Amacı**: C# Application katmanındaki iş kuralları (örn. Top-K kapasite dilimi, plan/MRR önceliği) tarafından `churn_predictions` sonuçları üzerinden üretilen müşteri müdahale önerilerini saklar. İsteğe bağlı atanan kullanıcı (`assigned_to_user_id`), `tenant_members` bileşik FK'sı ile kiracıya bağlıdır.

> [!NOTE]
> **Normalizasyon ve Silme Politikası**:
> - `account_id` ve `subscription_id` kolonları `intervention_recommendations` tablosunda **tutulmaz**; hedef abonelik ve hesap bilgisine `churn_prediction_id -> churn_predictions.subscription_id -> subscriptions.account_id` üzerinden ulaşılır. Böylece bir önerinin tahmin kaydından farklı bir abonelik veya hesaba işaret etmesi engellenir.
> - `(tenant_id, assigned_to_user_id)` bileşik FK'sında `ON DELETE RESTRICT` kullanılır (PostgreSQL'de kolon listesi olmadan bileşik FK üzerinde `ON DELETE SET NULL`, `tenant_id` kolonunu da `NULL` yapmaya çalışacağından `NOT NULL` ihlali verir). Tenant üyeleri silinmek yerine `status = 'disabled'` olarak pasifleştirilir; atama kaldırılacaksa uygulama açıkça `assigned_to_user_id = NULL` günceller. `intervention_recommendations` kayıtları da silinmek yerine `status` üzerinden yönetilir.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Öneri birincil anahtarı |
| `tenant_id` | `uuid` | `NOT NULL` | FK | Kiracı kimliği |
| `churn_prediction_id` | `uuid` | `NOT NULL` | FK | Öneriyi tetikleyen tahmin kaydı |
| `assigned_to_user_id` | `uuid` | `NULL` | FK | Önerinin atandığı tenant üyesi (`tenant_members` üzerinden; atanmadıysa `NULL`) |
| `recommendation_type` | `text` | `NOT NULL` | — | Açıklanabilir kural motorunun ürettiği öneri tipi (`executive_outreach`, `csm_check_in`, `onboarding_check_in`, `plan_value_review`, `retention_review`) |
| `rule_code` | `text` | `NOT NULL` | — | C# Application Top-K kapasite kural kodu (örn. `TOP_K_10_PERCENT`) |
| `priority_rank` | `integer` | `NOT NULL` | — | Öneri öncelik sırası (`1` = en yüksek öncelik) |
| `top_k_cutoff_pct` | `numeric(5, 2)` | `NULL` | — | Karar politikasındaki Top-K dilimi (örn. `10.00` = Top %10) |
| `status` | `text` | `NOT NULL` | — | Öneri durumu (`pending`, `in_progress`, `completed`, `dismissed`) |
| `rule_context` | `jsonb` | `NULL` | — | C# kural motorunun karar gerekçesi ve eşik parametreleri |
| `concurrency_version` | `bigint` | `NOT NULL` | — | Optimistic concurrency token sürümü (`DEFAULT 1`; gerçek atama/durum güncellemelerinde `1` artırılır) |
| `recommended_at` | `timestamptz` | `NOT NULL` | — | Önerinin üretilme zamanı (UTC) |
| `updated_at` | `timestamptz` | `NOT NULL` | — | Son güncelleme zamanı (UTC) |

- **Primary Key**: `pk_intervention_recommendations (id)`
- **Foreign Keys**:
  - `fk_recommendations_tenant`: `(tenant_id) REFERENCES tenants(id) ON DELETE CASCADE`
  - `fk_recommendations_prediction`: `(tenant_id, churn_prediction_id) REFERENCES churn_predictions(tenant_id, id) ON DELETE CASCADE`
  - `fk_recommendations_assignee`: `(tenant_id, assigned_to_user_id) REFERENCES tenant_members(tenant_id, user_id) ON DELETE RESTRICT` *(nullable FK: `assigned_to_user_id IS NULL` iken `MATCH SIMPLE` ile izin verilir)*
- **Unique Constraints**:
  - `uq_recommendations_tenant_id`: `(tenant_id, id)` *(alt tablo bileşik FK izolasyonu için)*
  - `uq_recommendations_pred_rule`: `(tenant_id, churn_prediction_id, rule_code)`
- **Check Constraints**:
  - `ck_recommendations_priority_positive`: `priority_rank >= 1`
  - `ck_recommendations_topk_range`: `top_k_cutoff_pct IS NULL OR (top_k_cutoff_pct > 0 AND top_k_cutoff_pct <= 100)`
  - `ck_recommendations_status`: `status IN ('pending', 'in_progress', 'completed', 'dismissed')`
- **İndeksler**:
  - `ix_recommendations_tenant_status_priority` (B-tree on `(tenant_id, status, priority_rank ASC)`)
  - `ix_recommendations_tenant_assigned` (B-tree on `(tenant_id, assigned_to_user_id, status)`)

---

### 5.11. `intervention_events` (Entity: `InterventionEvent`)

**İş Amacı**: Müdahale önerileri veya doğrudan abonelikler üzerinde gerçekleştirilen aksiyonların ve sonuçların (**müdahale geçmişinin**) kronolojik olay günlüğünü tutar.

> [!IMPORTANT]
> **Append-Only Garanti Politikası, Silme Davranışı ve Hedef Bütünlüğü**:
> - `intervention_events` tablosunun append-only davranışı yalnızca dokümantasyon ile garanti edilmez; **Infrastructure katmanındaki `AppDbContext.ValidateTenantWriteIsolation()` içinde mevcut event kayıtları için `UPDATE` ve `DELETE` işlemleri açıkça engellenmektedir**. Gerekli görülürse sonraki fazda PostgreSQL rol yetkilendirmesi (`REVOKE UPDATE, DELETE`) veya `BEFORE UPDATE OR DELETE` trigger'ı ile veritabanı düzeyinde ek güvence sağlanabilir.
> - `(tenant_id, recommendation_id)` ve `(tenant_id, subscription_id)` bileşik FK'larında `ON DELETE RESTRICT` kullanılır (hem PostgreSQL'de kolon listesi olmadan `ON DELETE SET NULL` işleminin `tenant_id` kolonunu `NULL` yapmaya çalışıp başarısız olması hem de öneri silinmesi nedeniyle append-only event geçmişinin değiştirilmemesi için). Öneriler silinmez, `status` üzerinden yönetilir.
> - **İki Olay Türü ve Veri Bütünlüğü Gerekçesi (`ck_intervention_events_target_consistency`)**: Bir müdahale olayının aynı anda hem `recommendation_id` hem `subscription_id` taşıması, önerinin bağlı olduğu abonelik ile event üzerindeki aboneliğin birbirinden sapmasına (tutarsız referans anomalisine) yol açabilir. Bu nedenle iki ayrık olay türü `CHECK` kısıtı ile zorunlu tutulur:
>   1. **Öneriye bağlı olay**: `recommendation_id IS NOT NULL` ve `subscription_id IS NULL`. İlgili aboneliğe `recommendation_id -> churn_prediction_id -> subscription_id` üzerinden ulaşılır.
>   2. **Ad-hoc olay**: `recommendation_id IS NULL` ve `subscription_id IS NOT NULL`. Olay doğrudan ilgili aboneliğe bağlanır.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Olay kaydı birincil anahtarı |
| `tenant_id` | `uuid` | `NOT NULL` | FK | Kiracı kimliği |
| `recommendation_id` | `uuid` | `NULL` | FK | İlişkili müdahale önerisi (ad-hoc olayda `NULL`; öneriye bağlı olayda `NOT NULL`) |
| `subscription_id` | `uuid` | `NULL` | FK | Doğrudan hedeflenen abonelik (öneriye bağlı olayda `NULL`; ad-hoc olayda `NOT NULL`) |
| `actor_user_id` | `uuid` | `NULL` | FK | Aksiyonu gerçekleştiren tenant üyesi (`tenant_members` üzerinden; sistem olayı ise `NULL`) |
| `event_type` | `text` | `NOT NULL` | — | Olay tipi (`created`, `assigned`, `status_changed`, `contacted`, `offer_sent`, `dismissed`, `completed`, `outcome_recorded`) |
| `channel` | `text` | `NULL` | — | İletişim/müdahale kanalı (`email`, `call`, `meeting`, `in_app`, `system`) |
| `notes` | `text` | `NULL` | — | İnsan tarafından girilen aksiyon notu |
| `event_payload` | `jsonb` | `NULL` | — | Yapılandırılmış ek olay verisi (örn. önceki/sonraki durum, sonuç etiketi) |
| `occurred_at` | `timestamptz` | `NOT NULL` | — | İş olayının gerçekleşme zamanı (UTC) |
| `created_at` | `timestamptz` | `NOT NULL` | — | Kaydın veritabanına yazılma zamanı (UTC) |

- **Primary Key**: `pk_intervention_events (id)`
- **Foreign Keys**:
  - `fk_intervention_events_tenant`: `(tenant_id) REFERENCES tenants(id) ON DELETE CASCADE`
  - `fk_intervention_events_recommendation`: `(tenant_id, recommendation_id) REFERENCES intervention_recommendations(tenant_id, id) ON DELETE RESTRICT`
  - `fk_intervention_events_subscription`: `(tenant_id, subscription_id) REFERENCES subscriptions(tenant_id, id) ON DELETE RESTRICT`
  - `fk_intervention_events_actor`: `(tenant_id, actor_user_id) REFERENCES tenant_members(tenant_id, user_id) ON DELETE RESTRICT`
- **Unique Constraints**: Yok (append-only olay tablosu)
- **Check Constraints**:
  - `ck_intervention_events_target_consistency`: `(recommendation_id IS NOT NULL AND subscription_id IS NULL) OR (recommendation_id IS NULL AND subscription_id IS NOT NULL)`
  - `ck_intervention_events_type`: `event_type IN ('created', 'assigned', 'status_changed', 'contacted', 'offer_sent', 'dismissed', 'completed', 'outcome_recorded')`
  - `ck_intervention_events_channel`: `channel IS NULL OR channel IN ('email', 'call', 'meeting', 'in_app', 'system')`
- **İndeksler**:
  - `ix_intervention_events_tenant_sub_occurred` (B-tree on `(tenant_id, subscription_id, occurred_at DESC)`)
  - `ix_intervention_events_tenant_rec_occurred` (B-tree on `(tenant_id, recommendation_id, occurred_at ASC)`)
  - `ix_intervention_events_tenant_actor` (B-tree on `(tenant_id, actor_user_id, occurred_at DESC)`)

---

### 5.12. `data_protection_keys` (Entity: `DataProtectionKey`)

**İş Amacı**: ASP.NET Core DataProtection anahtar halkasını (key ring) PostgreSQL üzerinde kalıcı olarak saklar. Parola sıfırlama token'ları ve eşzamanlı refresh idempotency penceresinde korunan ardıl refresh token'ların yeniden başlatma ve çoklu API replikası senaryolarında tutarlı çözülmesini sağlar.

> [!NOTE]
> Bu tablo kiracı kapsamlı (*tenant-scoped*) değildir (`tenant_id` içermez) ve başka bir domain tablosuyla foreign key ilişkisi yoktur. `DataProtection__CertificateBase64` yapılandırıldığında `xml` içeriği X.509/PKCS#12 sertifikası ile şifrelenerek saklanır.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `integer` (`GENERATED BY DEFAULT AS IDENTITY`) | `NOT NULL` | PK | DataProtection anahtar kaydı birincil anahtarı |
| `friendly_name` | `text` | `NULL` | — | Anahtarın okunabilir tanımlayıcısı |
| `xml` | `text` | `NULL` | — | DataProtection anahtar XML içeriği (sertifika yapılandırıldıysa şifreli) |

- **Primary Key**: `pk_data_protection_keys (id)`
- **Foreign Keys / Check Constraints / İkincil İndeksler**: Yok.

---

### 5.13. `user_sessions` (Entity: `UserSession`)

**İş Amacı**: Kullanıcıların sunucu taraflı oturum durumunu, boşta kalma (*idle*) ve mutlak (*absolute*) süre sınırlarını, aktif refresh token özetini ve iptal (*revocation*) geçmişini saklar. Access JWT içindeki `sid` claim'i bu tablo üzerinden doğrulanır.

> [!NOTE]
> `user_sessions` kiracı kapsamlı (*tenant-scoped*) değildir ve `tenant_id` kolonu içermez. Oturum global kullanıcı kimliğine (`asp_net_users.id`) bağlıdır; kullanıcı oturum boyunca üyesi olduğu çalışma alanları arasında geçiş yapabilir.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Oturum birincil anahtarı (JWT `sid` claim değeri) |
| `user_id` | `uuid` | `NOT NULL` | FK | Oturumun ait olduğu global kullanıcı (`asp_net_users.id`) |
| `refresh_token_hash` | `varchar(64)` | `NOT NULL` | — | Güncel aktif opaque refresh token'ın küçük harf SHA-256 hex özeti |
| `created_at` | `timestamptz` | `NOT NULL` | — | Oturumun oluşturulma zamanı (UTC) |
| `last_activity_at` | `timestamptz` | `NOT NULL` | — | Son kullanıcı aktivitesi veya refresh zamanı (idle timeout hesabı için) |
| `absolute_expires_at` | `timestamptz` | `NOT NULL` | — | Mutlak oturum bitiş zamanı (aktivite veya refresh ile uzatılmaz) |
| `rotated_at` | `timestamptz` | `NULL` | — | Son refresh token rotasyon zamanı (UTC) |
| `revoked_at` | `timestamptz` | `NULL` | — | Oturumun iptal edilme zamanı (`NULL` ise iptal edilmemiştir) |
| `revocation_reason` | `varchar(64)` | `NULL` | — | İptal gerekçesi (`logout`, `logout_all`, `idle_expired`, `absolute_expired`, `token_reuse_detected`, `password_reset`) |
| `concurrency_version` | `bigint` | `NOT NULL` | — | Optimistic concurrency token sürümü (`DEFAULT 0`) |

- **Primary Key**: `pk_user_sessions (id)`
- **Foreign Keys**:
  - `fk_user_sessions_asp_net_users_user_id`: `(user_id) REFERENCES asp_net_users(id) ON DELETE CASCADE`
- **Check Constraints**:
  - `ck_user_sessions_absolute_after_created`: `absolute_expires_at > created_at`
  - `ck_user_sessions_last_activity_valid`: `last_activity_at >= created_at`
- **İndeksler**:
  - `uq_user_sessions_refresh_token_hash` (unique B-tree on `(refresh_token_hash)`)
  - `ix_user_sessions_user_id_revoked_at` (B-tree on `(user_id, revoked_at)`)

---

### 5.14. `user_session_refresh_tokens` (Entity: `UserSessionRefreshToken`)

**İş Amacı**: Bir oturuma ait tüm refresh token rotasyon zincirini saklar. Kullanılmış bir token'ın tekrar gönderilmesi durumunda tam zincir **reuse detection** uygulanmasını ve eşzamanlı meşru refresh istekleri için 15 saniyelik **idempotency** penceresinin güvenli biçimde yönetilmesini sağlar.

> [!NOTE]
> `user_session_refresh_tokens` kiracı kapsamlı (*tenant-scoped*) değildir (`tenant_id` içermez). Ham refresh token hiçbir zaman düz metin olarak saklanmaz; `token_hash` yalnızca SHA-256 hex özetidir. `protected_successor_token` yalnızca kısa idempotency penceresi için DataProtection ile şifrelenerek tutulur ve sonraki rotasyonda veya oturum iptalinde temizlenir.

| Alan Adı | PostgreSQL Veri Tipi | Nullable | PK / FK | Açıklama |
|---|---|---|---|---|
| `id` | `uuid` | `NOT NULL` | PK | Refresh token kaydı birincil anahtarı |
| `session_id` | `uuid` | `NOT NULL` | FK | İlişkili oturum (`user_sessions.id`) |
| `token_hash` | `varchar(64)` | `NOT NULL` | — | Opaque refresh token'ın küçük harf SHA-256 hex özeti |
| `created_at` | `timestamptz` | `NOT NULL` | — | Token'ın oluşturulma zamanı (UTC) |
| `used_at` | `timestamptz` | `NULL` | — | Token'ın rotasyonla tüketildiği zaman (`NULL` ise aktif aday) |
| `rotation_idempotency_key_hash` | `varchar(64)` | `NULL` | — | İstemci idempotency anahtarının SHA-256 hex özeti |
| `protected_successor_token` | `text` | `NULL` | — | Idempotency penceresinde DataProtection ile korunmuş ardıl refresh token |
| `idempotency_expires_at` | `timestamptz` | `NULL` | — | Idempotency penceresinin bitiş zamanı (varsayılan 15 saniye) |

- **Primary Key**: `pk_user_session_refresh_tokens (id)`
- **Foreign Keys**:
  - `fk_user_session_refresh_tokens_user_sessions_session_id`: `(session_id) REFERENCES user_sessions(id) ON DELETE CASCADE`
- **Check Constraints**: Yok.
- **İndeksler**:
  - `uq_user_session_refresh_tokens_token_hash` (unique B-tree on `(token_hash)`)
  - `ix_user_session_refresh_tokens_session_id` (B-tree on `(session_id)`)

---

## 6. ER Diyagramı

İlişkisel şemanın tam Mermaid `erDiagram` tanımı [`docs/architecture/database-erd.mmd`](database-erd.mmd) dosyasında yer almaktadır.

---

## 7. Kesinleşmiş Tasarım Kararları

1. **Identity Tablo/Kolonları ve Migration Geçmişinde `snake_case`**: ASP.NET Core Identity (`IdentityUser<Guid>` / `Guid` tabanlı `IdentityDbContext`) tabloları (`asp_net_users`, `asp_net_roles`, `asp_net_user_roles`, `asp_net_user_claims`, `asp_net_user_logins`, `asp_net_user_tokens`, `asp_net_role_claims`), tüm kolonlar/indeksler ve EF Core migration geçmişi tablosu (`ef_migrations_history`) `snake_case` standardıyla yapılandırılmıştır.
2. **PostgreSQL Row-Level Security (RLS) Sonraki Faza Ertelendi**: İlk sürümde çok kiracılı izolasyon bileşik foreign key kısıtları, `tenant_members` tabanlı kullanıcı referansları ve EF Core Global Query Filter ile sağlanacaktır; RLS sonraki fazda değerlendirilecektir.
3. **Top-K Yönetimi Merkezi Varsayılanlarla Yapılacak**: Top-K kapasite ve eşik politikaları ilk sürümde C# Application katmanında merkezi varsayılanlarla yönetilecek ve her `prediction_runs` kaydının `run_config` (`jsonb`) alanında izlenebilir şekilde saklanacaktır.
4. **Tarihsel Veri Aktarımı Tekrarlanabilir Import ile Yapılacak**: `churn_modeling_dataset.csv` ve kaynak tablolardaki tarihsel kohort verisi (ve `target_churn_365d` çıktıları) ayrı, tekrarlanabilir (idempotent) bir import işlemi ile aktarılacaktır.
5. **İlk Sürümde Soft-Delete Uygulanmayacak**: `accounts` ve `subscriptions` kayıtları üzerinde soft-delete alanı tutulmayacak; tarihsel tahmin ve müdahale bütünlüğü `ON DELETE RESTRICT` kısıtları ile korunacaktır.

---

## 8. Uygulamayla Netleşen ve İleri Faza Bırakılan Konular

- **Netleşenler:** Top-K kapasite seçenekleri (`%5`, `%10`, `%15`, `%20`) ve FastAPI batch skorlama zaman aşımı (`MlInference__TimeoutSeconds`, varsayılan `30s`) ile atomik `failed`/`completed` run yönetimi Application ve Infrastructure katmanlarında uygulanmıştır (bkz. [`../operations/historical-prediction-execution.md`](../operations/historical-prediction-execution.md) ve [`../operations/intervention-decision-workflow.md`](../operations/intervention-decision-workflow.md)).
- **İleri Faza Bırakılanlar:** PostgreSQL Row-Level Security (RLS) politikaları ve canlı üretim verisine yönelik periyodik batch/ad-hoc skorlama otomasyonu sonraki aşamalara bırakılmıştır.
