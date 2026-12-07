using ChurnIntelligence.Infrastructure.Tenancy;
using Xunit;

namespace ChurnIntelligence.Tests.Tenancy;

public sealed class TenantContextTests
{
    [Fact]
    public void SetTenant_ShouldThrow_WhenSwitchingToDifferentTenantInSameScope()
    {
        var context = new TenantContext();
        var tenantA = Guid.CreateVersion7();
        var tenantB = Guid.CreateVersion7();

        context.SetTenant(tenantA, "owner");

        Assert.Equal(tenantA, context.TenantId);
        Assert.Equal("owner", context.Role);

        Assert.Throws<InvalidOperationException>(() => context.SetTenant(tenantB, "owner"));
        Assert.Throws<InvalidOperationException>(() => context.SetTenant(tenantA, "viewer"));
    }

    [Fact]
    public void SetTenant_ShouldAllowIdempotentAssignment_OfSameTenantAndRole()
    {
        var context = new TenantContext();
        var tenantId = Guid.CreateVersion7();

        context.SetTenant(tenantId, "analyst");
        context.SetTenant(tenantId, "analyst");

        Assert.Equal(tenantId, context.TenantId);
        Assert.Equal("analyst", context.Role);
    }

    [Fact]
    public void SetTenant_ShouldRejectEmptyGuidOrWhitespaceRole()
    {
        var context = new TenantContext();

        Assert.Throws<ArgumentException>(() => context.SetTenant(Guid.Empty, "owner"));
        Assert.Throws<ArgumentException>(() => context.SetTenant(Guid.CreateVersion7(), ""));
        Assert.Null(context.TenantId);
        Assert.Null(context.Role);
    }
}
