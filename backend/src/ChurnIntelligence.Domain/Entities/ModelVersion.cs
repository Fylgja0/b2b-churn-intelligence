namespace ChurnIntelligence.Domain.Entities;

public sealed class ModelVersion
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Version { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public string ConfigurationKey { get; set; } = string.Empty;
    public string TargetName { get; set; } = string.Empty;
    public string CalibrationMethod { get; set; } = string.Empty;
    public string Scenario { get; set; } = string.Empty;
    public string ArtifactLocation { get; set; } = string.Empty;
    public string ArtifactSha256 { get; set; } = string.Empty;
    public DateOnly ObservationDate { get; set; }
    public DateOnly DatasetCutoffDate { get; set; }
    public string ValidationStatus { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public string FeatureSchema { get; set; } = string.Empty;
    public string ModelParameters { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}
