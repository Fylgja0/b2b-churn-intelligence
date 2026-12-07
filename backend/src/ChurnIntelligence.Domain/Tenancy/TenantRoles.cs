namespace ChurnIntelligence.Domain.Tenancy;

public static class TenantRoles
{
    public const string Owner = "owner";
    public const string Admin = "admin";
    public const string Analyst = "analyst";
    public const string Viewer = "viewer";

    public static readonly IReadOnlyList<string> All =
    [
        Owner,
        Admin,
        Analyst,
        Viewer
    ];
}
