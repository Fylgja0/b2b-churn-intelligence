using ChurnIntelligence.Application.Abstractions.Common;

namespace ChurnIntelligence.Application.Abstractions.Interventions;

public sealed record InterventionRecommendationAccountSummaryDto(
    Guid Id,
    string ExternalAccountId,
    string? AccountName,
    string Segment,
    string? Region);

public sealed record InterventionRecommendationSubscriptionSummaryDto(
    Guid Id,
    string ExternalSubscriptionId,
    string PlanName,
    string Status,
    decimal MrrAmount,
    int? Seats,
    DateOnly SubscriptionStartDate,
    DateOnly? SubscriptionEndDate,
    InterventionRecommendationAccountSummaryDto Account);

public sealed record InterventionRecommendationPredictionSummaryDto(
    Guid Id,
    Guid PredictionRunId,
    decimal ChurnProbability,
    int RankPosition,
    InterventionRecommendationSubscriptionSummaryDto Subscription);

public sealed record InterventionRecommendationDto(
    Guid Id,
    Guid TenantId,
    Guid ChurnPredictionId,
    Guid? AssignedToUserId,
    string RecommendationType,
    string RuleCode,
    int PriorityRank,
    decimal? TopKCutoffPct,
    string Status,
    string? RuleContext,
    DateTimeOffset RecommendedAt,
    DateTimeOffset UpdatedAt,
    InterventionRecommendationPredictionSummaryDto Prediction,
    string MatchedRuleCode,
    string PriorityLevel,
    string RecommendationTitle,
    string RecommendationReason,
    string SuggestedAction);

public sealed record ListInterventionRecommendationsQuery(
    Guid PredictionRunId,
    int Page = 1,
    int PageSize = 20,
    string? Status = null);

public interface IInterventionRecommendationService
{
    Task<PagedResult<InterventionRecommendationDto>?> ListByRunAsync(
        ListInterventionRecommendationsQuery query,
        CancellationToken cancellationToken = default);

    Task<InterventionRecommendationDto?> GetByIdAsync(
        Guid predictionRunId,
        Guid recommendationId,
        CancellationToken cancellationToken = default);
}
