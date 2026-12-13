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

public static class ChurnPredictionSortFields
{
    public const string Rank = "rank";
    public const string ChurnProbability = "churnProbability";
    public const string Mrr = "mrr";
    public const string ScoredAt = "scoredAt";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        Rank,
        ChurnProbability,
        Mrr,
        ScoredAt
    };
}

public static class ChurnPredictionSortDirections
{
    public const string Asc = "asc";
    public const string Desc = "desc";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        Asc,
        Desc
    };
}

public sealed record ListChurnPredictionsQuery(
    Guid PredictionRunId,
    int Page = 1,
    int PageSize = 20,
    string? Search = null,
    decimal? MinProbability = null,
    decimal? MaxProbability = null,
    string? SortBy = null,
    string? SortDirection = null);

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
