using ChurnIntelligence.Application.Abstractions.Common;

namespace ChurnIntelligence.Application.Abstractions.PredictionRuns;

public sealed record PredictionRunModelVersionSummaryDto(
    string Version,
    string ModelName,
    string ConfigurationKey,
    string TargetName,
    string CalibrationMethod,
    string Scenario,
    string ValidationStatus,
    bool IsActive);

public sealed record PredictionRunDto(
    Guid Id,
    Guid TenantId,
    Guid ModelVersionId,
    PredictionRunModelVersionSummaryDto ModelVersion,
    string RunType,
    DateOnly ObservationDate,
    string Status,
    int TotalScored,
    string? ErrorMessage,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset CreatedAt);

public sealed record ListPredictionRunsQuery(
    int Page = 1,
    int PageSize = 20,
    string? Status = null,
    string? RunType = null,
    Guid? ModelVersionId = null);

public interface IPredictionRunService
{
    Task<PagedResult<PredictionRunDto>> ListAsync(
        ListPredictionRunsQuery query,
        CancellationToken cancellationToken = default);

    Task<PredictionRunDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);
}
