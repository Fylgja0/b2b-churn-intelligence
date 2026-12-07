using System.ComponentModel.DataAnnotations;
using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Accounts;
using ChurnIntelligence.Application.Abstractions.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[RequireTenant]
[Route("api/accounts")]
public sealed class AccountsController(IAccountService accountService) : ControllerBase
{
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 100;

    [HttpGet]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<PagedResult<AccountDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = DefaultPageSize,
        [FromQuery] string? segment = null,
        [FromQuery] string? acquisitionChannel = null,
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

        var result = await accountService.ListAsync(
            new ListAccountsQuery(page, pageSize, segment, acquisitionChannel),
            cancellationToken);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = TenantPolicies.TenantRead)]
    [ProducesResponseType<AccountDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var account = await accountService.GetByIdAsync(id, cancellationToken);
        return account is null ? NotFound() : Ok(account);
    }

    [HttpPost]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType<AccountDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] CreateAccountRequest request,
        CancellationToken cancellationToken)
    {
        if (request.AccountCreatedDate is null || request.AccountCreatedDate.Value == DateOnly.MinValue)
        {
            return ValidationError(
                nameof(request.AccountCreatedDate),
                "AccountCreatedDate is required and cannot be DateOnly.MinValue.");
        }

        var result = await accountService.CreateAsync(
            new CreateAccountCommand(
                request.ExternalAccountId,
                request.AccountName,
                request.Segment,
                request.AcquisitionChannel,
                request.Region,
                request.AccountCreatedDate.Value,
                request.Metadata),
            cancellationToken);

        return result.Status switch
        {
            AccountMutationStatus.Success => CreatedAtAction(
                nameof(GetById),
                new { id = result.Account!.Id },
                result.Account),
            AccountMutationStatus.DuplicateExternalId => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Duplicate external account ID.",
                Detail = "An account with this ExternalAccountId already exists in the active tenant."
            }),
            AccountMutationStatus.ValidationError => ValidationError(result.ErrorField, result.ErrorMessage),
            _ => BadRequest()
        };
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = TenantPolicies.TenantWrite)]
    [ProducesResponseType<AccountDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateAccountRequest request,
        CancellationToken cancellationToken)
    {
        if (request.AccountCreatedDate is null || request.AccountCreatedDate.Value == DateOnly.MinValue)
        {
            return ValidationError(
                nameof(request.AccountCreatedDate),
                "AccountCreatedDate is required and cannot be DateOnly.MinValue.");
        }

        var result = await accountService.UpdateAsync(
            id,
            new UpdateAccountCommand(
                request.ExternalAccountId,
                request.AccountName,
                request.Segment,
                request.AcquisitionChannel,
                request.Region,
                request.AccountCreatedDate.Value,
                request.Metadata),
            cancellationToken);

        return result.Status switch
        {
            AccountMutationStatus.Success => Ok(result.Account),
            AccountMutationStatus.NotFound => NotFound(),
            AccountMutationStatus.DuplicateExternalId => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Duplicate external account ID.",
                Detail = "An account with this ExternalAccountId already exists in the active tenant."
            }),
            AccountMutationStatus.ValidationError => ValidationError(result.ErrorField, result.ErrorMessage),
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
        var status = await accountService.DeleteAsync(id, cancellationToken);

        return status switch
        {
            AccountDeleteStatus.Success => NoContent(),
            AccountDeleteStatus.NotFound => NotFound(),
            AccountDeleteStatus.ConflictHasSubscriptions => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Account cannot be deleted.",
                Detail = "The account has associated subscriptions and cannot be deleted."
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

public sealed record CreateAccountRequest(
    [Required] string ExternalAccountId,
    string? AccountName,
    [Required] string Segment,
    [Required] string AcquisitionChannel,
    string? Region,
    [Required] DateOnly? AccountCreatedDate,
    string? Metadata);

public sealed record UpdateAccountRequest(
    [Required] string ExternalAccountId,
    string? AccountName,
    [Required] string Segment,
    [Required] string AcquisitionChannel,
    string? Region,
    [Required] DateOnly? AccountCreatedDate,
    string? Metadata);
