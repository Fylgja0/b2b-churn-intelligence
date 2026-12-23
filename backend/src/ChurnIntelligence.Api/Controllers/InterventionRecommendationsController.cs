using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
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
    IInterventionRecommendationService recommendationService,
    IDemoInterventionPreviewService demoPreviewService,
    IInterventionDecisionService decisionService,
    IInterventionEventService eventService) : ControllerBase
{
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 100;

    [HttpGet("preview")]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<DemoRecommendationPreviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PreviewDemo(
        Guid predictionRunId,
        [FromQuery] int capacityPct = 10,
        CancellationToken cancellationToken = default)
    {
        if (!InterventionRecommendationRuleCodes.IsSupportedTopKCapacity(capacityPct))
        {
            ModelState.AddModelError(
                nameof(capacityPct),
                "CapacityPct must be one of: 5, 10, 15, 20.");
            return ValidationProblem(ModelState);
        }

        var result = await demoPreviewService.PreviewTopKAsync(
            predictionRunId,
            capacityPct,
            cancellationToken);

        if (!result.Succeeded)
        {
            return result.FailureReason switch
            {
                DemoRecommendationPreviewFailureReason.InvalidCapacity => Problem(
                    title: "Invalid capacity percentage.",
                    detail: result.ErrorMessage,
                    statusCode: StatusCodes.Status400BadRequest),
                DemoRecommendationPreviewFailureReason.PredictionRunNotFound => Problem(
                    title: "Prediction run not found.",
                    detail: result.ErrorMessage,
                    statusCode: StatusCodes.Status404NotFound),
                DemoRecommendationPreviewFailureReason.NotHistoricalDemoRun
                    or DemoRecommendationPreviewFailureReason.PredictionRunNotCompleted
                    or DemoRecommendationPreviewFailureReason.EmptyScoredRun
                    or DemoRecommendationPreviewFailureReason.DataIntegrityViolation => Problem(
                        title: "Demo recommendation preview unavailable.",
                        detail: result.ErrorMessage,
                        statusCode: StatusCodes.Status409Conflict),
                _ => Problem(
                    title: "Demo recommendation preview failed.",
                    detail: result.ErrorMessage,
                    statusCode: StatusCodes.Status500InternalServerError)
            };
        }

        return Ok(result.Response);
    }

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

    [HttpPost("generate")]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType<GenerateTopKRecommendationsResponseDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<GenerateTopKRecommendationsResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Generate(
        Guid predictionRunId,
        [FromBody] GenerateRecommendationsRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetAuthenticatedUserId(out var actorUserId))
        {
            return Unauthorized();
        }

        if (!InterventionRecommendationRuleCodes.IsSupportedTopKCapacity(request.CapacityPct))
        {
            ModelState.AddModelError(
                nameof(request.CapacityPct),
                "CapacityPct must be one of: 5, 10, 15, 20.");
            return ValidationProblem(ModelState);
        }

        var result = await decisionService.GenerateTopKAsync(
            new GenerateTopKRecommendationsCommand(predictionRunId, request.CapacityPct, actorUserId),
            cancellationToken);

        if (!result.Succeeded)
        {
            return result.FailureReason switch
            {
                GenerateTopKRecommendationsFailureReason.InvalidCapacity => Problem(
                    title: "Invalid capacity percentage.",
                    detail: result.ErrorMessage,
                    statusCode: StatusCodes.Status400BadRequest),
                GenerateTopKRecommendationsFailureReason.PredictionRunNotFound => Problem(
                    title: "Prediction run not found.",
                    detail: result.ErrorMessage,
                    statusCode: StatusCodes.Status404NotFound),
                GenerateTopKRecommendationsFailureReason.PredictionRunNotCompleted
                    or GenerateTopKRecommendationsFailureReason.EmptyScoredRun
                    or GenerateTopKRecommendationsFailureReason.DataIntegrityViolation
                    or GenerateTopKRecommendationsFailureReason.ExistingRecommendationsMismatch
                    or GenerateTopKRecommendationsFailureReason.NonOperationalPredictionRun => Problem(
                        title: "Recommendation generation conflict.",
                        detail: result.ErrorMessage,
                        statusCode: StatusCodes.Status409Conflict),
                _ => Problem(
                    title: "Recommendation generation failed.",
                    detail: result.ErrorMessage,
                    statusCode: StatusCodes.Status500InternalServerError)
            };
        }

        var response = result.Response!;
        if (response.AlreadyGenerated)
        {
            return Ok(response);
        }

        return CreatedAtAction(nameof(List), new { predictionRunId }, response);
    }

    [HttpPatch("{recommendationId:guid}/assignee")]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType<InterventionRecommendationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateAssignee(
        Guid predictionRunId,
        Guid recommendationId,
        [FromBody] UpdateRecommendationAssigneeRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetAuthenticatedUserId(out var actorUserId))
        {
            return Unauthorized();
        }

        var result = await decisionService.UpdateAssigneeAsync(
            new UpdateRecommendationAssigneeCommand(
                predictionRunId,
                recommendationId,
                request.AssignedToUserId,
                actorUserId),
            cancellationToken);

        if (!result.Succeeded)
        {
            return MapUpdateFailure(result);
        }

        var updated = await recommendationService.GetByIdAsync(
            predictionRunId,
            recommendationId,
            cancellationToken);

        return updated is null ? NotFound() : Ok(updated);
    }

    [HttpPatch("{recommendationId:guid}/status")]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType<InterventionRecommendationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateStatus(
        Guid predictionRunId,
        Guid recommendationId,
        [FromBody] UpdateRecommendationStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetAuthenticatedUserId(out var actorUserId))
        {
            return Unauthorized();
        }

        var normalizedStatus = request.Status?.Trim() ?? string.Empty;
        if (!InterventionRecommendationStatuses.Allowed.Contains(normalizedStatus))
        {
            ModelState.AddModelError(
                nameof(request.Status),
                "Status must be one of: pending, in_progress, completed, dismissed.");
            return ValidationProblem(ModelState);
        }

        var result = await decisionService.UpdateStatusAsync(
            new UpdateRecommendationStatusCommand(
                predictionRunId,
                recommendationId,
                normalizedStatus,
                request.Notes,
                actorUserId),
            cancellationToken);

        if (!result.Succeeded)
        {
            return MapUpdateFailure(result);
        }

        var updated = await recommendationService.GetByIdAsync(
            predictionRunId,
            recommendationId,
            cancellationToken);

        return updated is null ? NotFound() : Ok(updated);
    }

    [HttpGet("{recommendationId:guid}/events")]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<PagedResult<InterventionEventDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListEvents(
        Guid predictionRunId,
        Guid recommendationId,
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

        var result = await eventService.ListByRecommendationAsync(
            new ListInterventionEventsQuery(predictionRunId, recommendationId, page, pageSize),
            cancellationToken);

        return result is null ? NotFound() : Ok(result);
    }

    [HttpPost("{recommendationId:guid}/events")]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType<InterventionEventDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateEvent(
        Guid predictionRunId,
        Guid recommendationId,
        [FromBody] CreateInterventionEventRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetAuthenticatedUserId(out var actorUserId))
        {
            return Unauthorized();
        }

        var normalizedEventType = request.EventType?.Trim() ?? string.Empty;
        if (!InterventionEventTypes.AllowedUserInitiated.Contains(normalizedEventType))
        {
            ModelState.AddModelError(
                nameof(request.EventType),
                "EventType must be one of: contacted, offer_sent.");
        }

        var normalizedChannel = request.Channel?.Trim() ?? string.Empty;
        if (!InterventionEventChannels.AllowedUserInitiated.Contains(normalizedChannel))
        {
            ModelState.AddModelError(
                nameof(request.Channel),
                "Channel must be one of: email, call, meeting, in_app.");
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var result = await eventService.CreateAsync(
            new CreateInterventionEventCommand(
                predictionRunId,
                recommendationId,
                normalizedEventType,
                normalizedChannel,
                request.Notes,
                request.EventPayload,
                actorUserId),
            cancellationToken);

        if (!result.Succeeded)
        {
            return result.FailureReason switch
            {
                CreateInterventionEventFailureReason.RecommendationNotFound => NotFound(),
                CreateInterventionEventFailureReason.InvalidInput => Problem(
                    title: "Invalid intervention event.",
                    detail: result.ErrorMessage,
                    statusCode: StatusCodes.Status400BadRequest),
                CreateInterventionEventFailureReason.TerminalRecommendation => Problem(
                    title: "Recommendation is in a terminal state.",
                    detail: result.ErrorMessage,
                    statusCode: StatusCodes.Status409Conflict),
                CreateInterventionEventFailureReason.NonOperationalPredictionRun => Problem(
                    title: "Non-operational prediction run.",
                    detail: result.ErrorMessage,
                    statusCode: StatusCodes.Status409Conflict),
                _ => Problem(
                    title: "Failed to record intervention event.",
                    detail: result.ErrorMessage,
                    statusCode: StatusCodes.Status500InternalServerError)
            };
        }

        return StatusCode(StatusCodes.Status201Created, result.Event);
    }

    private IActionResult MapUpdateFailure(UpdateRecommendationResult result) =>
        result.FailureReason switch
        {
            UpdateRecommendationFailureReason.NotFound => NotFound(),
            UpdateRecommendationFailureReason.InvalidInput => Problem(
                title: "Invalid recommendation update.",
                detail: result.ErrorMessage,
                statusCode: StatusCodes.Status400BadRequest),
            UpdateRecommendationFailureReason.InvalidAssignee => Problem(
                title: "Invalid assignee.",
                detail: result.ErrorMessage,
                statusCode: StatusCodes.Status400BadRequest),
            UpdateRecommendationFailureReason.TerminalStatus
                or UpdateRecommendationFailureReason.InvalidStatusTransition => Problem(
                    title: "Recommendation state conflict.",
                    detail: result.ErrorMessage,
                    statusCode: StatusCodes.Status409Conflict),
            UpdateRecommendationFailureReason.ConcurrencyConflict => Problem(
                title: "Recommendation concurrency conflict.",
                detail: result.ErrorMessage,
                statusCode: StatusCodes.Status409Conflict),
            UpdateRecommendationFailureReason.NonOperationalPredictionRun => Problem(
                title: "Non-operational prediction run.",
                detail: result.ErrorMessage,
                statusCode: StatusCodes.Status409Conflict),
            _ => Problem(
                title: "Recommendation update failed.",
                detail: result.ErrorMessage,
                statusCode: StatusCodes.Status500InternalServerError)
        };

    private bool TryGetAuthenticatedUserId(out Guid userId)
    {
        var subjectClaim = User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        return Guid.TryParse(subjectClaim, out userId) && userId != Guid.Empty;
    }
}

public sealed record GenerateRecommendationsRequest(int CapacityPct);

public sealed record UpdateRecommendationAssigneeRequest(Guid? AssignedToUserId);

public sealed record UpdateRecommendationStatusRequest(string Status, string? Notes = null);

public sealed record CreateInterventionEventRequest(
    string EventType,
    string Channel,
    string? Notes = null,
    string? EventPayload = null);
