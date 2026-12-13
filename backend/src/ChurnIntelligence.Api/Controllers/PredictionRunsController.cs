using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[RequireTenant]
[Route("api/prediction-runs")]
public sealed class PredictionRunsController(
    IPredictionRunService predictionRunService,
    IHistoricalCohortService historicalCohortService) : ControllerBase
{
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 100;

    [HttpGet]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<PagedResult<PredictionRunDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = DefaultPageSize,
        [FromQuery] string? status = null,
        [FromQuery] string? runType = null,
        [FromQuery] Guid? modelVersionId = null,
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

        var result = await predictionRunService.ListAsync(
            new ListPredictionRunsQuery(page, pageSize, status, runType, modelVersionId),
            cancellationToken);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<PredictionRunDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var predictionRun = await predictionRunService.GetByIdAsync(id, cancellationToken);
        return predictionRun is null ? NotFound() : Ok(predictionRun);
    }

    [HttpGet("historical-cohort/preview")]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<HistoricalCohortSummaryDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PreviewHistoricalCohort(CancellationToken cancellationToken)
    {
        var result = await historicalCohortService.PrepareHistoricalCohortAsync(cancellationToken);

        if (!result.Succeeded)
        {
            return MapCohortFailure(result.FailureReason, result.ErrorMessage, "Historical cohort preview failed.");
        }

        return Ok(result.Summary);
    }

    [HttpGet("historical-demo/preview")]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<HistoricalCohortSummaryDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PreviewHistoricalDemo(CancellationToken cancellationToken)
    {
        var result = await historicalCohortService.PrepareHistoricalDemoCohortAsync(cancellationToken);

        if (!result.Succeeded)
        {
            return MapCohortFailure(result.FailureReason, result.ErrorMessage, "Historical demo preview failed.");
        }

        return Ok(result.Summary);
    }

    [HttpPost("historical-simulation")]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType<PredictionRunDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<IActionResult> ExecuteHistoricalSimulation(
        [FromServices] IPredictionRunExecutionService predictionRunExecutionService,
        CancellationToken cancellationToken) =>
        ExecuteCohortRunAsync(
            predictionRunExecutionService.ExecuteHistoricalSimulationAsync,
            "Historical simulation failed.",
            cancellationToken);

    [HttpPost("historical-demo")]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType<PredictionRunDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<IActionResult> ExecuteHistoricalDemo(
        [FromServices] IPredictionRunExecutionService predictionRunExecutionService,
        CancellationToken cancellationToken) =>
        ExecuteCohortRunAsync(
            predictionRunExecutionService.ExecuteHistoricalDemoAsync,
            "Historical demo failed.",
            cancellationToken);

    private async Task<IActionResult> ExecuteCohortRunAsync(
        Func<ExecuteHistoricalSimulationCommand, CancellationToken, Task<HistoricalSimulationExecutionResult>> executeAsync,
        string fallbackErrorTitle,
        CancellationToken cancellationToken)
    {
        var subjectClaim = User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        if (!Guid.TryParse(subjectClaim, out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var executionResult = await executeAsync(
            new ExecuteHistoricalSimulationCommand(userId),
            cancellationToken);

        if (!executionResult.RunCreated)
        {
            return MapCohortFailure(
                executionResult.PreparationFailureReason,
                executionResult.ErrorMessage,
                fallbackErrorTitle);
        }

        var predictionRun = await predictionRunService.GetByIdAsync(
            executionResult.PredictionRunId!.Value,
            cancellationToken);

        if (predictionRun is null)
        {
            throw new InvalidOperationException(
                $"Created prediction run '{executionResult.PredictionRunId}' could not be loaded.");
        }

        return CreatedAtAction(
            nameof(GetById),
            new { id = predictionRun.Id },
            predictionRun);
    }

    private IActionResult MapCohortFailure(
        HistoricalCohortFailureReason failureReason,
        string? errorMessage,
        string fallbackErrorTitle) =>
        failureReason switch
        {
            HistoricalCohortFailureReason.ActiveModelNotFound => Problem(
                title: "Active model version not found.",
                detail: errorMessage,
                statusCode: StatusCodes.Status404NotFound),
            HistoricalCohortFailureReason.MultipleActiveModelsFound => Problem(
                title: "Multiple active model versions found.",
                detail: errorMessage,
                statusCode: StatusCodes.Status409Conflict),
            HistoricalCohortFailureReason.ActiveModelNotValidated => Problem(
                title: "Active model version is not validated.",
                detail: errorMessage,
                statusCode: StatusCodes.Status409Conflict),
            HistoricalCohortFailureReason.HistoricalDemoDisabled => Problem(
                title: "Historical demo mode is disabled.",
                detail: errorMessage,
                statusCode: StatusCodes.Status404NotFound),
            HistoricalCohortFailureReason.DemoCandidateNotFound => Problem(
                title: "Historical demo candidate model not found.",
                detail: errorMessage,
                statusCode: StatusCodes.Status404NotFound),
            HistoricalCohortFailureReason.MultipleDemoCandidatesFound => Problem(
                title: "Multiple historical demo candidate models found.",
                detail: errorMessage,
                statusCode: StatusCodes.Status409Conflict),
            _ => Problem(
                title: fallbackErrorTitle,
                detail: errorMessage,
                statusCode: StatusCodes.Status500InternalServerError)
        };
}
