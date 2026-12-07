using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ChurnIntelligence.Tests.Tenancy;

public sealed class TenantQueryFilterTests
{
    [Fact]
    public async Task GlobalQueryFilters_ShouldReturnNothingWhenUnset_AndOnlySelectedTenantWhenSet()
    {
        var dbName = Guid.NewGuid().ToString();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var ownerId = Guid.CreateVersion7();
        Guid tenantAId;
        Guid tenantBId;
        Guid accountAId;

        await using (var seedContext = new AppDbContext(options, new TenantContext()))
        {
            var provisioning = new TenantProvisioningService(seedContext, TimeProvider.System);
            var resA = await provisioning.CreateTenantAsync(new(ownerId, "Tenant A", "tenant-a"));
            var resB = await provisioning.CreateTenantAsync(new(ownerId, "Tenant B", "tenant-b"));
            tenantAId = resA.Tenant!.TenantId;
            tenantBId = resB.Tenant!.TenantId;
        }

        var ctxA = new TenantContext();
        ctxA.SetTenant(tenantAId, TenantRoles.Owner);
        await using (var dbA = new AppDbContext(options, ctxA))
        {
            var accountA = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                ExternalAccountId = "A001",
                Segment = "SMB",
                AcquisitionChannel = "organic",
                AccountCreatedDate = new DateOnly(2024, 1, 1),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            accountAId = accountA.Id;
            dbA.Accounts.Add(accountA);
            await dbA.SaveChangesAsync();
        }

        var ctxB = new TenantContext();
        ctxB.SetTenant(tenantBId, TenantRoles.Owner);
        await using (var dbB = new AppDbContext(options, ctxB))
        {
            dbB.Accounts.Add(new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantBId,
                ExternalAccountId = "B001",
                Segment = "Enterprise",
                AcquisitionChannel = "paid",
                AccountCreatedDate = new DateOnly(2024, 1, 1),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await dbB.SaveChangesAsync();
        }

        // Unset TenantContext must return 0 tenant-scoped rows.
        await using (var unsetContext = new AppDbContext(options, new TenantContext()))
        {
            Assert.Empty(await unsetContext.Tenants.ToListAsync());
            Assert.Empty(await unsetContext.Accounts.ToListAsync());
        }

        // Verified TenantContext for Tenant A must return only Tenant A data.
        var tenantAContext = new TenantContext();
        tenantAContext.SetTenant(tenantAId, TenantRoles.Owner);

        await using (var scopedContext = new AppDbContext(options, tenantAContext))
        {
            var tenants = await scopedContext.Tenants.ToListAsync();
            var accounts = await scopedContext.Accounts.ToListAsync();

            Assert.Single(tenants);
            Assert.Equal(tenantAId, tenants[0].Id);

            Assert.Single(accounts);
            Assert.Equal(accountAId, accounts[0].Id);
        }
    }
}
