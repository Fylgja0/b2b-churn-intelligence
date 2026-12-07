using ChurnIntelligence.Application.Abstractions.Tenancy;

namespace ChurnIntelligence.Infrastructure.Tenancy;

public sealed class TenantContext : ITenantContext
{
    public Guid? TenantId { get; private set; }

    public void SetTenant(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("TenantId cannot be Guid.Empty.", nameof(tenantId));
        }

        if (TenantId.HasValue && TenantId.Value != tenantId)
        {
            throw new InvalidOperationException("TenantId has already been set to a different tenant in the current scope.");
        }

        TenantId = tenantId;
    }
}
