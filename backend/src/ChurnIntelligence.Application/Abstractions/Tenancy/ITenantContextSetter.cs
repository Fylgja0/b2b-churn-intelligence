namespace ChurnIntelligence.Application.Abstractions.Tenancy;

public interface ITenantContextSetter
{
    void SetTenant(Guid tenantId, string role);
}
