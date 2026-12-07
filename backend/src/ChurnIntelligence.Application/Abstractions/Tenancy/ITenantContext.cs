namespace ChurnIntelligence.Application.Abstractions.Tenancy;

public interface ITenantContext
{
    Guid? TenantId { get; }
    string? Role { get; }
}
