using ChurnIntelligence.Application.Abstractions.Tenancy;

namespace ChurnIntelligence.Infrastructure.Tenancy;

public sealed class TenantContext : ITenantContext, ITenantContextSetter
{
    public Guid? TenantId { get; private set; }
    public string? Role { get; private set; }

    void ITenantContextSetter.SetTenant(Guid tenantId, string role) => SetTenant(tenantId, role);

    internal void SetTenant(Guid tenantId, string role)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("TenantId cannot be Guid.Empty.", nameof(tenantId));
        }

        if (string.IsNullOrWhiteSpace(role))
        {
            throw new ArgumentException("Role cannot be null or whitespace.", nameof(role));
        }

        if (TenantId.HasValue && TenantId.Value != tenantId)
        {
            throw new InvalidOperationException("TenantId has already been set to a different tenant in the current scope.");
        }

        if (Role is not null && !string.Equals(Role, role, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Role has already been set to a different value in the current scope.");
        }

        TenantId = tenantId;
        Role = role;
    }
}
