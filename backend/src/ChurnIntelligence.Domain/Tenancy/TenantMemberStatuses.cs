namespace ChurnIntelligence.Domain.Tenancy;

public static class TenantMemberStatuses
{
    public const string Active = "active";
    public const string Invited = "invited";
    public const string Disabled = "disabled";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        Active,
        Invited,
        Disabled
    };
}
