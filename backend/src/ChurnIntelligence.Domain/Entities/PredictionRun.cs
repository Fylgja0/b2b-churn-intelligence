namespace ChurnIntelligence.Domain.Entities;

public sealed class PredictionRun : ITenantScopedEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid ModelVersionId { get; set; }
    public Guid? InitiatedByUserId { get; set; }
    public string RunType { get; set; } = string.Empty;
    public DateOnly ObservationDate { get; set; }
    public string Status { get; set; } = string.Empty;
    public int TotalScored { get; set; }
    public string? RunConfig { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
