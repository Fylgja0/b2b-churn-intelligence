# ADR-0002: PostgreSQL/Neon ve Çok Kiracılı Veritabanı Tasarım Tercihleri

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-06

## Bağlam

Platform; çok kiracılı hesap/abonelik verilerini, paylaşılan model sürüm kataloğunu, `jsonb` özellik/konfigürasyon kayıtlarını, benzersiz aktif model kısıtını ve ekleme-yalnızca (*append-only*) müdahale olaylarını ilişkisel bütünlük içinde saklamalıdır.

## Karar

- Veritabanı motoru olarak **PostgreSQL** (bulut çalışma zamanında dış **Neon** veritabanı, otomatik entegrasyon testlerinde geçici **Testcontainers PostgreSQL**) seçilmiştir.
- Tüm tablo, kolon, indeks ve `ef_migrations_history` adları `EFCore.NamingConventions` ile `snake_case` standardında tanımlanmıştır.
- Kiracı kapsamlı tüm ilişkiler `(tenant_id, id)` **composite foreign key** kısıtlarıyla korunmuştur.
- `churn_predictions` tablosu `account_id` ve `model_version_id` kolonlarını tekrarlamaz (normalizasyon).
- `accounts` ve `subscriptions` tablolarında ilk sürümde soft-delete kullanılmaz; tarihsel bütünlük `ON DELETE RESTRICT` ile korunur.
- `model_versions` üzerinde kısmi benzersiz indeks (`uq_model_versions_single_active`, `WHERE is_active = true`) ile aynı anda en fazla bir aktif model garanti edilir.
- PostgreSQL Row-Level Security (RLS) ilk sürüm kapsamı dışında bırakılmıştır.

## Gerekçe

- Composite foreign key kısıtları, uygulama katmanında bir hata olsa bile kiracılar arası çapraz referans yazılmasını veritabanı düzeyinde imkansız kılar.
- PostgreSQL `jsonb`, kısmi benzersiz indeksler ve `numeric(9,6)` desteği, model metadata, `input_features` ve tek aktif model garantisi için doğrudan uygundur.
- Testcontainers PostgreSQL, dış Neon veritabanına dokunmadan gerçek ilişkisel kısıtların ve `IsolationLevel.Serializable` eşzamanlılığının doğrulanmasını sağlar.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Güçlü veritabanı düzeyi veri bütünlüğü, deterministik migration geçmişi ve Neon/Docker bağımsızlığı.
- **Ödünleşim:** RLS henüz uygulanmadığından tüm sorguların `AppDbContext` global query filter ve `SaveChanges` izolasyonundan geçmesi zorunludur; doğrudan SQL erişimi uygulama sınırları dışında kabul edilir.

## İlgili PR ve Kaynaklar

- **PR:** PR #8 (Database design), PR #14 (PostgreSQL integration tests), PR #32 (`EnforceSingleActiveModelVersion`)
- **Kaynak:** [`docs/architecture/database-design.md`](../architecture/database-design.md), [`docs/architecture/database-erd.mmd`](../architecture/database-erd.mmd), [`backend/src/ChurnIntelligence.Infrastructure/Persistence/AppDbContext.cs`](../../backend/src/ChurnIntelligence.Infrastructure/Persistence/AppDbContext.cs)
