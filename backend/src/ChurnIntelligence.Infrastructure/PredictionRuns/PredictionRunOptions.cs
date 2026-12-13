namespace ChurnIntelligence.Infrastructure.PredictionRuns;

public sealed class PredictionRunOptions
{
    public const string SectionName = "PredictionRuns";

    public bool EnableHistoricalDemo { get; set; } = false;
}
