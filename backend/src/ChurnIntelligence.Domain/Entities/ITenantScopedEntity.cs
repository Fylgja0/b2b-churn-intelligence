namespace ChurnIntelligence.Domain.Entities;

public interface ITenantScopedEntity
{
    Guid TenantId { get; }
}
