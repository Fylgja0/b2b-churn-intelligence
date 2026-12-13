namespace ChurnIntelligence.Application.Abstractions.PredictionRuns;

public enum HistoricalCohortFailureReason
{
    None = 0,
    ActiveModelNotFound = 1,
    MultipleActiveModelsFound = 2,
    ActiveModelNotValidated = 3,
    HistoricalDemoDisabled = 4,
    DemoCandidateNotFound = 5,
    MultipleDemoCandidatesFound = 6
}

public sealed record HistoricalCohortFeatureRecord(
    Guid SubscriptionId,
    string Segment,
    string AcquisitionChannel,
    int AccountAgeDaysAtT0,
    int SubscriptionTenureDaysAtT0,
    int SubscriptionStartMonth,
    string PlanName);

public sealed record HistoricalCohortSummaryDto(
    string ModelVersion,
    string ArtifactSha256,
    DateOnly ObservationDate,
    DateOnly DatasetCutoffDate,
    int TotalSubscriptions,
    int EligibleSubscriptions,
    int ExcludedStartedAfterObservationDate,
    int ExcludedEndedOnOrBeforeObservationDate,
    int PreparedRecordCount,
    string ValidationStatus = "validated",
    string RunType = "historical_simulation",
    bool IsDemo = false);

public sealed record HistoricalCohortPreparationResult(
    bool Succeeded,
    HistoricalCohortFailureReason FailureReason,
    string? ErrorMessage,
    Guid? ModelVersionId,
    HistoricalCohortSummaryDto? Summary,
    IReadOnlyList<HistoricalCohortFeatureRecord> Records);

public interface IHistoricalCohortService
{
    Task<HistoricalCohortPreparationResult> PrepareHistoricalCohortAsync(
        CancellationToken cancellationToken = default);

    Task<HistoricalCohortPreparationResult> PrepareHistoricalDemoCohortAsync(
        CancellationToken cancellationToken = default);
}
