namespace ChurnIntelligence.Application.Abstractions.PredictionOutcomes;

public sealed record PredictionOutcomeDto(
    Guid Id,
    Guid TenantId,
    Guid ChurnPredictionId,
    bool ObservedChurn,
    DateOnly? OutcomeDate,
    DateTimeOffset ObservedAt,
    string OutcomeSource,
    DateTimeOffset CreatedAt);

public sealed record CreatePredictionOutcomeCommand(
    Guid PredictionRunId,
    Guid ChurnPredictionId,
    bool ObservedChurn,
    DateOnly? OutcomeDate,
    string OutcomeSource);

public enum PredictionOutcomeCreationStatus
{
    Success,
    PredictionNotFound,
    AlreadyExists,
    ObservationWindowIncomplete,
    ValidationError,
    NonOperationalPredictionRun
}

public sealed record PredictionOutcomeCreationResult(
    PredictionOutcomeCreationStatus Status,
    PredictionOutcomeDto? Outcome = null,
    string? ErrorField = null,
    string? ErrorMessage = null);

public interface IPredictionOutcomeService
{
    Task<PredictionOutcomeDto?> GetByPredictionAsync(
        Guid predictionRunId,
        Guid predictionId,
        CancellationToken cancellationToken = default);

    Task<PredictionOutcomeCreationResult> CreateAsync(
        CreatePredictionOutcomeCommand command,
        CancellationToken cancellationToken = default);
}
