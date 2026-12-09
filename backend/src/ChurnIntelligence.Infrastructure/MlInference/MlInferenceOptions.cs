namespace ChurnIntelligence.Infrastructure.MlInference;

public sealed class MlInferenceOptions
{
    public const string SectionName = "MlInference";
    public const int DefaultTimeoutSeconds = 30;

    public string BaseAddress { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;
}
