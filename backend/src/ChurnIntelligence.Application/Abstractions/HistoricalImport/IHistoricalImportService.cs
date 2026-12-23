namespace ChurnIntelligence.Application.Abstractions.HistoricalImport;

public sealed record HistoricalImportRequest(
    Guid TenantId,
    string SourceDirectory,
    string ModelMetadataPath,
    string? ArtifactPathOverride = null,
    bool Apply = false);

public sealed record SkippedRecordInfo(
    string EntityType,
    string ExternalId,
    string Reason);

public enum ModelVersionImportStatus
{
    WillCreate,
    Created,
    ReusedExisting
}

public sealed record ModelVersionImportSummary(
    string Version,
    string ModelName,
    string ConfigurationKey,
    string ArtifactLocation,
    string ArtifactSha256,
    ModelVersionImportStatus Status);

public sealed record HistoricalImportReport(
    Guid TenantId,
    bool Applied,
    int TotalPlanRows,
    int TotalAccountRows,
    int ImportableAccounts,
    int ExistingAccounts,
    int AccountsToCreate,
    int AccountsCreated,
    int TotalSubscriptionRows,
    int ImportableSubscriptions,
    int ExistingSubscriptions,
    int SubscriptionsToCreate,
    int SubscriptionsCreated,
    IReadOnlyList<SkippedRecordInfo> SkippedRecords,
    ModelVersionImportSummary ModelVersion);

public sealed record ModelOnlyImportRequest(
    string ModelMetadataPath,
    string? ArtifactPathOverride = null,
    bool Apply = false);

public sealed record ModelOnlyImportReport(
    bool Applied,
    ModelVersionImportSummary ModelVersion);

public sealed class HistoricalImportValidationException(string message) : Exception(message);

public interface IHistoricalImportService
{
    Task<HistoricalImportReport> ExecuteAsync(
        HistoricalImportRequest request,
        CancellationToken cancellationToken = default);

    Task<ModelOnlyImportReport> RegisterModelOnlyAsync(
        ModelOnlyImportRequest request,
        CancellationToken cancellationToken = default);
}
