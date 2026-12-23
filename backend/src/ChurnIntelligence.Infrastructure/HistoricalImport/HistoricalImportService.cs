using System.Text.Json;
using ChurnIntelligence.Application.Abstractions.HistoricalImport;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChurnIntelligence.Infrastructure.HistoricalImport;

public sealed class HistoricalImportService(
    AppDbContext dbContext,
    ITenantContextSetter tenantContextSetter,
    ITenantContext tenantContext,
    TimeProvider timeProvider) : IHistoricalImportService
{
    public async Task<HistoricalImportReport> ExecuteAsync(
        HistoricalImportRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.TenantId == Guid.Empty)
        {
            throw new HistoricalImportValidationException("TenantId must be a non-empty GUID.");
        }

        // 1. Validate all external sources (CSV files, model metadata, artifact) before touching the DB.
        var sources = await HistoricalSourceLoader.LoadAsync(request.SourceDirectory, cancellationToken);
        var model = await ModelMetadataLoader.LoadAsync(
            request.ModelMetadataPath,
            request.ArtifactPathOverride,
            cancellationToken);

        // 2. Establish scoped tenant context using existing tenancy abstractions.
        tenantContextSetter.SetTenant(request.TenantId, TenantRoles.Owner);
        if (tenantContext.TenantId != request.TenantId)
        {
            throw new InvalidOperationException("Failed to initialize active tenant context.");
        }

        // 3. Verify target tenant exists and is active (via global query filter on Tenant).
        var tenant = await dbContext.Tenants
            .AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

        if (tenant is null)
        {
            throw new HistoricalImportValidationException(
                $"Tenant '{request.TenantId}' does not exist.");
        }

        if (!string.Equals(tenant.Status, "active", StringComparison.Ordinal))
        {
            throw new HistoricalImportValidationException(
                $"Tenant '{request.TenantId}' is not active (status: '{tenant.Status}').");
        }

        // 4. Inspect existing tenant-scoped Accounts and Subscriptions (respecting global query filters).
        var existingAccounts = await dbContext.Accounts
            .AsNoTracking()
            .Select(a => new { a.Id, a.ExternalAccountId })
            .ToDictionaryAsync(a => a.ExternalAccountId, a => a.Id, StringComparer.Ordinal, cancellationToken);

        var existingSubscriptions = await dbContext.Subscriptions
            .AsNoTracking()
            .Select(s => new { s.Id, s.ExternalSubscriptionId, s.AccountId })
            .ToDictionaryAsync(s => s.ExternalSubscriptionId, s => s.AccountId, StringComparer.Ordinal, cancellationToken);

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
                TenantId = request.TenantId,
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
                throw new HistoricalImportValidationException(
                    $"Subscription '{row.ExternalSubscriptionId}' references unresolved account '{row.ExternalAccountId}'.");
            }

            if (existingSubscriptions.TryGetValue(row.ExternalSubscriptionId, out var existingAccountId))
            {
                if (existingAccountId != resolvedAccountId)
                {
                    throw new HistoricalImportValidationException(
                        $"Existing subscription '{row.ExternalSubscriptionId}' is linked to a different account than source account '{row.ExternalAccountId}'.");
                }

                existingSubscriptionMatches++;
                continue;
            }

            newSubscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = request.TenantId,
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

        // 5. Inspect global ModelVersion catalog.
        var existingModel = await dbContext.ModelVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(m => m.Version == model.Version, cancellationToken);

        ModelVersion? newModelVersion = null;
        ModelVersionImportStatus modelStatus;

        if (existingModel is not null)
        {
            EnsureModelVersionCompatible(existingModel, model);
            modelStatus = ModelVersionImportStatus.ReusedExisting;
        }
        else
        {
            newModelVersion = new ModelVersion
            {
                Id = Guid.CreateVersion7(),
                Version = model.Version,
                ModelName = model.ModelName,
                ConfigurationKey = model.ConfigurationKey,
                TargetName = model.TargetName,
                CalibrationMethod = model.CalibrationMethod,
                Scenario = model.Scenario,
                ArtifactLocation = model.ArtifactLocation,
                ArtifactSha256 = model.ArtifactSha256,
                ObservationDate = model.ObservationDate,
                DatasetCutoffDate = model.DatasetCutoffDate,
                ValidationStatus = model.ValidationStatus,
                IsActive = false,
                FeatureSchema = model.FeatureSchemaJson,
                ModelParameters = model.ModelParametersJson,
                CreatedAt = now
            };

            modelStatus = ModelVersionImportStatus.WillCreate;
        }

        // 6. Dry-run exits before any DB writes.
        if (!request.Apply)
        {
            return new HistoricalImportReport(
                TenantId: request.TenantId,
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
                SkippedRecords: sources.SkippedRecords,
                ModelVersion: new ModelVersionImportSummary(
                    model.Version,
                    model.ModelName,
                    model.ConfigurationKey,
                    model.ArtifactLocation,
                    model.ArtifactSha256,
                    modelStatus));
        }

        // 7. Apply atomically in a single database transaction.
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        if (newAccounts.Count > 0)
        {
            dbContext.Accounts.AddRange(newAccounts);
        }

        if (newSubscriptions.Count > 0)
        {
            dbContext.Subscriptions.AddRange(newSubscriptions);
        }

        if (newModelVersion is not null)
        {
            dbContext.ModelVersions.Add(newModelVersion);
            modelStatus = ModelVersionImportStatus.Created;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new HistoricalImportReport(
            TenantId: request.TenantId,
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
            SkippedRecords: sources.SkippedRecords,
            ModelVersion: new ModelVersionImportSummary(
                model.Version,
                model.ModelName,
                model.ConfigurationKey,
                model.ArtifactLocation,
                model.ArtifactSha256,
                modelStatus));
    }

    public async Task<ModelOnlyImportReport> RegisterModelOnlyAsync(
        ModelOnlyImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var model = await ModelMetadataLoader.LoadAsync(
            request.ModelMetadataPath,
            request.ArtifactPathOverride,
            cancellationToken);

        if (ChurnIntelligence.Domain.Modeling.ModelValidationStatuses.IsPromotionEligible(model.ValidationStatus))
        {
            throw new HistoricalImportValidationException(
                $"Model-only registration cannot register a '{model.ValidationStatus}' model version. Only inactive prototype/candidate models are permitted.");
        }

        var existingModel = await dbContext.ModelVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(m => m.Version == model.Version, cancellationToken);

        ModelVersion? newModelVersion = null;
        ModelVersionImportStatus modelStatus;

        if (existingModel is not null)
        {
            EnsureModelVersionCompatible(existingModel, model);
            modelStatus = ModelVersionImportStatus.ReusedExisting;
        }
        else
        {
            var now = timeProvider.GetUtcNow();
            newModelVersion = new ModelVersion
            {
                Id = Guid.CreateVersion7(),
                Version = model.Version,
                ModelName = model.ModelName,
                ConfigurationKey = model.ConfigurationKey,
                TargetName = model.TargetName,
                CalibrationMethod = model.CalibrationMethod,
                Scenario = model.Scenario,
                ArtifactLocation = model.ArtifactLocation,
                ArtifactSha256 = model.ArtifactSha256,
                ObservationDate = model.ObservationDate,
                DatasetCutoffDate = model.DatasetCutoffDate,
                ValidationStatus = model.ValidationStatus,
                IsActive = false,
                FeatureSchema = model.FeatureSchemaJson,
                ModelParameters = model.ModelParametersJson,
                CreatedAt = now
            };

            modelStatus = ModelVersionImportStatus.WillCreate;
        }

        if (!request.Apply)
        {
            return new ModelOnlyImportReport(
                Applied: false,
                ModelVersion: new ModelVersionImportSummary(
                    model.Version,
                    model.ModelName,
                    model.ConfigurationKey,
                    model.ArtifactLocation,
                    model.ArtifactSha256,
                    modelStatus));
        }

        if (newModelVersion is not null)
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            dbContext.ModelVersions.Add(newModelVersion);
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            modelStatus = ModelVersionImportStatus.Created;
        }

        return new ModelOnlyImportReport(
            Applied: true,
            ModelVersion: new ModelVersionImportSummary(
                model.Version,
                model.ModelName,
                model.ConfigurationKey,
                model.ArtifactLocation,
                model.ArtifactSha256,
                modelStatus));
    }

    private static void EnsureModelVersionCompatible(ModelVersion existing, LoadedModelMetadata incoming)
    {
        if (!string.Equals(existing.ArtifactSha256, incoming.ArtifactSha256, StringComparison.Ordinal))
        {
            throw new HistoricalImportValidationException(
                $"Existing ModelVersion '{existing.Version}' has a different ArtifactSha256 than the incoming artifact.");
        }

        var existingLocation = existing.ArtifactLocation.Replace('\\', '/');
        var incomingLocation = incoming.ArtifactLocation.Replace('\\', '/');

        if (!string.Equals(existingLocation, incomingLocation, StringComparison.Ordinal))
        {
            throw new HistoricalImportValidationException(
                $"Existing ModelVersion '{existing.Version}' has a different ArtifactLocation ('{existing.ArtifactLocation}') than incoming metadata ('{incoming.ArtifactLocation}').");
        }

        if (!string.Equals(existing.ModelName, incoming.ModelName, StringComparison.Ordinal) ||
            !string.Equals(existing.ConfigurationKey, incoming.ConfigurationKey, StringComparison.Ordinal) ||
            !string.Equals(existing.TargetName, incoming.TargetName, StringComparison.Ordinal) ||
            !string.Equals(existing.CalibrationMethod, incoming.CalibrationMethod, StringComparison.Ordinal) ||
            !string.Equals(existing.Scenario, incoming.Scenario, StringComparison.Ordinal) ||
            existing.ObservationDate != incoming.ObservationDate ||
            existing.DatasetCutoffDate != incoming.DatasetCutoffDate ||
            !string.Equals(existing.ValidationStatus, incoming.ValidationStatus, StringComparison.Ordinal))
        {
            throw new HistoricalImportValidationException(
                $"Existing ModelVersion '{existing.Version}' has conflicting metadata and cannot be overwritten.");
        }

        if (!AreJsonSemanticallyEqual(existing.FeatureSchema, incoming.FeatureSchemaJson))
        {
            throw new HistoricalImportValidationException(
                $"Existing ModelVersion '{existing.Version}' has a conflicting FeatureSchema and cannot be overwritten.");
        }

        if (!AreJsonSemanticallyEqual(existing.ModelParameters, incoming.ModelParametersJson))
        {
            throw new HistoricalImportValidationException(
                $"Existing ModelVersion '{existing.Version}' has conflicting ModelParameters and cannot be overwritten.");
        }
    }

    private static bool AreJsonSemanticallyEqual(string jsonA, string jsonB)
    {
        try
        {
            using var docA = JsonDocument.Parse(jsonA);
            using var docB = JsonDocument.Parse(jsonB);
            return AreJsonElementsEqual(docA.RootElement, docB.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool AreJsonElementsEqual(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind)
        {
            return false;
        }

        switch (a.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var propsA = a.EnumerateObject().ToList();
                var propsB = b.EnumerateObject().ToList();
                if (propsA.Count != propsB.Count)
                {
                    return false;
                }

                foreach (var propA in propsA)
                {
                    if (!b.TryGetProperty(propA.Name, out var valueB) ||
                        !AreJsonElementsEqual(propA.Value, valueB))
                    {
                        return false;
                    }
                }

                return true;
            }

            case JsonValueKind.Array:
            {
                var len = a.GetArrayLength();
                if (len != b.GetArrayLength())
                {
                    return false;
                }

                for (var i = 0; i < len; i++)
                {
                    if (!AreJsonElementsEqual(a[i], b[i]))
                    {
                        return false;
                    }
                }

                return true;
            }

            case JsonValueKind.String:
                return string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal);

            case JsonValueKind.Number:
                if (a.TryGetDecimal(out var decA) && b.TryGetDecimal(out var decB))
                {
                    return decA == decB;
                }

                return a.GetDouble().Equals(b.GetDouble());

            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
                return true;

            default:
                return string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal);
        }
    }
}
