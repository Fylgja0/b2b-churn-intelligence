namespace ChurnIntelligence.Domain.Entities;

public sealed class Subscription : ITenantScopedEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AccountId { get; set; }
    public string ExternalSubscriptionId { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal MrrAmount { get; set; }
    public int? Seats { get; set; }
    public DateOnly SubscriptionStartDate { get; set; }
    public DateOnly? SubscriptionEndDate { get; set; }
    public string? Metadata { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
