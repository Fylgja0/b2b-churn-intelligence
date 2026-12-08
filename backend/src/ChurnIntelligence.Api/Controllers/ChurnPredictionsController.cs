using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.ChurnPredictions;
using ChurnIntelligence.Application.Abstractions.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[RequireTenant]
[Route("api/prediction-runs/{predictionRunId:guid}/predictions")]
public sealed class ChurnPredictionsController(IChurnPredictionService churnPredictionService) : ControllerBase
{
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 100;

    [HttpGet]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<PagedResult<ChurnPredictionDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List(
        Guid predictionRunId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = DefaultPageSize,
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

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var result = await churnPredictionService.ListByRunAsync(
            new ListChurnPredictionsQuery(predictionRunId, page, pageSize),
            cancellationToken);

        return result is null ? NotFound() : Ok(result);
    }

    [HttpGet("{predictionId:guid}")]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<ChurnPredictionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(
        Guid predictionRunId,
        Guid predictionId,
        CancellationToken cancellationToken = default)
    {
        var prediction = await churnPredictionService.GetByIdAsync(
            predictionRunId,
            predictionId,
            cancellationToken);

        return prediction is null ? NotFound() : Ok(prediction);
    }
}
