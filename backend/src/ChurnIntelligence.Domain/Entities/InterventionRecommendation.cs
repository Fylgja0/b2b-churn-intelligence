namespace ChurnIntelligence.Domain.Entities;

public sealed class InterventionRecommendation : ITenantScopedEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid ChurnPredictionId { get; set; }
    public Guid? AssignedToUserId { get; set; }
    public string RecommendationType { get; set; } = string.Empty;
    public string RuleCode { get; set; } = string.Empty;
    public int PriorityRank { get; set; }
    public decimal? TopKCutoffPct { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? RuleContext { get; set; }
    public long ConcurrencyVersion { get; set; } = 1;
    public DateTimeOffset RecommendedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
