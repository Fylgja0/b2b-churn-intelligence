using System.ComponentModel.DataAnnotations;
using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.PredictionOutcomes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[RequireTenant]
[Route("api/prediction-runs/{predictionRunId:guid}/predictions/{predictionId:guid}/outcome")]
public sealed class PredictionOutcomesController(IPredictionOutcomeService predictionOutcomeService) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<PredictionOutcomeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(
        Guid predictionRunId,
        Guid predictionId,
        CancellationToken cancellationToken = default)
    {
        var outcome = await predictionOutcomeService.GetByPredictionAsync(
            predictionRunId,
            predictionId,
            cancellationToken);

        return outcome is null ? NotFound() : Ok(outcome);
    }

    [HttpPost]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType<PredictionOutcomeDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        Guid predictionRunId,
        Guid predictionId,
        [FromBody] CreatePredictionOutcomeRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ObservedChurn is null)
        {
            return ValidationError(nameof(request.ObservedChurn), "ObservedChurn is required.");
        }

        var result = await predictionOutcomeService.CreateAsync(
            new CreatePredictionOutcomeCommand(
                predictionRunId,
                predictionId,
                request.ObservedChurn.Value,
                request.OutcomeDate,
                request.OutcomeSource),
            cancellationToken);

        return result.Status switch
        {
            PredictionOutcomeCreationStatus.Success => CreatedAtAction(
                nameof(Get),
                new { predictionRunId, predictionId },
                result.Outcome),
            PredictionOutcomeCreationStatus.PredictionNotFound => NotFound(),
            PredictionOutcomeCreationStatus.AlreadyExists => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Outcome already exists.",
                Detail = "A prediction outcome already exists for this prediction."
            }),
            PredictionOutcomeCreationStatus.ObservationWindowIncomplete => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Observation window incomplete.",
                Detail = result.ErrorMessage ?? "The observation window has not completed yet."
            }),
            PredictionOutcomeCreationStatus.NonOperationalPredictionRun => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Non-operational prediction run.",
                Detail = result.ErrorMessage ?? "Prediction outcomes cannot be recorded for historical demo or unvalidated-model prediction runs."
            }),
            PredictionOutcomeCreationStatus.ValidationError => ValidationError(result.ErrorField, result.ErrorMessage),
            _ => BadRequest()
        };
    }

    private ActionResult ValidationError(string? field, string? message)
    {
        ModelState.AddModelError(field ?? string.Empty, message ?? "Validation failed.");
        return ValidationProblem(ModelState);
    }
}

public sealed record CreatePredictionOutcomeRequest(
    [Required] bool? ObservedChurn,
    DateOnly? OutcomeDate,
    [Required] string OutcomeSource);
