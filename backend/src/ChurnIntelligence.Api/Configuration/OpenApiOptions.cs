namespace ChurnIntelligence.Api.Configuration;

public sealed class OpenApiOptions
{
    public const string SectionName = "OpenApi";

    public bool? Enabled { get; set; }

    public bool IsEnabled(bool isDevelopment) => Enabled ?? isDevelopment;
}
