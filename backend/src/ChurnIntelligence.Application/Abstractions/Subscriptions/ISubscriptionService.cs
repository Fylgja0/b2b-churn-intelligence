using ChurnIntelligence.Application.Abstractions.Common;

namespace ChurnIntelligence.Application.Abstractions.Subscriptions;

public sealed record SubscriptionDto(
    Guid Id,
    Guid TenantId,
    Guid AccountId,
    string ExternalSubscriptionId,
    string PlanName,
    string Status,
    decimal MrrAmount,
    int? Seats,
    DateOnly SubscriptionStartDate,
    DateOnly? SubscriptionEndDate,
    string? Metadata,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ListSubscriptionsQuery(
    int Page = 1,
    int PageSize = 20,
    Guid? AccountId = null,
    string? Status = null);

public sealed record CreateSubscriptionCommand(
    Guid AccountId,
    string ExternalSubscriptionId,
    string PlanName,
    string Status,
    decimal MrrAmount,
    int? Seats,
    DateOnly SubscriptionStartDate,
    DateOnly? SubscriptionEndDate,
    string? Metadata);

public sealed record UpdateSubscriptionCommand(
    string ExternalSubscriptionId,
    string PlanName,
    string Status,
    decimal MrrAmount,
    int? Seats,
    DateOnly SubscriptionStartDate,
    DateOnly? SubscriptionEndDate,
    string? Metadata);

public enum SubscriptionMutationStatus
{
    Success,
    NotFound,
    AccountNotFound,
    DuplicateExternalId,
    ValidationError
}

public enum SubscriptionDeleteStatus
{
    Success,
    NotFound,
    ConflictInUse
}

public sealed record SubscriptionMutationResult(
    SubscriptionMutationStatus Status,
    SubscriptionDto? Subscription = null,
    string? ErrorField = null,
    string? ErrorMessage = null);

public interface ISubscriptionService
{
    Task<PagedResult<SubscriptionDto>> ListAsync(
        ListSubscriptionsQuery query,
        CancellationToken cancellationToken = default);

    Task<SubscriptionDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<SubscriptionMutationResult> CreateAsync(
        CreateSubscriptionCommand command,
        CancellationToken cancellationToken = default);

    Task<SubscriptionMutationResult> UpdateAsync(
        Guid id,
        UpdateSubscriptionCommand command,
        CancellationToken cancellationToken = default);

    Task<SubscriptionDeleteStatus> DeleteAsync(
        Guid id,
        CancellationToken cancellationToken = default);
}
