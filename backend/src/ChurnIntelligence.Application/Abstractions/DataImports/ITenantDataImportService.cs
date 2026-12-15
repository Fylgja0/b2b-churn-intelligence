using ChurnIntelligence.Application.Abstractions.HistoricalImport;

namespace ChurnIntelligence.Application.Abstractions.DataImports;

public sealed record TenantDataImportRequest(
    Stream PlansStream,
    Stream AccountsStream,
    Stream SubscriptionsStream,
    bool Apply = false);

public sealed record TenantDataImportReport(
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
    IReadOnlyList<SkippedRecordInfo> SkippedRecords);

public sealed class TenantDataImportValidationException(string message) : Exception(message);

public sealed class TenantDataImportConflictException(string message) : Exception(message);

public interface ITenantDataImportService
{
    Task<TenantDataImportReport> ExecuteAsync(
        TenantDataImportRequest request,
        CancellationToken cancellationToken = default);
}
