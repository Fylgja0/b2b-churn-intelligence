namespace ChurnIntelligence.Application.Abstractions.Tenancy;

public sealed record TenantMemberDto(
    Guid UserId,
    string Email,
    string UserName,
    string Role,
    string Status,
    DateTimeOffset JoinedAt,
    DateTimeOffset UpdatedAt);

public sealed record AddTenantMemberCommand(
    string Email,
    string Role);

public sealed record UpdateTenantMemberRoleCommand(
    Guid TargetUserId,
    string Role);

public sealed record RemoveTenantMemberCommand(
    Guid TargetUserId);

public enum TenantMemberMutationFailureReason
{
    None = 0,
    ValidationError = 1,
    UserNotFound = 2,
    MemberNotFound = 3,
    DuplicateActiveMembership = 4,
    ForbiddenRoleOperation = 5,
    OwnerProtected = 6,
    LastOwnerProtected = 7,
    ConcurrencyConflict = 8
}

public sealed record TenantMemberMutationResult(
    bool Succeeded,
    TenantMemberMutationFailureReason FailureReason,
    string? ErrorField = null,
    string? ErrorMessage = null,
    TenantMemberDto? Member = null);

public interface ITenantMemberService
{
    Task<IReadOnlyList<TenantMemberDto>> ListAsync(CancellationToken cancellationToken = default);

    Task<TenantMemberMutationResult> AddByEmailAsync(
        AddTenantMemberCommand command,
        CancellationToken cancellationToken = default);

    Task<TenantMemberMutationResult> UpdateRoleAsync(
        UpdateTenantMemberRoleCommand command,
        CancellationToken cancellationToken = default);

    Task<TenantMemberMutationResult> RemoveAsync(
        RemoveTenantMemberCommand command,
        CancellationToken cancellationToken = default);
}
