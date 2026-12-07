namespace ChurnIntelligence.Domain.Entities;

public sealed class ChurnPrediction : ITenantScopedEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid PredictionRunId { get; set; }
    public Guid SubscriptionId { get; set; }
    public decimal ChurnProbability { get; set; }
    public int RankPosition { get; set; }
    public string InputFeatures { get; set; } = string.Empty;
    public DateTimeOffset ScoredAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
