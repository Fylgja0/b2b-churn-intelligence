using System.ComponentModel.DataAnnotations;
using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[RequireTenant]
[Authorize(Policy = TenantPolicies.TenantManageMembers)]
[Route("api/tenancy/members")]
public sealed class TenantMembersController(ITenantMemberService memberService) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<TenantMemberDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken = default)
    {
        var members = await memberService.ListAsync(cancellationToken);
        return Ok(members);
    }

    [HttpPost]
    [ProducesResponseType<TenantMemberDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Add(
        [FromBody] AddTenantMemberRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await memberService.AddByEmailAsync(
            new AddTenantMemberCommand(request.Email, request.Role),
            cancellationToken);

        return result.Succeeded
            ? StatusCode(StatusCodes.Status201Created, result.Member)
            : MapFailure(result);
    }

    [HttpPatch("{userId:guid}/role")]
    [ProducesResponseType<TenantMemberDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateRole(
        Guid userId,
        [FromBody] UpdateTenantMemberRoleRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await memberService.UpdateRoleAsync(
            new UpdateTenantMemberRoleCommand(userId, request.Role),
            cancellationToken);

        return result.Succeeded ? Ok(result.Member) : MapFailure(result);
    }

    [HttpDelete("{userId:guid}")]
    [ProducesResponseType<TenantMemberDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Remove(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var result = await memberService.RemoveAsync(
            new RemoveTenantMemberCommand(userId),
            cancellationToken);

        return result.Succeeded ? Ok(result.Member) : MapFailure(result);
    }

    private IActionResult MapFailure(TenantMemberMutationResult result)
    {
        switch (result.FailureReason)
        {
            case TenantMemberMutationFailureReason.ValidationError:
                ModelState.AddModelError(
                    result.ErrorField ?? string.Empty,
                    result.ErrorMessage ?? "Validation failed.");
                return ValidationProblem(ModelState);

            case TenantMemberMutationFailureReason.UserNotFound:
            case TenantMemberMutationFailureReason.MemberNotFound:
                return NotFound(new ProblemDetails
                {
                    Status = StatusCodes.Status404NotFound,
                    Title = "Membership target not found.",
                    Detail = result.ErrorMessage
                });

            case TenantMemberMutationFailureReason.ForbiddenRoleOperation:
                return StatusCode(StatusCodes.Status403Forbidden, new ProblemDetails
                {
                    Status = StatusCodes.Status403Forbidden,
                    Title = "Role operation forbidden.",
                    Detail = result.ErrorMessage
                });

            case TenantMemberMutationFailureReason.DuplicateActiveMembership:
            case TenantMemberMutationFailureReason.OwnerProtected:
            case TenantMemberMutationFailureReason.LastOwnerProtected:
            case TenantMemberMutationFailureReason.ConcurrencyConflict:
                return Conflict(new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict,
                    Title = "Membership conflict.",
                    Detail = result.ErrorMessage
                });

            default:
                return BadRequest();
        }
    }
}

public sealed record AddTenantMemberRequest(
    [Required, EmailAddress] string Email,
    [Required] string Role);

public sealed record UpdateTenantMemberRoleRequest(
    [Required] string Role);
