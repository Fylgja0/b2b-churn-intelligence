namespace ChurnIntelligence.Domain.Interventions;

public static class InterventionRecommendationStatuses
{
    public const string Pending = "pending";
    public const string InProgress = "in_progress";
    public const string Completed = "completed";
    public const string Dismissed = "dismissed";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        Pending,
        InProgress,
        Completed,
        Dismissed
    };
}
