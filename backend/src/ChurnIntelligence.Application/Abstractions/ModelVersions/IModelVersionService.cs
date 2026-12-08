using ChurnIntelligence.Application.Abstractions.Common;

namespace ChurnIntelligence.Application.Abstractions.ModelVersions;

public sealed record ModelVersionDto(
    Guid Id,
    string Version,
    string ModelName,
    string ConfigurationKey,
    string TargetName,
    string CalibrationMethod,
    string Scenario,
    DateOnly ObservationDate,
    DateOnly DatasetCutoffDate,
    string ValidationStatus,
    bool IsActive,
    DateTimeOffset CreatedAt);

public sealed record ListModelVersionsQuery(
    int Page = 1,
    int PageSize = 20,
    string? ModelName = null,
    string? ConfigurationKey = null,
    bool? IsActive = null);

public interface IModelVersionService
{
    Task<PagedResult<ModelVersionDto>> ListAsync(
        ListModelVersionsQuery query,
        CancellationToken cancellationToken = default);

    Task<ModelVersionDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);
}
