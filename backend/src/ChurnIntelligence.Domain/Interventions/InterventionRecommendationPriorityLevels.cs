namespace ChurnIntelligence.Domain.Interventions;

public static class InterventionRecommendationPriorityLevels
{
    public const string Critical = "critical";
    public const string High = "high";
    public const string Medium = "medium";
    public const string Standard = "standard";

    public static IReadOnlyList<string> All { get; } =
    [
        Critical,
        High,
        Medium,
        Standard
    ];

    public static bool IsValid(string? priorityLevel) =>
        !string.IsNullOrWhiteSpace(priorityLevel)
        && All.Contains(priorityLevel, StringComparer.Ordinal);
}
