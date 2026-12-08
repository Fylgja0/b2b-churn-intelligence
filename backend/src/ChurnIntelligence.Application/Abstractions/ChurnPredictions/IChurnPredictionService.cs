using ChurnIntelligence.Application.Abstractions.Common;

namespace ChurnIntelligence.Application.Abstractions.ChurnPredictions;

public sealed record ChurnPredictionAccountSummaryDto(
    Guid Id,
    string ExternalAccountId,
    string? AccountName,
    string Segment,
    string? Region);

public sealed record ChurnPredictionSubscriptionSummaryDto(
    Guid Id,
    string ExternalSubscriptionId,
    string PlanName,
    string Status,
    decimal MrrAmount,
    int? Seats,
    DateOnly SubscriptionStartDate,
    DateOnly? SubscriptionEndDate,
    ChurnPredictionAccountSummaryDto Account);

public sealed record ChurnPredictionDto(
    Guid Id,
    Guid TenantId,
    Guid PredictionRunId,
    Guid SubscriptionId,
    decimal ChurnProbability,
    int RankPosition,
    DateTimeOffset ScoredAt,
    DateTimeOffset CreatedAt,
    ChurnPredictionSubscriptionSummaryDto Subscription);

public sealed record ListChurnPredictionsQuery(
    Guid PredictionRunId,
    int Page = 1,
    int PageSize = 20);

public interface IChurnPredictionService
{
    Task<PagedResult<ChurnPredictionDto>?> ListByRunAsync(
        ListChurnPredictionsQuery query,
        CancellationToken cancellationToken = default);

    Task<ChurnPredictionDto?> GetByIdAsync(
        Guid predictionRunId,
        Guid predictionId,
        CancellationToken cancellationToken = default);
}
