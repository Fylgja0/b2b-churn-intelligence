using ChurnIntelligence.Domain.Entities;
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

        var tenantA = new Tenant
        {
            Id = Guid.CreateVersion7(),
            Name = "Tenant A",
            Slug = "tenant-a",
            Status = "active",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        var tenantB = new Tenant
        {
            Id = Guid.CreateVersion7(),
            Name = "Tenant B",
            Slug = "tenant-b",
            Status = "active",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        var accountA = new Account
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantA.Id,
            ExternalAccountId = "A001",
            Segment = "SMB",
            AcquisitionChannel = "organic",
            AccountCreatedDate = new DateOnly(2024, 1, 1),
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        var accountB = new Account
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantB.Id,
            ExternalAccountId = "B001",
            Segment = "Enterprise",
            AcquisitionChannel = "paid",
            AccountCreatedDate = new DateOnly(2024, 1, 1),
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        await using (var seedContext = new AppDbContext(options, new TenantContext()))
        {
            seedContext.Tenants.AddRange(tenantA, tenantB);
            seedContext.Accounts.AddRange(accountA, accountB);
            await seedContext.SaveChangesAsync();
        }

        // Unset TenantContext must return 0 tenant-scoped rows.
        await using (var unsetContext = new AppDbContext(options, new TenantContext()))
        {
            Assert.Empty(await unsetContext.Tenants.ToListAsync());
            Assert.Empty(await unsetContext.Accounts.ToListAsync());
        }

        // Verified TenantContext for Tenant A must return only Tenant A data.
        var tenantAContext = new TenantContext();
        tenantAContext.SetTenant(tenantA.Id, "owner");

        await using (var scopedContext = new AppDbContext(options, tenantAContext))
        {
            var tenants = await scopedContext.Tenants.ToListAsync();
            var accounts = await scopedContext.Accounts.ToListAsync();

            Assert.Single(tenants);
            Assert.Equal(tenantA.Id, tenants[0].Id);

            Assert.Single(accounts);
            Assert.Equal(accountA.Id, accounts[0].Id);
        }
    }
}
