using ChurnIntelligence.Application.Abstractions.DataImports;
using ChurnIntelligence.Application.Abstractions.HistoricalImport;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Infrastructure.HistoricalImport;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace ChurnIntelligence.Infrastructure.DataImports;

public sealed class TenantDataImportService(
    AppDbContext dbContext,
    ITenantContext tenantContext,
    TimeProvider timeProvider) : ITenantDataImportService
{
    /// <summary>
    /// Maximum number of data rows allowed per uploaded CSV file to bound in-memory parsing.
    /// </summary>
    public const int MaxRowsPerFile = 50_000;
    private const int ExternalIdQueryChunkSize = 1_000;

    public async Task<TenantDataImportReport> ExecuteAsync(
        TenantDataImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var tenantId = tenantContext.TenantId;
        if (!tenantId.HasValue || tenantId.Value == Guid.Empty)
        {
            throw new InvalidOperationException("Active tenant context is required for tenant data import.");
        }

        LoadedHistoricalSources sources;
        try
        {
            sources = await HistoricalSourceLoader.LoadFromStreamsAsync(
                request.PlansStream,
                request.AccountsStream,
                request.SubscriptionsStream,
                MaxRowsPerFile,
                cancellationToken);
        }
        catch (HistoricalImportValidationException ex)
        {
            throw new TenantDataImportValidationException(ex.Message);
        }

        var existingAccounts = await LoadExistingAccountsAsync(
            sources.Accounts.Select(a => a.ExternalAccountId).ToList(),
            cancellationToken);

        var existingSubscriptions = await LoadExistingSubscriptionsAsync(
            sources.Subscriptions.Select(s => s.ExternalSubscriptionId).ToList(),
            cancellationToken);

        var now = timeProvider.GetUtcNow();

        var newAccounts = new List<Account>();
        var accountIdMap = new Dictionary<string, Guid>(existingAccounts, StringComparer.Ordinal);
        var existingAccountMatches = 0;

        foreach (var row in sources.Accounts)
        {
            if (accountIdMap.ContainsKey(row.ExternalAccountId))
            {
                existingAccountMatches++;
                continue;
            }

            var account = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId.Value,
                ExternalAccountId = row.ExternalAccountId,
                AccountName = null,
                Segment = row.Segment,
                AcquisitionChannel = row.AcquisitionChannel,
                Region = row.Region,
                AccountCreatedDate = row.AccountCreatedDate,
                Metadata = null,
                CreatedAt = now,
                UpdatedAt = now
            };

            newAccounts.Add(account);
            accountIdMap[row.ExternalAccountId] = account.Id;
        }

        var newSubscriptions = new List<Subscription>();
        var existingSubscriptionMatches = 0;

        foreach (var row in sources.Subscriptions)
        {
            if (!accountIdMap.TryGetValue(row.ExternalAccountId, out var resolvedAccountId))
            {
                throw new TenantDataImportValidationException(
                    $"Subscription '{row.ExternalSubscriptionId}' references unresolved account '{row.ExternalAccountId}'.");
            }

            if (existingSubscriptions.TryGetValue(row.ExternalSubscriptionId, out var existingAccountId))
            {
                if (existingAccountId != resolvedAccountId)
                {
                    throw new TenantDataImportValidationException(
                        $"Existing subscription '{row.ExternalSubscriptionId}' is linked to a different account than source account '{row.ExternalAccountId}'.");
                }

                existingSubscriptionMatches++;
                continue;
            }

            newSubscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId.Value,
                AccountId = resolvedAccountId,
                ExternalSubscriptionId = row.ExternalSubscriptionId,
                PlanName = row.PlanName,
                Status = row.Status,
                MrrAmount = row.MrrAmount,
                Seats = row.Seats,
                SubscriptionStartDate = row.SubscriptionStartDate,
                SubscriptionEndDate = row.SubscriptionEndDate,
                Metadata = null,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        if (!request.Apply)
        {
            return new TenantDataImportReport(
                TenantId: tenantId.Value,
                Applied: false,
                TotalPlanRows: sources.TotalPlanRows,
                TotalAccountRows: sources.TotalAccountRows,
                ImportableAccounts: sources.Accounts.Count,
                ExistingAccounts: existingAccountMatches,
                AccountsToCreate: newAccounts.Count,
                AccountsCreated: 0,
                TotalSubscriptionRows: sources.TotalSubscriptionRows,
                ImportableSubscriptions: sources.Subscriptions.Count,
                ExistingSubscriptions: existingSubscriptionMatches,
                SubscriptionsToCreate: newSubscriptions.Count,
                SubscriptionsCreated: 0,
                SkippedRecords: sources.SkippedRecords);
        }

        await PersistChangesAtomicallyAsync(newAccounts, newSubscriptions, cancellationToken);

        return new TenantDataImportReport(
            TenantId: tenantId.Value,
            Applied: true,
            TotalPlanRows: sources.TotalPlanRows,
            TotalAccountRows: sources.TotalAccountRows,
            ImportableAccounts: sources.Accounts.Count,
            ExistingAccounts: existingAccountMatches,
            AccountsToCreate: newAccounts.Count,
            AccountsCreated: newAccounts.Count,
            TotalSubscriptionRows: sources.TotalSubscriptionRows,
            ImportableSubscriptions: sources.Subscriptions.Count,
            ExistingSubscriptions: existingSubscriptionMatches,
            SubscriptionsToCreate: newSubscriptions.Count,
            SubscriptionsCreated: newSubscriptions.Count,
            SkippedRecords: sources.SkippedRecords);
    }

    private async Task PersistChangesAtomicallyAsync(
        List<Account> newAccounts,
        List<Subscription> newSubscriptions,
        CancellationToken cancellationToken)
    {
        if (newAccounts.Count == 0 && newSubscriptions.Count == 0)
        {
            return;
        }

        IDbContextTransaction? transaction = null;
        if (dbContext.Database.IsRelational())
        {
            transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        }

        try
        {
            if (newAccounts.Count > 0)
            {
                dbContext.Accounts.AddRange(newAccounts);
            }

            if (newSubscriptions.Count > 0)
            {
                dbContext.Subscriptions.AddRange(newSubscriptions);
            }

            await dbContext.SaveChangesAsync(cancellationToken);

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (DbUpdateException ex) when (PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            PostgresErrorCodes.UniqueViolation,
            "uq_accounts_tenant_external",
            "uq_subscriptions_tenant_external"))
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }

            throw new TenantDataImportConflictException(
                "One or more external account or subscription IDs already exist in the active tenant due to a concurrent import.");
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }

            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

    private async Task<Dictionary<string, Guid>> LoadExistingAccountsAsync(
        IReadOnlyCollection<string> externalAccountIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        if (externalAccountIds.Count == 0)
        {
            return result;
        }

        foreach (var chunk in externalAccountIds.Chunk(ExternalIdQueryChunkSize))
        {
            var matches = await dbContext.Accounts
                .AsNoTracking()
                .Where(a => chunk.Contains(a.ExternalAccountId))
                .Select(a => new { a.ExternalAccountId, a.Id })
                .ToListAsync(cancellationToken);

            foreach (var match in matches)
            {
                result[match.ExternalAccountId] = match.Id;
            }
        }

        return result;
    }

    private async Task<Dictionary<string, Guid>> LoadExistingSubscriptionsAsync(
        IReadOnlyCollection<string> externalSubscriptionIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        if (externalSubscriptionIds.Count == 0)
        {
            return result;
        }

        foreach (var chunk in externalSubscriptionIds.Chunk(ExternalIdQueryChunkSize))
        {
            var matches = await dbContext.Subscriptions
                .AsNoTracking()
                .Where(s => chunk.Contains(s.ExternalSubscriptionId))
                .Select(s => new { s.ExternalSubscriptionId, s.AccountId })
                .ToListAsync(cancellationToken);

            foreach (var match in matches)
            {
                result[match.ExternalSubscriptionId] = match.AccountId;
            }
        }

        return result;
    }
}
