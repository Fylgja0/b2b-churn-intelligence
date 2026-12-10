using System.Security.Cryptography;
using ChurnIntelligence.Application.Abstractions.HistoricalImport;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.HistoricalImport;
using ChurnIntelligence.Infrastructure.HistoricalImport;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class HistoricalImportPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
{
    private PostgreSqlTestDatabase _testDb = null!;
    private string? _tempArtifactDir;

    private static string RepoRoot => CliArguments.FindRepositoryRoot(AppContext.BaseDirectory);
    private static string SourceDir => Path.Combine(RepoRoot, CliArguments.DefaultRelativeSourceDir);
    private static string MetadataPath => Path.Combine(RepoRoot, CliArguments.DefaultRelativeMetadataPath);

    public async Task InitializeAsync()
    {
        _testDb = await PostgreSqlTestDatabase.CreateAsync(fixture);
    }

    public async Task DisposeAsync()
    {
        await _testDb.DisposeAsync();
        if (_tempArtifactDir is not null && Directory.Exists(_tempArtifactDir))
        {
            Directory.Delete(_tempArtifactDir, recursive: true);
        }
    }

    private string? ResolveArtifactOverrideIfLocalMissing(out string expectedSha256)
    {
        var defaultArtifact = Path.Combine(
            RepoRoot,
            "ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib");

        if (File.Exists(defaultArtifact))
        {
            expectedSha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(defaultArtifact)));
            return null;
        }

        _tempArtifactDir = Path.Combine(Path.GetTempPath(), $"churn-artifact-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempArtifactDir);
        var tempFile = Path.Combine(_tempArtifactDir, Path.GetFileName(defaultArtifact));
        var bytes = "test-joblib-artifact-bytes"u8.ToArray();
        File.WriteAllBytes(tempFile, bytes);
        expectedSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return tempFile;
    }

    private static TenantContext CreateContext(Guid tenantId, string role = TenantRoles.Owner)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, role);
        return ctx;
    }

    [Fact]
    public async Task HistoricalImport_DryRun_Apply_Idempotency_AndMultiTenantIsolation_ShouldWorkOnPostgreSql()
    {
        var artifactOverride = ResolveArtifactOverrideIfLocalMissing(out var expectedSha);

        Guid tenantAId;
        Guid tenantBId;
        await using (var setupDb = _testDb.CreateDbContext())
        {
            var userA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-a@acme.io");
            var userB = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-b@beta.io");
            tenantAId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userA.Id, "Tenant A", "tenant-a")).TenantId;
            tenantBId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userB.Id, "Tenant B", "tenant-b")).TenantId;
        }

        // 1. Dry-run for Tenant A -> zero DB writes
        await using (var dryRunDb = _testDb.CreateDbContext(new TenantContext()))
        {
            var dryCtx = new TenantContext();
            await using var db = _testDb.CreateDbContext(dryCtx);
            var service = new HistoricalImportService(db, dryCtx, dryCtx, TimeProvider.System);

            var dryReport = await service.ExecuteAsync(new HistoricalImportRequest(
                tenantAId,
                SourceDir,
                MetadataPath,
                artifactOverride,
                Apply: false));

            Assert.False(dryReport.Applied);
            Assert.Equal(2000, dryReport.TotalAccountRows);
            Assert.Equal(1999, dryReport.ImportableAccounts);
            Assert.Equal(1999, dryReport.AccountsToCreate);
            Assert.Equal(0, dryReport.AccountsCreated);
            Assert.Equal(2000, dryReport.TotalSubscriptionRows);
            Assert.Equal(1999, dryReport.ImportableSubscriptions);
            Assert.Equal(1999, dryReport.SubscriptionsToCreate);
            Assert.Equal(0, dryReport.SubscriptionsCreated);
            Assert.Equal(2, dryReport.SkippedRecords.Count);
            Assert.Equal(ModelVersionImportStatus.WillCreate, dryReport.ModelVersion.Status);
            Assert.Equal(expectedSha, dryReport.ModelVersion.ArtifactSha256);
        }

        await using (var verifyDryDb = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            Assert.Equal(0, await verifyDryDb.Accounts.CountAsync());
            Assert.Equal(0, await verifyDryDb.Subscriptions.CountAsync());
            Assert.Equal(0, await verifyDryDb.ModelVersions.CountAsync());
        }

        // 2. Apply for Tenant A
        {
            var ctxA = new TenantContext();
            await using var dbA = _testDb.CreateDbContext(ctxA);
            var serviceA = new HistoricalImportService(dbA, ctxA, ctxA, TimeProvider.System);

            var applyReport = await serviceA.ExecuteAsync(new HistoricalImportRequest(
                tenantAId,
                SourceDir,
                MetadataPath,
                artifactOverride,
                Apply: true));

            Assert.True(applyReport.Applied);
            Assert.Equal(1999, applyReport.AccountsCreated);
            Assert.Equal(1999, applyReport.SubscriptionsCreated);
            Assert.Equal(ModelVersionImportStatus.Created, applyReport.ModelVersion.Status);
            Assert.Equal(expectedSha, applyReport.ModelVersion.ArtifactSha256);
        }

        // Verify persisted FK mapping, AccountCreatedDate, PlanName, and ModelVersion SHA-256
        await using (var checkDbA = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            Assert.Equal(1999, await checkDbA.Accounts.CountAsync());
            Assert.Equal(1999, await checkDbA.Subscriptions.CountAsync());

            var acc1 = await checkDbA.Accounts.SingleAsync(a => a.ExternalAccountId == "A000001");
            Assert.Equal(new DateOnly(2024, 5, 24), acc1.AccountCreatedDate);
            Assert.Equal("LATAM", acc1.Region);
            Assert.Equal("SMB", acc1.Segment);
            Assert.Equal("organic", acc1.AcquisitionChannel);
            Assert.Null(acc1.AccountName);

            var sub1 = await checkDbA.Subscriptions.SingleAsync(s => s.ExternalSubscriptionId == "S000001");
            Assert.Equal(acc1.Id, sub1.AccountId);
            Assert.Equal("Growth", sub1.PlanName);
            Assert.Equal("active", sub1.Status);
            Assert.Equal(13, sub1.Seats);
            Assert.Equal(199.00m, sub1.MrrAmount);
            Assert.Equal(new DateOnly(2024, 6, 11), sub1.SubscriptionStartDate);
            Assert.Null(sub1.SubscriptionEndDate);

            var mv = await checkDbA.ModelVersions.SingleAsync(m => m.Version == "1.0.0-prototype");
            Assert.Equal(expectedSha, mv.ArtifactSha256);
            Assert.False(mv.IsActive);
            Assert.Equal("gradient_boosting", mv.ModelName);
        }

        // 3. Re-run Apply for Tenant A -> idempotent (0 new rows, ModelVersion reused)
        {
            var ctxA2 = new TenantContext();
            await using var dbA2 = _testDb.CreateDbContext(ctxA2);
            var serviceA2 = new HistoricalImportService(dbA2, ctxA2, ctxA2, TimeProvider.System);

            var secondReport = await serviceA2.ExecuteAsync(new HistoricalImportRequest(
                tenantAId,
                SourceDir,
                MetadataPath,
                artifactOverride,
                Apply: true));

            Assert.Equal(1999, secondReport.ExistingAccounts);
            Assert.Equal(0, secondReport.AccountsCreated);
            Assert.Equal(1999, secondReport.ExistingSubscriptions);
            Assert.Equal(0, secondReport.SubscriptionsCreated);
            Assert.Equal(ModelVersionImportStatus.ReusedExisting, secondReport.ModelVersion.Status);
        }

        // 4. Tenant B isolation: Tenant B initially sees 0 accounts/subscriptions, then imports its own 1999 & reuses global ModelVersion
        await using (var checkDbB0 = _testDb.CreateDbContext(CreateContext(tenantBId)))
        {
            Assert.Equal(0, await checkDbB0.Accounts.CountAsync());
            Assert.Equal(0, await checkDbB0.Subscriptions.CountAsync());
        }

        {
            var ctxB = new TenantContext();
            await using var dbB = _testDb.CreateDbContext(ctxB);
            var serviceB = new HistoricalImportService(dbB, ctxB, ctxB, TimeProvider.System);

            var reportB = await serviceB.ExecuteAsync(new HistoricalImportRequest(
                tenantBId,
                SourceDir,
                MetadataPath,
                artifactOverride,
                Apply: true));

            Assert.Equal(1999, reportB.AccountsCreated);
            Assert.Equal(1999, reportB.SubscriptionsCreated);
            Assert.Equal(ModelVersionImportStatus.ReusedExisting, reportB.ModelVersion.Status);
        }

        await using (var checkDbB = _testDb.CreateDbContext(CreateContext(tenantBId)))
        {
            Assert.Equal(1999, await checkDbB.Accounts.CountAsync());
            Assert.Equal(1999, await checkDbB.Subscriptions.CountAsync());
            Assert.Equal(1, await checkDbB.ModelVersions.CountAsync());
        }
    }

    [Fact]
    public async Task HistoricalImport_ShouldRejectMissingOrInactiveTenant()
    {
        var artifactOverride = ResolveArtifactOverrideIfLocalMissing(out _);

        // Missing tenant
        {
            var ctx = new TenantContext();
            await using var db = _testDb.CreateDbContext(ctx);
            var service = new HistoricalImportService(db, ctx, ctx, TimeProvider.System);

            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                service.ExecuteAsync(new HistoricalImportRequest(
                    Guid.CreateVersion7(),
                    SourceDir,
                    MetadataPath,
                    artifactOverride,
                    Apply: false)));
        }

        // Suspended tenant
        Guid suspendedTenantId;
        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner@suspended.io");
            suspendedTenantId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Suspended", "suspended")).TenantId;
        }

        await using (var updateDb = _testDb.CreateDbContext(CreateContext(suspendedTenantId)))
        {
            var tenant = await updateDb.Tenants.SingleAsync(t => t.Id == suspendedTenantId);
            tenant.Status = "suspended";
            await updateDb.SaveChangesAsync();
        }

        {
            var ctx = new TenantContext();
            await using var db = _testDb.CreateDbContext(ctx);
            var service = new HistoricalImportService(db, ctx, ctx, TimeProvider.System);

            var ex = await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                service.ExecuteAsync(new HistoricalImportRequest(
                    suspendedTenantId,
                    SourceDir,
                    MetadataPath,
                    artifactOverride,
                    Apply: false)));
            Assert.Contains("not active", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task HistoricalImport_ShouldRejectBeforeWriting_WhenModelVersionMetadataConflicts()
    {
        var artifactOverride = ResolveArtifactOverrideIfLocalMissing(out var expectedSha);
        var loadedModel = await ModelMetadataLoader.LoadAsync(MetadataPath, artifactOverride);

        Guid tenantId;
        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner@mv-conflict.io");
            tenantId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Conflict", "conflict")).TenantId;

            // 1. Seed existing ModelVersion with same version & SHA-256, but different ModelParameters
            setupDb.ModelVersions.Add(new ModelVersion
            {
                Id = Guid.CreateVersion7(),
                Version = loadedModel.Version,
                ModelName = loadedModel.ModelName,
                ConfigurationKey = loadedModel.ConfigurationKey,
                TargetName = loadedModel.TargetName,
                CalibrationMethod = loadedModel.CalibrationMethod,
                Scenario = loadedModel.Scenario,
                ArtifactLocation = loadedModel.ArtifactLocation,
                ArtifactSha256 = expectedSha,
                ObservationDate = loadedModel.ObservationDate,
                DatasetCutoffDate = loadedModel.DatasetCutoffDate,
                ValidationStatus = loadedModel.ValidationStatus,
                IsActive = true,
                FeatureSchema = loadedModel.FeatureSchemaJson,
                ModelParameters = "{\"n_estimators\":250,\"learning_rate\":0.05}",
                CreatedAt = DateTimeOffset.UtcNow
            });
            await setupDb.SaveChangesAsync();
        }

        // Different ModelParameters -> rejected, 0 Accounts/Subscriptions created
        {
            var ctx = new TenantContext();
            await using var db = _testDb.CreateDbContext(ctx);
            var service = new HistoricalImportService(db, ctx, ctx, TimeProvider.System);

            var ex = await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                service.ExecuteAsync(new HistoricalImportRequest(
                    tenantId, SourceDir, MetadataPath, artifactOverride, Apply: true)));
            Assert.Contains("ModelParameters", ex.Message, StringComparison.Ordinal);
        }

        await using (var verify1 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            Assert.Equal(0, await verify1.Accounts.CountAsync());
            Assert.Equal(0, await verify1.Subscriptions.CountAsync());
        }

        // 2. Update existing ModelVersion to have valid ModelParameters, but different FeatureSchema (swapped array order)
        await using (var updateDb = _testDb.CreateDbContext())
        {
            var mv = await updateDb.ModelVersions.SingleAsync(m => m.Version == loadedModel.Version);
            mv.ModelParameters = loadedModel.ModelParametersJson;
            mv.FeatureSchema = """
                {
                  "selected_features": ["acquisition_channel", "segment", "account_age_days_at_t0", "subscription_tenure_days_at_t0", "subscription_start_month", "plan_name"],
                  "categorical_features": ["segment", "acquisition_channel", "plan_name"],
                  "numeric_features": ["account_age_days_at_t0", "subscription_tenure_days_at_t0", "subscription_start_month"],
                  "feature_types": {
                    "segment": "categorical",
                    "acquisition_channel": "categorical",
                    "account_age_days_at_t0": "numeric",
                    "subscription_tenure_days_at_t0": "numeric",
                    "subscription_start_month": "numeric",
                    "plan_name": "categorical"
                  }
                }
                """;
            await updateDb.SaveChangesAsync();
        }

        {
            var ctx = new TenantContext();
            await using var db = _testDb.CreateDbContext(ctx);
            var service = new HistoricalImportService(db, ctx, ctx, TimeProvider.System);

            var ex = await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                service.ExecuteAsync(new HistoricalImportRequest(
                    tenantId, SourceDir, MetadataPath, artifactOverride, Apply: true)));
            Assert.Contains("FeatureSchema", ex.Message, StringComparison.Ordinal);
        }

        await using (var verify2 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            Assert.Equal(0, await verify2.Accounts.CountAsync());
            Assert.Equal(0, await verify2.Subscriptions.CountAsync());
        }

        // 3. Update existing ModelVersion to have semantically identical JSON with different property order and whitespace -> reused!
        await using (var updateDb2 = _testDb.CreateDbContext())
        {
            var mv = await updateDb2.ModelVersions.SingleAsync(m => m.Version == loadedModel.Version);
            mv.ModelParameters = """
                {
                    "random_state": 42,
                    "min_samples_leaf": 1,
                    "max_depth": 3,
                    "learning_rate": 0.10,
                    "n_estimators": 100
                }
                """;
            mv.FeatureSchema = """
                {
                  "feature_types": {
                    "plan_name": "categorical",
                    "subscription_start_month": "numeric",
                    "subscription_tenure_days_at_t0": "numeric",
                    "account_age_days_at_t0": "numeric",
                    "acquisition_channel": "categorical",
                    "segment": "categorical"
                  },
                  "numeric_features": ["account_age_days_at_t0", "subscription_tenure_days_at_t0", "subscription_start_month"],
                  "categorical_features": ["segment", "acquisition_channel", "plan_name"],
                  "selected_features": ["segment", "acquisition_channel", "account_age_days_at_t0", "subscription_tenure_days_at_t0", "subscription_start_month", "plan_name"]
                }
                """;
            await updateDb2.SaveChangesAsync();
        }

        {
            var ctx = new TenantContext();
            await using var db = _testDb.CreateDbContext(ctx);
            var service = new HistoricalImportService(db, ctx, ctx, TimeProvider.System);

            var report = await service.ExecuteAsync(new HistoricalImportRequest(
                tenantId, SourceDir, MetadataPath, artifactOverride, Apply: true));

            Assert.Equal(ModelVersionImportStatus.ReusedExisting, report.ModelVersion.Status);
            Assert.Equal(1999, report.AccountsCreated);
            Assert.Equal(1999, report.SubscriptionsCreated);
        }
    }

    [Fact]
    public async Task HistoricalImport_ShouldRollbackTransactionAtomically_WhenDatabaseWriteFailsMidTransaction()
    {
        var artifactOverride = ResolveArtifactOverrideIfLocalMissing(out _);

        Guid tenantId;
        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner@tx-rollback.io");
            tenantId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "TxRollback", "tx-rollback")).TenantId;

            // Install a test-only BEFORE INSERT trigger on subscriptions that fires on S002000
            // AFTER accounts, model_versions, and earlier subscriptions have already been written
            // inside the open transaction.
            await setupDb.Database.ExecuteSqlRawAsync("""
                CREATE OR REPLACE FUNCTION test_fail_subscription_insert()
                RETURNS trigger AS $$
                DECLARE
                    inserted_accounts integer;
                    inserted_models integer;
                BEGIN
                    IF NEW.external_subscription_id = 'S002000' THEN
                        SELECT count(*) INTO inserted_accounts FROM accounts;
                        SELECT count(*) INTO inserted_models FROM model_versions;
                        IF inserted_accounts > 0 AND inserted_models > 0 THEN
                            RAISE EXCEPTION 'Simulated mid-transaction failure after % accounts and % model_versions were written',
                                inserted_accounts, inserted_models;
                        END IF;
                        RAISE EXCEPTION 'Expected accounts and model_versions to be written prior to trigger failure';
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;

                CREATE TRIGGER trg_test_fail_subscription_insert
                BEFORE INSERT ON subscriptions
                FOR EACH ROW
                EXECUTE FUNCTION test_fail_subscription_insert();
                """);
        }

        try
        {
            var ctx = new TenantContext();
            await using var db = _testDb.CreateDbContext(ctx);
            var service = new HistoricalImportService(db, ctx, ctx, TimeProvider.System);

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() =>
                service.ExecuteAsync(new HistoricalImportRequest(
                    tenantId, SourceDir, MetadataPath, artifactOverride, Apply: true)));

            Assert.Contains("Simulated mid-transaction failure after 1999 accounts and 1 model_versions were written",
                ex.InnerException?.Message ?? ex.Message,
                StringComparison.Ordinal);
        }
        finally
        {
            await using var cleanupDb = _testDb.CreateDbContext();
            await cleanupDb.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS trg_test_fail_subscription_insert ON subscriptions;
                DROP FUNCTION IF EXISTS test_fail_subscription_insert();
                """);
        }

        // Verify the entire transaction rolled back: 0 accounts, 0 subscriptions, 0 model_versions
        await using (var verifyDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            Assert.Equal(0, await verifyDb.Accounts.CountAsync());
            Assert.Equal(0, await verifyDb.Subscriptions.CountAsync());
            Assert.Equal(0, await verifyDb.ModelVersions.CountAsync());
        }
    }

    [Fact]
    public async Task HistoricalImport_ShouldStoreNewModelInactive_AndPreserveExistingActiveModel_WhenAnotherModelIsAlreadyActive()
    {
        var artifactOverride = ResolveArtifactOverrideIfLocalMissing(out _);

        Guid tenantId;
        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner@existing-active.io");
            tenantId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Existing Active", "existing-active")).TenantId;
            await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, "0.9.0-active");
        }

        {
            var ctx = new TenantContext();
            await using var db = _testDb.CreateDbContext(ctx);
            var service = new HistoricalImportService(db, ctx, ctx, TimeProvider.System);

            var report = await service.ExecuteAsync(new HistoricalImportRequest(
                tenantId,
                SourceDir,
                MetadataPath,
                artifactOverride,
                Apply: true));

            Assert.True(report.Applied);
            Assert.Equal(ModelVersionImportStatus.Created, report.ModelVersion.Status);
            Assert.Equal("1.0.0-prototype", report.ModelVersion.Version);
        }

        await using (var verifyDb = _testDb.CreateDbContext())
        {
            var existingActive = await verifyDb.ModelVersions.SingleAsync(m => m.Version == "0.9.0-active");
            var newlyImported = await verifyDb.ModelVersions.SingleAsync(m => m.Version == "1.0.0-prototype");

            Assert.True(existingActive.IsActive);
            Assert.False(newlyImported.IsActive);
        }
    }

    [Fact]
    public async Task HistoricalImport_ReusedExisting_ShouldPreserveActivationState()
    {
        var artifactOverride = ResolveArtifactOverrideIfLocalMissing(out _);

        Guid tenantId;
        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner@reuse-state.io");
            tenantId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Reuse State", "reuse-state")).TenantId;
        }

        // First import -> Created, inactive
        {
            var ctx = new TenantContext();
            await using var db = _testDb.CreateDbContext(ctx);
            var service = new HistoricalImportService(db, ctx, ctx, TimeProvider.System);

            var firstReport = await service.ExecuteAsync(new HistoricalImportRequest(
                tenantId, SourceDir, MetadataPath, artifactOverride, Apply: true));
            Assert.Equal(ModelVersionImportStatus.Created, firstReport.ModelVersion.Status);
        }

        // Re-import while inactive -> ReusedExisting, still inactive
        {
            var ctx = new TenantContext();
            await using var db = _testDb.CreateDbContext(ctx);
            var service = new HistoricalImportService(db, ctx, ctx, TimeProvider.System);

            var secondReport = await service.ExecuteAsync(new HistoricalImportRequest(
                tenantId, SourceDir, MetadataPath, artifactOverride, Apply: true));
            Assert.Equal(ModelVersionImportStatus.ReusedExisting, secondReport.ModelVersion.Status);
        }

        await using (var checkInactiveDb = _testDb.CreateDbContext())
        {
            var mv = await checkInactiveDb.ModelVersions.SingleAsync(m => m.Version == "1.0.0-prototype");
            Assert.False(mv.IsActive);

            // Activate directly to simulate a promoted active model
            mv.IsActive = true;
            await checkInactiveDb.SaveChangesAsync();
        }

        // Re-import while active -> ReusedExisting, remains active
        {
            var ctx = new TenantContext();
            await using var db = _testDb.CreateDbContext(ctx);
            var service = new HistoricalImportService(db, ctx, ctx, TimeProvider.System);

            var thirdReport = await service.ExecuteAsync(new HistoricalImportRequest(
                tenantId, SourceDir, MetadataPath, artifactOverride, Apply: true));
            Assert.Equal(ModelVersionImportStatus.ReusedExisting, thirdReport.ModelVersion.Status);
        }

        await using (var checkActiveDb = _testDb.CreateDbContext())
        {
            var mv = await checkActiveDb.ModelVersions.SingleAsync(m => m.Version == "1.0.0-prototype");
            Assert.True(mv.IsActive);
        }
    }
}
