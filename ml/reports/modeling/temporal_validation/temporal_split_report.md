# B2B Churn Intelligence — Hesap-Ayrık Zamansal Geri Test (Account-Disjoint Temporal Backtest) Bölünme Raporu

> [!WARNING]
> **Metodolojik Çerçeve — Hesap-Ayrık Zamansal Geri Test (Bağımsız Dış Tutma Değildir)**:
> Bu bölünme, hesap-ayrık zamansal geri test (account-disjoint temporal backtest) kurgusudur; dokunulmamış bağımsız bir dış tutma (independent external holdout) **DEĞİLDİR**. `2024-12-31` kohortu daha önceki rastgele çapraz doğrulama (random-CV) deneylerinde kullanıldığından bu zamansal bölünme bağımsız dış doğrulama sağlamaz.

## 1. Zamansal Pencereler ve Kesim Tarihi Doğrulaması

| Bölünme | Gözlem Tarihi ($T_0$) | Seçilen Ufuk | Etiket Penceresi Bitişi (Dahil) | Beyan Edilen Kesim Tarihi | Pencere Geçerliliği |
|---|:---:|:---:|:---:|:---:|:---:|
| Eğitim (Train) | `2023-12-31` | 365 gün | `2024-12-30` | `2025-12-31` | Evet (`< test T0`) |
| Test | `2024-12-31` | 365 gün | `2025-12-31` | `2025-12-31` | Evet (`<= kesim tarihi`) |

### Tüm Hedef Ufukları İçin Zamansal Ayrım Doğrulaması

| Hedef Sütunu | Ufuk | Eğitim Penceresi Bitişi (Dahil) | Test Penceresi Bitişi (Dahil) | Eğitim, Test $T_0$ Öncesinde Bitiyor | Beyan Edilen Kesim Tarihi İçinde |
|---|:---:|:---:|:---:|:---:|:---:|
| `target_churn_90d` | 90 gün | `2024-03-30` | `2025-03-31` | Evet (`< test T0`) | Evet (`<= kesim tarihi`) |
| `target_churn_180d` | 180 gün | `2024-06-28` | `2025-06-29` | Evet (`< test T0`) | Evet (`<= kesim tarihi`) |
| `target_churn_365d` | 365 gün | `2024-12-30` | `2025-12-31` | Evet (`< test T0`) | Evet (`<= kesim tarihi`) |

- **Seçilen Birincil Hedef**: `target_churn_365d`
- **Üretilen Tüm Ufuklar Zamansal Olarak Geçerli**: `true`
- **Hedef Tanımı**: `T0 < ended_at <= window_end_date` ise `1`, aksi hâlde `0` (eksik `ended_at` değerleri beyan edilen kesim tarihi gözlemlenebilirlik varsayımı altında negatif kabul edilir; hiçbir zaman bilinmeyen olarak sınıflandırılmaz).
- **Zamansal Ayrım Kontrolü**: Üretilen her eğitim etiket penceresi test gözlem tarihinden (`2024-12-31`) kesin olarak önce sona erer ve her eğitim/test penceresi beyan edilen kesim tarihinde veya öncesinde (`2025-12-31`) biter.

## 2. Kohort Oluşturma ve Hesap-Ayrık Dışlama

| Metrik | Sayı |
|---|---:|
| Eğitim Kohortu Satır Sayısı (`T0 = 2023-12-31`) | 660 |
| Dışlama Öncesi Tam Test Kohortu Satır Sayısı (`T0 = 2024-12-31`) | 1,242 |
| Tespit Edilen ve Testten Çıkarılan Ortak Hesaplar | 532 |
| Hesap Dışlaması ile Testten Kaldırılan Satırlar | 532 |
| **Nihai Hesap-Ayrık Test Kohortu Satır Sayısı** | **710** |
| Eğitim ve Nihai Test Arasında Kalan `account_id` Çakışması | 0 |
| Eğitim ve Nihai Test Arasında Kalan `subscription_id` Çakışması | 0 |

## 3. Hedef Sınıf Dağılımları

Seçilen hedef: `target_churn_365d`

| Bölünme | Toplam Satır | Pozitif (Churn = 1) | Negatif (Aktif/Korunan = 0) | Pozitif Oran (%) |
|---|---:|---:|---:|---:|
| Eğitim (`2023-12-31`) | 660 | 128 | 532 | %19.39 |
| Dışlama Öncesi Tam Test (`2024-12-31`) | 1,242 | 182 | 1,060 | %14.65 |
| **Nihai Hesap-Ayrık Test (`2024-12-31`)** | **710** | **129** | **581** | **%18.17** |

## 4. Şema ve Veri Sızıntısı Korumaları

- **Eğitim ve Test Şemaları Eşleşiyor**: `true` (toplam 13 sütun)
- **Metadata Kimlik Alanları (Model Özelliği Değildir)**: `subscription_id`, `account_id`
- **Özellik Sütunları (8)**: `region`, `region_missing_flag`, `segment`, `acquisition_channel`, `account_age_days_at_t0`, `subscription_tenure_days_at_t0`, `subscription_start_month`, `plan_name`
- **Hedef Sütunları (3)**: `target_churn_90d`, `target_churn_180d`, `target_churn_365d`
- **`status` / `ended_at` Tutarlılığı**: Her iki anlık görüntüde de `0` mantıksal tutarsızlık doğrulandı.

## 5. Kaynak Kapsamı ve Etiket Gözlemlenebilirliği Varsayımı

- **Beyan Edilen Kapsam Penceresi**: `2023-01-01` – `2025-12-31`
- **Kapsam Dayanağı**: `declared_by_source`
- **Bağımsız Doğrulandı mı?**: `false`
- **Gözlemlenen En Geç `started_at`**: `2025-10-25`
- **Gözlemlenen En Geç `ended_at`**: `2025-12-30`

> [!IMPORTANT]
> **Gözlemlenebilirlik Varsayımı**:
> Negatif müşteri kaybı (churn) etiketleri (`ended_at IS NULL` veya `ended_at > window_end_date`), beyan edilen `2025-12-31` kesim tarihine kadar gözlemlenmemiş iptallerden kaynaklı sağdan sansürleme (right-censoring) olmaksızın tüm olayların eksiksiz yakalandığını varsayar. Bu varsayım bağımsız olarak doğrulanmamıştır.

## 6. Üretilen Çıktılar ve Tekrarlanabilirlik Parmak İzleri

- **Kaynak Tablolar Dizini**: `ml/data/processed/tables`
- **Eğitim Veri Seti CSV**: `ml/data/processed/temporal_validation/train_dataset.csv`
  - SHA-256: `2b8c5a7db032517c6af72752af26ec5c8359bd4b5590679b9b065be6be3f1a8b`
- **Test Veri Seti CSV**: `ml/data/processed/temporal_validation/test_dataset.csv`
  - SHA-256: `7429c56fa952de7ac620a7e2eaf41b972d84cbb2002735e9b55aa7355b120e7d`
- **Özet JSON**: `ml/reports/modeling/temporal_validation/temporal_split_summary.json`
- **Markdown Raporu**: `ml/reports/modeling/temporal_validation/temporal_split_report.md`
