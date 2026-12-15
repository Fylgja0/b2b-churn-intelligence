using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[RequireTenant]
[Authorize(Policy = TenantPolicies.TenantRead)]
[Route("api/dashboard")]
public sealed class DashboardController(IDashboardService dashboardService) : ControllerBase
{
    [HttpGet("summary")]
    [ProducesResponseType<DashboardSummaryDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSummary(CancellationToken cancellationToken)
    {
        var summary = await dashboardService.GetSummaryAsync(cancellationToken);
        return Ok(summary);
    }
}
