namespace ChurnIntelligence.Application.Abstractions.Interventions;

public enum DemoRecommendationPreviewFailureReason
{
    InvalidCapacity,
    PredictionRunNotFound,
    NotHistoricalDemoRun,
    PredictionRunNotCompleted,
    EmptyScoredRun,
    DataIntegrityViolation
}

public sealed record DemoRecommendationPreviewItemDto(
    int PriorityRank,
    Guid ChurnPredictionId,
    Guid SubscriptionId,
    string ExternalSubscriptionId,
    Guid AccountId,
    string ExternalAccountId,
    string? AccountName,
    string? AccountSegment,
    string? AccountRegion,
    string PlanName,
    decimal MrrAmount,
    int? Seats,
    decimal ChurnProbability,
    string RecommendationType,
    string RuleCode,
    bool IsReadOnlyPreview,
    string MatchedRuleCode,
    string PriorityLevel,
    string RecommendationTitle,
    string RecommendationReason,
    string SuggestedAction);

public sealed record DemoRecommendationPreviewDto(
    Guid PredictionRunId,
    bool IsPreviewOnly,
    bool IsDemo,
    string RunType,
    string ModelVersion,
    DateOnly ObservationDate,
    DateOnly DatasetCutoffDate,
    string ValidationStatus,
    string PolicyName,
    string PolicyVersion,
    string RuleCode,
    int CapacityPct,
    int TotalScored,
    int SelectedCount,
    decimal CutoffProbability,
    string RecommendationType,
    IReadOnlyList<DemoRecommendationPreviewItemDto> Items);

public sealed record DemoRecommendationPreviewResult(
    bool Succeeded,
    DemoRecommendationPreviewFailureReason? FailureReason,
    string? ErrorMessage,
    DemoRecommendationPreviewDto? Response);

public interface IDemoInterventionPreviewService
{
    Task<DemoRecommendationPreviewResult> PreviewTopKAsync(
        Guid predictionRunId,
        int capacityPct,
        CancellationToken cancellationToken = default);
}
