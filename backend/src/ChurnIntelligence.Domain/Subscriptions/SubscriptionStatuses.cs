namespace ChurnIntelligence.Domain.Subscriptions;

public static class SubscriptionStatuses
{
    public const string Active = "active";
    public const string Cancelled = "cancelled";
    public const string Paused = "paused";
    public const string Trial = "trial";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        Active,
        Cancelled,
        Paused,
        Trial
    };
}
