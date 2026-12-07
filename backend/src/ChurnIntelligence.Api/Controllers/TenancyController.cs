using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[Authorize(Policy = TenantPolicies.TenantRead)]
[RequireTenant]
[Route("api/tenancy")]
public sealed class TenancyController(ITenantContext tenantContext) : ControllerBase
{
    [HttpGet("context")]
    [ProducesResponseType<TenantContextResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public IActionResult GetContext()
    {
        if (tenantContext.TenantId is null || string.IsNullOrWhiteSpace(tenantContext.Role))
        {
            return Unauthorized();
        }

        return Ok(new TenantContextResponse(tenantContext.TenantId.Value, tenantContext.Role));
    }
}

public sealed record TenantContextResponse(
    Guid TenantId,
    string Role);
