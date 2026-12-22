# ADR-0001: Katmanlı Backend Mimarisi

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-07

## Bağlam

B2B Churn Intelligence backend'i hem REST API (`ChurnIntelligence.Api`) hem de operasyonel CLI araçları (`HistoricalImport`, `ModelGovernance`, `E2EBootstrap`) üzerinden çok kiracılı iş kurallarını, EF Core kalıcılığını ve dış ML inference çağrılarını birlikte yönetmek zorundadır. Tüm kodun tek bir web projesinde toplanması, alan kurallarının HTTP/EF Core ayrıntılarına sıkı bağlanmasına ve test edilebilirliğin düşmesine yol açacaktır.

## Karar

.NET 10 çözümü (`backend/ChurnIntelligence.slnx`) dört ana katmana ve üç paylaşılan CLI aracına ayrılmıştır:

- **`ChurnIntelligence.Domain`:** Hiçbir proje veya NuGet bağımlılığı taşımayan saf alan varlıkları (`ITenantScopedEntity`, domain sabitleri).
- **`ChurnIntelligence.Application`:** Yalnızca `Domain` projesine bağımlı servisler, soyutlamalar (`IChurnInferenceClient`, `ITenantContext` vb.), DTO'lar ve doğrulama mantığı.
- **`ChurnIntelligence.Infrastructure`:** `Domain` ve `Application` projelerine bağımlı EF Core (`AppDbContext`), Npgsql, ASP.NET Core Identity, JWT Bearer yapılandırması, `ChurnInferenceHttpClient` ve readiness health check implementasyonları.
- **`ChurnIntelligence.Api` ve `tools/*`:** `Application` ve `Infrastructure` katmanlarını birleştiren giriş noktaları (`TenantResolutionMiddleware` [`ChurnIntelligence.Api.Tenancy`] ve `TenantRoleAuthorizationHandler` [`ChurnIntelligence.Api.Authorization`] API projesinde yer alır).

Bağımlılık sürümleri `backend/Directory.Build.props` (`net10.0`) ve `backend/Directory.Packages.props` ile merkezi olarak yönetilir.

## Gerekçe

- `Domain` ve `Application` katmanlarının web/EF Core ayrıntılarından ayrılması, aynı iş servislerinin hem Web API hem de CLI araçları (`HistoricalImport`, `ModelGovernance`, `E2EBootstrap`) tarafından tekrar kullanılmasını sağlar.
- Bağımlılık yönünün tek taraflı ve içe doğru olması, birim testlerinin (`ChurnIntelligence.Tests`) hem InMemory hem de PostgreSQL Testcontainers üzerinde temiz biçimde kurulmasına imkan verir.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Açık sorumluluk sınırları, CLI ve API arasında kod paylaşımı, merkezi NuGet güvenlik güncellemelerinin kolaylaşması.
- **Ödünleşim:** Basit CRUD akışlarında bile proje/soyutlama katmanları arasında DTO ve arayüz eşlemesi gerekir.

## İlgili PR ve Kaynaklar

- **PR:** PR #9 (Backend layered foundation), PR #37 (`ChurnIntelligence.E2EBootstrap` CLI)
- **Kaynak:** [`backend/ChurnIntelligence.slnx`](../../backend/ChurnIntelligence.slnx), [`backend/Directory.Packages.props`](../../backend/Directory.Packages.props), [`backend/README.md`](../../backend/README.md)
