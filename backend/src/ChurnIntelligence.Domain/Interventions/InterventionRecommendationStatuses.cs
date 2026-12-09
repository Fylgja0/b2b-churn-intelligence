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

    public static readonly IReadOnlySet<string> Terminal = new HashSet<string>(StringComparer.Ordinal)
    {
        Completed,
        Dismissed
    };

    public static readonly IReadOnlySet<string> Assignable = new HashSet<string>(StringComparer.Ordinal)
    {
        Pending,
        InProgress
    };

    public static bool IsTerminal(string status) => Terminal.Contains(status);

    public static bool CanAssign(string status) => Assignable.Contains(status);

    public static bool CanTransition(string currentStatus, string targetStatus) =>
        (currentStatus, targetStatus) switch
        {
            (Pending, InProgress) => true,
            (Pending, Dismissed) => true,
            (InProgress, Completed) => true,
            (InProgress, Dismissed) => true,
            _ => false
        };

    public static string GetTransitionEventType(string targetStatus) =>
        targetStatus switch
        {
            InProgress => InterventionEventTypes.StatusChanged,
            Completed => InterventionEventTypes.Completed,
            Dismissed => InterventionEventTypes.Dismissed,
            _ => throw new ArgumentOutOfRangeException(
                nameof(targetStatus),
                targetStatus,
                "Unsupported target status for lifecycle event mapping.")
        };
}
