namespace ChurnIntelligence.Domain.Interventions;

public static class InterventionEventTypes
{
    public const string Created = "created";
    public const string Assigned = "assigned";
    public const string StatusChanged = "status_changed";
    public const string Contacted = "contacted";
    public const string OfferSent = "offer_sent";
    public const string Dismissed = "dismissed";
    public const string Completed = "completed";
    public const string OutcomeRecorded = "outcome_recorded";

    public static readonly IReadOnlySet<string> AllowedAll = new HashSet<string>(StringComparer.Ordinal)
    {
        Created,
        Assigned,
        StatusChanged,
        Contacted,
        OfferSent,
        Dismissed,
        Completed,
        OutcomeRecorded
    };

    public static readonly IReadOnlySet<string> AllowedUserInitiated = new HashSet<string>(StringComparer.Ordinal)
    {
        Contacted,
        OfferSent
    };
}
