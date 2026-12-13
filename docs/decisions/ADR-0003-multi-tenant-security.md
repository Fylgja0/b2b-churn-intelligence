# ADR-0003: Veritabanı Tabanlı Tenant Çözümleme, İzolasyon ve Rol Yetkilendirmesi

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-07

## Bağlam

Kullanıcılar birden fazla workspace'e (tenant) farklı rollerle üye olabilir. Tenant rollerinin JWT claim'lerine gömülmesi, rol değişiklikleri veya üyelik devre dışı bırakma işlemlerinin belirteç süresi dolana kadar geçersiz kalmasına (stale authorization) ve token şişmesine yol açar.

## Karar

- Kimlik doğrulama JWT Bearer (`sub` = kullanıcı GUID) ile yapılır; ancak **tenant kimliği ve tenant rolü JWT claim'lerinden okunmaz**.
- `[RequireTenant]` işaretli tüm API uçları tek bir geçerli GUID `X-Tenant-Id` başlığı gerektirir (`TenantResolutionMiddleware`).
- Middleware her istekte veritabanından aktif `Tenant` ve aktif `TenantMember` kaydını doğrular; erişim yoksa kaynak varlığını sızdırmadan `404 Not Found` döner.
- Dört authorization policy (`TenantRead`, `TenantWrite`, `TenantManageMembers`, `TenantOwner`) yalnızca veritabanından çözülen `ITenantContext.Role` değerini değerlendirir.
- `AppDbContext` hem okumalarda global query filter hem de yazmalarda `SaveChanges` write isolation uygular; yeni tenant oluşturma yalnızca kontrollü `BeginProvisioningScope()` içinde mümkündür.
- Üye yönetimi (`TenantMemberService`), rol hiyerarşisini ve tüm `owner` üyeliklerinin değiştirilemez/kaldırılamaz olması kuralını `IsolationLevel.Serializable` işlemiyle sunucu tarafında zorunlu kılar.

## Gerekçe

- Üyelik iptali veya rol düşürme işlemleri anında etkili olur; eski JWT ile yetkisiz erişim devam edemez.
- Okuma (global query filter), yazma (`SaveChanges` isolation) ve şema (composite FK) katmanlarında savunma derinliği (*defense in depth*) sağlanır.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Anlık rol/üyelik güncelliği, güçlü kiracı izolasyonu ve net policy matrisi.
- **Ödünleşim:** Her `[RequireTenant]` isteğinde aktif üyelik için hafif bir veritabanı sorgusu yapılır.

## İlgili PR ve Kaynaklar

- **PR:** PR #10 (Auth foundation), PR #11 (Tenant resolution), PR #12 (Tenant authorization & write isolation), PR #33 (Workspace/Member Management)
- **Kaynak:** [`docs/architecture/security-and-tenancy.md`](../architecture/security-and-tenancy.md), [`backend/src/ChurnIntelligence.Api/Program.cs`](../../backend/src/ChurnIntelligence.Api/Program.cs)
