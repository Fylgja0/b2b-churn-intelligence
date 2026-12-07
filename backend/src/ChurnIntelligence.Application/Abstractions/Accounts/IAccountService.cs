using ChurnIntelligence.Application.Abstractions.Common;

namespace ChurnIntelligence.Application.Abstractions.Accounts;

public sealed record AccountDto(
    Guid Id,
    Guid TenantId,
    string ExternalAccountId,
    string? AccountName,
    string Segment,
    string AcquisitionChannel,
    string? Region,
    DateOnly AccountCreatedDate,
    string? Metadata,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ListAccountsQuery(
    int Page = 1,
    int PageSize = 20,
    string? Segment = null,
    string? AcquisitionChannel = null);

public sealed record CreateAccountCommand(
    string ExternalAccountId,
    string? AccountName,
    string Segment,
    string AcquisitionChannel,
    string? Region,
    DateOnly AccountCreatedDate,
    string? Metadata);

public sealed record UpdateAccountCommand(
    string ExternalAccountId,
    string? AccountName,
    string Segment,
    string AcquisitionChannel,
    string? Region,
    DateOnly AccountCreatedDate,
    string? Metadata);

public enum AccountMutationStatus
{
    Success,
    NotFound,
    DuplicateExternalId,
    ValidationError
}

public enum AccountDeleteStatus
{
    Success,
    NotFound,
    ConflictHasSubscriptions
}

public sealed record AccountMutationResult(
    AccountMutationStatus Status,
    AccountDto? Account = null,
    string? ErrorField = null,
    string? ErrorMessage = null);

public interface IAccountService
{
    Task<PagedResult<AccountDto>> ListAsync(
        ListAccountsQuery query,
        CancellationToken cancellationToken = default);

    Task<AccountDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<AccountMutationResult> CreateAsync(
        CreateAccountCommand command,
        CancellationToken cancellationToken = default);

    Task<AccountMutationResult> UpdateAsync(
        Guid id,
        UpdateAccountCommand command,
        CancellationToken cancellationToken = default);

    Task<AccountDeleteStatus> DeleteAsync(
        Guid id,
        CancellationToken cancellationToken = default);
}
