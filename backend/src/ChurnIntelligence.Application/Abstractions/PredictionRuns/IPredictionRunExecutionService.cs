namespace ChurnIntelligence.Application.Abstractions.PredictionRuns;

public sealed record ExecuteHistoricalSimulationCommand(Guid InitiatedByUserId);

public sealed record HistoricalSimulationExecutionResult(
    bool RunCreated,
    Guid? PredictionRunId,
    string? Status,
    int TotalScored,
    HistoricalCohortFailureReason PreparationFailureReason,
    string? ErrorMessage);

public interface IPredictionRunExecutionService
{
    Task<HistoricalSimulationExecutionResult> ExecuteHistoricalSimulationAsync(
        ExecuteHistoricalSimulationCommand command,
        CancellationToken cancellationToken = default);

    Task<HistoricalSimulationExecutionResult> ExecuteHistoricalDemoAsync(
        ExecuteHistoricalSimulationCommand command,
        CancellationToken cancellationToken = default);
}
