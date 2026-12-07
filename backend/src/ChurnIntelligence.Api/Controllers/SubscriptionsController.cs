using System.ComponentModel.DataAnnotations;
using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Subscriptions;
using ChurnIntelligence.Domain.Subscriptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[RequireTenant]
[Route("api/subscriptions")]
public sealed class SubscriptionsController(ISubscriptionService subscriptionService) : ControllerBase
{
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 100;

    [HttpGet]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<PagedResult<SubscriptionDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = DefaultPageSize,
        [FromQuery] Guid? accountId = null,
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

        if (accountId.HasValue && accountId.Value == Guid.Empty)
        {
            ModelState.AddModelError(nameof(accountId), "AccountId cannot be Guid.Empty.");
        }

        string? normalizedStatus = null;
        if (status is not null)
        {
            normalizedStatus = status.Trim();
            if (string.IsNullOrEmpty(normalizedStatus) || !SubscriptionStatuses.Allowed.Contains(normalizedStatus))
            {
                ModelState.AddModelError(
                    nameof(status),
                    "Status must be one of: active, cancelled, paused, trial.");
            }
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var result = await subscriptionService.ListAsync(
            new ListSubscriptionsQuery(page, pageSize, accountId, normalizedStatus),
            cancellationToken);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<SubscriptionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionService.GetByIdAsync(id, cancellationToken);
        return subscription is null ? NotFound() : Ok(subscription);
    }

    [HttpPost]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType<SubscriptionDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] CreateSubscriptionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.SubscriptionStartDate is null || request.SubscriptionStartDate.Value == DateOnly.MinValue)
        {
            ModelState.AddModelError(
                nameof(request.SubscriptionStartDate),
                "SubscriptionStartDate is required and cannot be DateOnly.MinValue.");
        }

        if (request.MrrAmount is null)
        {
            ModelState.AddModelError(nameof(request.MrrAmount), "MrrAmount is required.");
        }

        if (request.AccountId is null || request.AccountId.Value == Guid.Empty)
        {
            ModelState.AddModelError(nameof(request.AccountId), "AccountId is required.");
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var result = await subscriptionService.CreateAsync(
            new CreateSubscriptionCommand(
                request.AccountId!.Value,
                request.ExternalSubscriptionId,
                request.PlanName,
                request.Status,
                request.MrrAmount!.Value,
                request.Seats,
                request.SubscriptionStartDate!.Value,
                request.SubscriptionEndDate,
                request.Metadata),
            cancellationToken);

        return result.Status switch
        {
            SubscriptionMutationStatus.Success => CreatedAtAction(
                nameof(GetById),
                new { id = result.Subscription!.Id },
                result.Subscription),
            SubscriptionMutationStatus.AccountNotFound => NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Account not found.",
                Detail = "The specified account does not exist in the active tenant."
            }),
            SubscriptionMutationStatus.DuplicateExternalId => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Duplicate external subscription ID.",
                Detail = "A subscription with this ExternalSubscriptionId already exists in the active tenant."
            }),
            SubscriptionMutationStatus.ValidationError => ValidationError(result.ErrorField, result.ErrorMessage),
            _ => BadRequest()
        };
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType<SubscriptionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateSubscriptionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.SubscriptionStartDate is null || request.SubscriptionStartDate.Value == DateOnly.MinValue)
        {
            ModelState.AddModelError(
                nameof(request.SubscriptionStartDate),
                "SubscriptionStartDate is required and cannot be DateOnly.MinValue.");
        }

        if (request.MrrAmount is null)
        {
            ModelState.AddModelError(nameof(request.MrrAmount), "MrrAmount is required.");
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var result = await subscriptionService.UpdateAsync(
            id,
            new UpdateSubscriptionCommand(
                request.ExternalSubscriptionId,
                request.PlanName,
                request.Status,
                request.MrrAmount!.Value,
                request.Seats,
                request.SubscriptionStartDate!.Value,
                request.SubscriptionEndDate,
                request.Metadata),
            cancellationToken);

        return result.Status switch
        {
            SubscriptionMutationStatus.Success => Ok(result.Subscription),
            SubscriptionMutationStatus.NotFound => NotFound(),
            SubscriptionMutationStatus.DuplicateExternalId => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Duplicate external subscription ID.",
                Detail = "A subscription with this ExternalSubscriptionId already exists in the active tenant."
            }),
            SubscriptionMutationStatus.ValidationError => ValidationError(result.ErrorField, result.ErrorMessage),
            _ => BadRequest()
        };
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var status = await subscriptionService.DeleteAsync(id, cancellationToken);

        return status switch
        {
            SubscriptionDeleteStatus.Success => NoContent(),
            SubscriptionDeleteStatus.NotFound => NotFound(),
            SubscriptionDeleteStatus.ConflictInUse => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Subscription cannot be deleted.",
                Detail = "The subscription is referenced by predictions or intervention events."
            }),
            _ => BadRequest()
        };
    }

    private ActionResult ValidationError(string? field, string? message)
    {
        ModelState.AddModelError(field ?? string.Empty, message ?? "Validation failed.");
        return ValidationProblem(ModelState);
    }
}

public sealed record CreateSubscriptionRequest(
    [Required] Guid? AccountId,
    [Required] string ExternalSubscriptionId,
    [Required] string PlanName,
    [Required] string Status,
    [Required] decimal? MrrAmount,
    int? Seats,
    [Required] DateOnly? SubscriptionStartDate,
    DateOnly? SubscriptionEndDate,
    string? Metadata);

public sealed record UpdateSubscriptionRequest(
    [Required] string ExternalSubscriptionId,
    [Required] string PlanName,
    [Required] string Status,
    [Required] decimal? MrrAmount,
    int? Seats,
    [Required] DateOnly? SubscriptionStartDate,
    DateOnly? SubscriptionEndDate,
    string? Metadata);
