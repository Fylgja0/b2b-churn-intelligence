using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Domain.Interventions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[RequireTenant]
[Route("api/prediction-runs/{predictionRunId:guid}/recommendations")]
public sealed class InterventionRecommendationsController(
    IInterventionRecommendationService recommendationService) : ControllerBase
{
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 100;

    [HttpGet]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<PagedResult<InterventionRecommendationDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List(
        Guid predictionRunId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = DefaultPageSize,
        [FromQuery] string? status = null,
        CancellationToken cancellationToken = default)
    {
        if (page < 1)
        {
            ModelState.AddModelError(nameof(page), "Page must be at least 1.");
        }

        if (pageSize is < 1 or > MaxPageSize)
        {
            ModelState.AddModelError(nameof(pageSize), $"PageSize must be between 1 and {MaxPageSize}.");
        }

        string? normalizedStatus = null;
        if (status is not null)
        {
            normalizedStatus = status.Trim();
            if (string.IsNullOrEmpty(normalizedStatus) ||
                !InterventionRecommendationStatuses.Allowed.Contains(normalizedStatus))
            {
                ModelState.AddModelError(
                    nameof(status),
                    "Status must be one of: pending, in_progress, completed, dismissed.");
            }
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var result = await recommendationService.ListByRunAsync(
            new ListInterventionRecommendationsQuery(predictionRunId, page, pageSize, normalizedStatus),
            cancellationToken);

        return result is null ? NotFound() : Ok(result);
    }

    [HttpGet("{recommendationId:guid}")]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<InterventionRecommendationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(
        Guid predictionRunId,
        Guid recommendationId,
        CancellationToken cancellationToken = default)
    {
        var recommendation = await recommendationService.GetByIdAsync(
            predictionRunId,
            recommendationId,
            cancellationToken);

        return recommendation is null ? NotFound() : Ok(recommendation);
    }
}
