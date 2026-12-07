namespace ChurnIntelligence.Domain.Entities;

public sealed class Account : ITenantScopedEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public string ExternalAccountId { get; set; } = string.Empty;
    public string? AccountName { get; set; }
    public string Segment { get; set; } = string.Empty;
    public string AcquisitionChannel { get; set; } = string.Empty;
    public string? Region { get; set; }
    public DateOnly AccountCreatedDate { get; set; }
    public string? Metadata { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
