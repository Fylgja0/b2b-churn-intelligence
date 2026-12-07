namespace ChurnIntelligence.Domain.Entities;

public sealed class PredictionOutcome : ITenantScopedEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid ChurnPredictionId { get; set; }
    public bool ObservedChurn { get; set; }
    public DateOnly? OutcomeDate { get; set; }
    public DateTimeOffset ObservedAt { get; set; }
    public string OutcomeSource { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}
