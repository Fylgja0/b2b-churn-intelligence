namespace ChurnIntelligence.Domain.Interventions;

public static class InterventionEventChannels
{
    public const string Email = "email";
    public const string Call = "call";
    public const string Meeting = "meeting";
    public const string InApp = "in_app";
    public const string System = "system";

    public static readonly IReadOnlySet<string> AllowedAll = new HashSet<string>(StringComparer.Ordinal)
    {
        Email,
        Call,
        Meeting,
        InApp,
        System
    };

    public static readonly IReadOnlySet<string> AllowedUserInitiated = new HashSet<string>(StringComparer.Ordinal)
    {
        Email,
        Call,
        Meeting,
        InApp
    };
}
