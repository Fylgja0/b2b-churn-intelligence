namespace ChurnIntelligence.Api.Authorization;

public static class TenantPolicies
{
    public const string TenantRead = "TenantRead";
    public const string TenantWrite = "TenantWrite";
    public const string TenantManageMembers = "TenantManageMembers";
    public const string TenantOwner = "TenantOwner";
}
