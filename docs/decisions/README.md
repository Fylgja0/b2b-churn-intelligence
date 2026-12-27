# Mimari Karar Kayıtları (ADR)

Bu dizin, B2B Churn Intelligence platformunun mimarisini, güvenlik sınırlarını, veri tasarımını ve ML yönetişim kurallarını şekillendiren geçmişte alınmış ve uygulamaya geçirilmiş temel kararların geriye dönük (*retrospective*) kayıtlarını içerir.

Her ADR, yalnızca kaynak kod, migration geçmişi, deney raporları ve birleştirilmiş PR'larla doğrulanabilen kararları ve ödünleşimleri belgeler.

| ADR | Başlık | Durum | Tarih | İlgili PR'lar |
| --- | --- | --- | --- | --- |
| [ADR-0001](ADR-0001-layered-backend-architecture.md) | Katmanlı Backend Mimarisi (`Domain` / `Application` / `Infrastructure` / `Api`) | Kabul Edildi (Uygulandı) | 2026-12-07 | PR #9, PR #37 |
| [ADR-0002](ADR-0002-postgresql-and-database-design.md) | PostgreSQL/Neon ve Çok Kiracılı Veritabanı Tasarım Tercihleri | Kabul Edildi (Uygulandı) | 2026-12-06 | PR #8, PR #14, PR #32 |
| [ADR-0003](ADR-0003-multi-tenant-security.md) | Veritabanı Tabanlı Tenant Çözümleme, İzolasyon ve Rol Yetkilendirmesi | Kabul Edildi (Uygulandı) | 2026-12-07 | PR #10, PR #11, PR #12, PR #33, PR #41 |
| [ADR-0004](ADR-0004-frontend-bff-authentication.md) | Next.js BFF ve HttpOnly Cookie Tabanlı Authentication Sınırı | Kabul Edildi (Uygulandı) | 2026-12-14 | PR #33, PR #47 |
| [ADR-0005](ADR-0005-ml-inference-boundary.md) | .NET Orkestrasyonu ile Stateless FastAPI ML Inference Sorumluluk Ayrımı | Kabul Edildi (Uygulandı) | 2026-12-09 | PR #23, PR #25, PR #26, PR #32 |
| [ADR-0006](ADR-0006-model-governance-and-prototype-safety.md) | Model Yönetişimi, Yalnızca `validated` Promotion ve Prototip Güvenlik Sınırları | Kabul Edildi (Uygulandı) | 2026-12-11 | PR #16, PR #21, PR #32, PR #33, PR #38, PR #46, PR #47 |
| [ADR-0007](ADR-0007-temporal-model-evaluation.md) | Account-Disjoint Temporal Model Değerlendirme ve Metodolojik Sınırlar | Kabul Edildi (Uygulandı) | 2026-12-10 | PR #30, PR #31, PR #39, PR #40 |
| [ADR-0008](ADR-0008-human-in-the-loop-interventions.md) | İnsan Denetimli Top-K Müdahale Önerileri ve Otomatik Aksiyonlardan Kaçınma | Kabul Edildi (Uygulandı) | 2026-12-09 | PR #27, PR #33, PR #46, PR #47 |
| [ADR-0009](ADR-0009-dual-data-import-architecture.md) | İki Katmanlı Veri İçe Aktarma Mimarisi (`HistoricalImport` CLI vs Kiracı CSV API) | Kabul Edildi (Uygulandı) | 2026-12-15 | PR #21, PR #35, PR #36 |
| [ADR-0010](ADR-0010-runtime-isolation-and-e2e-bootstrap.md) | Çalışma Zamanı Topolojisi, Ortam İzolasyonu ve Güvenli E2E Bootstrap Sınırı | Kabul Edildi (Uygulandı) | 2026-12-15 | PR #28, PR #37, PR #41 |
| [ADR-0011](ADR-0011-secure-session-lifecycle-and-refresh-rotation.md) | Güvenli Oturum Yaşam Döngüsü, Refresh Token Rotasyonu ve DataProtection Kalıcılığı | Kabul Edildi (Uygulandı) | 2026-12-25 | PR #47 |
