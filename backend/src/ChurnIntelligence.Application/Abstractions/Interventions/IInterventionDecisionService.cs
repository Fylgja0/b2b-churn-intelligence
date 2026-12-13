namespace ChurnIntelligence.Application.Abstractions.Interventions;

public sealed record GenerateTopKRecommendationsCommand(
    Guid PredictionRunId,
    int CapacityPct,
    Guid ActorUserId);

public enum GenerateTopKRecommendationsFailureReason
{
    None = 0,
    InvalidCapacity = 1,
    PredictionRunNotFound = 2,
    PredictionRunNotCompleted = 3,
    EmptyScoredRun = 4,
    DataIntegrityViolation = 5,
    ExistingRecommendationsMismatch = 6,
    NonOperationalPredictionRun = 7
}

public sealed record GenerateTopKRecommendationsResponseDto(
    Guid PredictionRunId,
    int CapacityPct,
    string RuleCode,
    int TotalScored,
    int SelectedCount,
    int CreatedCount,
    bool AlreadyGenerated,
    decimal CutoffProbability);

public sealed record GenerateTopKRecommendationsResult(
    bool Succeeded,
    GenerateTopKRecommendationsFailureReason FailureReason,
    string? ErrorMessage,
    GenerateTopKRecommendationsResponseDto? Response);

public sealed record UpdateRecommendationAssigneeCommand(
    Guid PredictionRunId,
    Guid RecommendationId,
    Guid? AssignedToUserId,
    Guid ActorUserId);

public sealed record UpdateRecommendationStatusCommand(
    Guid PredictionRunId,
    Guid RecommendationId,
    string Status,
    string? Notes,
    Guid ActorUserId);

public enum UpdateRecommendationFailureReason
{
    None = 0,
    NotFound = 1,
    InvalidInput = 2,
    InvalidAssignee = 3,
    TerminalStatus = 4,
    InvalidStatusTransition = 5,
    ConcurrencyConflict = 6,
    NonOperationalPredictionRun = 7
}

public sealed record UpdateRecommendationResult(
    bool Succeeded,
    UpdateRecommendationFailureReason FailureReason,
    string? ErrorMessage,
    Guid? RecommendationId);

public interface IInterventionDecisionService
{
    Task<GenerateTopKRecommendationsResult> GenerateTopKAsync(
        GenerateTopKRecommendationsCommand command,
        CancellationToken cancellationToken = default);

    Task<UpdateRecommendationResult> UpdateAssigneeAsync(
        UpdateRecommendationAssigneeCommand command,
        CancellationToken cancellationToken = default);

    Task<UpdateRecommendationResult> UpdateStatusAsync(
        UpdateRecommendationStatusCommand command,
        CancellationToken cancellationToken = default);
}
