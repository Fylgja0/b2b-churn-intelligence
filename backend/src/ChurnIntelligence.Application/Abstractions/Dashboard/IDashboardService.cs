namespace ChurnIntelligence.Application.Abstractions.Dashboard;

public sealed record DashboardRecentRunDto(
    Guid Id,
    string RunType,
    DateOnly ObservationDate,
    string Status,
    int TotalScored,
    string ModelVersion,
    string ModelName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt);

public sealed record DashboardOpenInterventionDto(
    Guid Id,
    Guid PredictionRunId,
    Guid AccountId,
    string AccountDisplayName,
    string Segment,
    string RecommendationType,
    string RuleCode,
    int PriorityRank,
    string Status,
    DateTimeOffset RecommendedAt);

public sealed record DashboardSummaryDto(
    Guid TenantId,
    int TotalAccounts,
    int ActiveSubscriptions,
    int TotalPredictionRuns,
    int CompletedPredictionRuns,
    int OpenInterventions,
    IReadOnlyList<DashboardRecentRunDto> RecentPredictionRuns,
    IReadOnlyList<DashboardOpenInterventionDto> RecentOpenInterventions);

public interface IDashboardService
{
    Task<DashboardSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default);
}
