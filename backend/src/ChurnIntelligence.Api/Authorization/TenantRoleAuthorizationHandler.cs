using ChurnIntelligence.Application.Abstractions.Tenancy;
using Microsoft.AspNetCore.Authorization;

namespace ChurnIntelligence.Api.Authorization;

public sealed class TenantRoleAuthorizationHandler(ITenantContext tenantContext)
    : AuthorizationHandler<TenantRoleRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        TenantRoleRequirement requirement)
    {
        if (tenantContext.TenantId is null || tenantContext.TenantId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(tenantContext.Role))
        {
            return Task.CompletedTask;
        }

        if (requirement.AllowedRoles.Contains(tenantContext.Role))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
