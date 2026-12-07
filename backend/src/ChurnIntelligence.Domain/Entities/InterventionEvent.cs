namespace ChurnIntelligence.Domain.Entities;

public sealed class InterventionEvent : ITenantScopedEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid? RecommendationId { get; set; }
    public Guid? SubscriptionId { get; set; }
    public Guid? ActorUserId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string? Channel { get; set; }
    public string? Notes { get; set; }
    public string? EventPayload { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
