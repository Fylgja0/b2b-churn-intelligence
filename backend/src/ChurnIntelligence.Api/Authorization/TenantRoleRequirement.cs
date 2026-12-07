using Microsoft.AspNetCore.Authorization;

namespace ChurnIntelligence.Api.Authorization;

public sealed class TenantRoleRequirement(params IEnumerable<string> allowedRoles)
    : IAuthorizationRequirement
{
    public IReadOnlySet<string> AllowedRoles { get; } =
        new HashSet<string>(allowedRoles, StringComparer.Ordinal);
}
