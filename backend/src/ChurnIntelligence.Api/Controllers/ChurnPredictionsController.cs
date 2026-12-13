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
    private const int MaxSearchLength = 200;

    [HttpGet]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<PagedResult<ChurnPredictionDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List(
        Guid predictionRunId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = DefaultPageSize,
        [FromQuery] string? search = null,
        [FromQuery] decimal? minProbability = null,
        [FromQuery] decimal? maxProbability = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDirection = null,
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

        string? normalizedSearch = null;
        if (search is not null)
        {
            normalizedSearch = search.Trim();
            if (normalizedSearch.Length > MaxSearchLength)
            {
                ModelState.AddModelError(nameof(search), $"Search must be at most {MaxSearchLength} characters.");
            }
            else if (normalizedSearch.Length == 0)
            {
                normalizedSearch = null;
            }
        }

        if (minProbability is < 0m or > 1m)
        {
            ModelState.AddModelError(nameof(minProbability), "MinProbability must be between 0 and 1.");
        }

        if (maxProbability is < 0m or > 1m)
        {
            ModelState.AddModelError(nameof(maxProbability), "MaxProbability must be between 0 and 1.");
        }

        if (minProbability.HasValue && maxProbability.HasValue && minProbability.Value > maxProbability.Value)
        {
            ModelState.AddModelError(
                nameof(minProbability),
                "MinProbability cannot be greater than MaxProbability.");
        }

        string? normalizedSortBy = null;
        if (sortBy is not null)
        {
            normalizedSortBy = sortBy.Trim();
            if (string.IsNullOrEmpty(normalizedSortBy) || !ChurnPredictionSortFields.Allowed.Contains(normalizedSortBy))
            {
                ModelState.AddModelError(
                    nameof(sortBy),
                    "SortBy must be one of: rank, churnProbability, mrr, scoredAt.");
            }
        }

        string? normalizedSortDirection = null;
        if (sortDirection is not null)
        {
            normalizedSortDirection = sortDirection.Trim();
            if (string.IsNullOrEmpty(normalizedSortDirection) || !ChurnPredictionSortDirections.Allowed.Contains(normalizedSortDirection))
            {
                ModelState.AddModelError(
                    nameof(sortDirection),
                    "SortDirection must be one of: asc, desc.");
            }
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var result = await churnPredictionService.ListByRunAsync(
            new ListChurnPredictionsQuery(
                predictionRunId,
                page,
                pageSize,
                normalizedSearch,
                minProbability,
                maxProbability,
                normalizedSortBy,
                normalizedSortDirection),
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
