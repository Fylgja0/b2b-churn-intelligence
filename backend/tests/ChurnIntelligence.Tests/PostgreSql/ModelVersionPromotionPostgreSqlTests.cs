using ChurnIntelligence.Application.Abstractions.ModelVersions;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Modeling;
using ChurnIntelligence.Infrastructure.ModelVersions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class ModelVersionPromotionPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
{
    private PostgreSqlTestDatabase _testDb = null!;

    public async Task InitializeAsync()
    {
        _testDb = await PostgreSqlTestDatabase.CreateAsync(fixture);
    }

    public async Task DisposeAsync()
    {
        await _testDb.DisposeAsync();
    }

    private static ModelVersion BuildModelVersion(
        string version,
        string validationStatus,
        bool isActive = false) => new()
    {
        Id = Guid.CreateVersion7(),
        Version = version,
        ModelName = "gradient_boosting",
        ConfigurationKey = "balanced_gb_region_excluded",
        TargetName = "target_churn_365d",
        CalibrationMethod = "sigmoid",
        Scenario = "region_excluded",
        ArtifactLocation = $"ml/artifacts/models/final/{version}.joblib",
        ArtifactSha256 = new string('a', 64),
        ObservationDate = new DateOnly(2024, 12, 31),
        DatasetCutoffDate = new DateOnly(2025, 12, 31),
        ValidationStatus = validationStatus,
        IsActive = isActive,
        FeatureSchema = "{\"features\":[\"segment\",\"acquisition_channel\",\"account_age_days_at_t0\",\"subscription_tenure_days_at_t0\",\"subscription_start_month\",\"plan_name\"]}",
        ModelParameters = "{\"n_estimators\":100}",
        CreatedAt = DateTimeOffset.UtcNow
    };

    [Fact]
    public async Task PromoteByVersionAsync_ShouldSucceed_WhenNoActiveModelExists()
    {
        await using (var setupDb = _testDb.CreateDbContext())
        {
            setupDb.ModelVersions.Add(BuildModelVersion("1.1.0", ModelValidationStatuses.Validated, isActive: false));
            await setupDb.SaveChangesAsync();
        }

        await using (var db = _testDb.CreateDbContext())
        {
            var service = new ModelVersionPromotionService(db);
            var result = await service.PromoteByVersionAsync("1.1.0");

            Assert.Equal(ModelVersionPromotionStatus.Promoted, result.Status);
            Assert.Equal("1.1.0", result.TargetVersion);
            Assert.Null(result.PreviousActiveVersion);
            Assert.Equal(ModelValidationStatuses.Validated, result.TargetValidationStatus);
        }

        await using (var verifyDb = _testDb.CreateDbContext())
        {
            var model = await verifyDb.ModelVersions.SingleAsync(m => m.Version == "1.1.0");
            Assert.True(model.IsActive);
        }
    }

    [Fact]
    public async Task PromoteByVersionAsync_ShouldDeactivatePreviousAndActivateTarget_WhenAnotherModelIsActive()
    {
        await using (var setupDb = _testDb.CreateDbContext())
        {
            setupDb.ModelVersions.AddRange(
                BuildModelVersion("1.0.0", ModelValidationStatuses.Validated, isActive: true),
                BuildModelVersion("1.1.0", ModelValidationStatuses.Validated, isActive: false));
            await setupDb.SaveChangesAsync();
        }

        await using (var db = _testDb.CreateDbContext())
        {
            var service = new ModelVersionPromotionService(db);
            var result = await service.PromoteByVersionAsync("1.1.0");

            Assert.Equal(ModelVersionPromotionStatus.Promoted, result.Status);
            Assert.Equal("1.1.0", result.TargetVersion);
            Assert.Equal("1.0.0", result.PreviousActiveVersion);
            Assert.Equal(ModelValidationStatuses.Validated, result.TargetValidationStatus);
        }

        await using (var verifyDb = _testDb.CreateDbContext())
        {
            var oldModel = await verifyDb.ModelVersions.SingleAsync(m => m.Version == "1.0.0");
            var newModel = await verifyDb.ModelVersions.SingleAsync(m => m.Version == "1.1.0");

            Assert.False(oldModel.IsActive);
            Assert.True(newModel.IsActive);
        }
    }

    [Fact]
    public async Task PromoteByVersionAsync_ShouldReject_PrototypeHistoricalDemoCandidate()
    {
        await using (var setupDb = _testDb.CreateDbContext())
        {
            setupDb.ModelVersions.Add(BuildModelVersion(
                "1.0.0-prototype",
                "prototype_historical_demo_candidate",
                isActive: false));
            await setupDb.SaveChangesAsync();
        }

        await using (var db = _testDb.CreateDbContext())
        {
            var service = new ModelVersionPromotionService(db);
            var result = await service.PromoteByVersionAsync("1.0.0-prototype");

            Assert.Equal(ModelVersionPromotionStatus.NotEligible, result.Status);
            Assert.Equal("1.0.0-prototype", result.TargetVersion);
            Assert.Equal("prototype_historical_demo_candidate", result.TargetValidationStatus);
        }

        await using (var verifyDb = _testDb.CreateDbContext())
        {
            var model = await verifyDb.ModelVersions.SingleAsync(m => m.Version == "1.0.0-prototype");
            Assert.False(model.IsActive);
        }
    }

    [Theory]
    [InlineData("passed")]
    [InlineData("")]
    [InlineData("Validated")]
    [InlineData("staging_candidate")]
    public async Task PromoteByVersionAsync_ShouldReject_NonCanonicalValidationStatuses(string status)
    {
        var version = $"1.0.0-status-{Guid.NewGuid():N}";
        await using (var setupDb = _testDb.CreateDbContext())
        {
            setupDb.ModelVersions.Add(BuildModelVersion(version, status, isActive: false));
            await setupDb.SaveChangesAsync();
        }

        await using (var db = _testDb.CreateDbContext())
        {
            var service = new ModelVersionPromotionService(db);
            var result = await service.PromoteByVersionAsync(version);

            Assert.Equal(ModelVersionPromotionStatus.NotEligible, result.Status);
            Assert.Equal(version, result.TargetVersion);
            Assert.Equal(status, result.TargetValidationStatus);
        }

        await using (var verifyDb = _testDb.CreateDbContext())
        {
            var model = await verifyDb.ModelVersions.SingleAsync(m => m.Version == version);
            Assert.False(model.IsActive);
        }
    }

    [Fact]
    public async Task PromoteByVersionAsync_ShouldReturnNotFound_WhenTargetVersionDoesNotExist()
    {
        await using var db = _testDb.CreateDbContext();
        var service = new ModelVersionPromotionService(db);

        var result = await service.PromoteByVersionAsync("9.9.9-missing");

        Assert.Equal(ModelVersionPromotionStatus.NotFound, result.Status);
        Assert.Equal("9.9.9-missing", result.TargetVersion);
    }

    [Fact]
    public async Task PromoteByVersionAsync_ShouldReturnAlreadyActive_Idempotently()
    {
        await using (var setupDb = _testDb.CreateDbContext())
        {
            setupDb.ModelVersions.Add(BuildModelVersion("1.2.0", ModelValidationStatuses.Validated, isActive: true));
            await setupDb.SaveChangesAsync();
        }

        await using (var db = _testDb.CreateDbContext())
        {
            var service = new ModelVersionPromotionService(db);
            var result = await service.PromoteByVersionAsync("1.2.0");

            Assert.Equal(ModelVersionPromotionStatus.AlreadyActive, result.Status);
            Assert.Equal("1.2.0", result.TargetVersion);
            Assert.Equal("1.2.0", result.PreviousActiveVersion);
        }

        await using (var verifyDb = _testDb.CreateDbContext())
        {
            var activeCount = await verifyDb.ModelVersions.CountAsync(m => m.IsActive);
            Assert.Equal(1, activeCount);
        }
    }

    [Fact]
    public async Task PromoteByVersionAsync_ShouldRollbackAndPreservePreviousActive_WhenActivationFailsInDatabase()
    {
        await using (var setupDb = _testDb.CreateDbContext())
        {
            setupDb.ModelVersions.AddRange(
                BuildModelVersion("1.0.0-current", ModelValidationStatuses.Validated, isActive: true),
                BuildModelVersion("1.1.0-failing", ModelValidationStatuses.Validated, isActive: false));
            await setupDb.SaveChangesAsync();

            await setupDb.Database.ExecuteSqlRawAsync("""
                CREATE OR REPLACE FUNCTION test_fail_target_activation()
                RETURNS trigger AS $$
                BEGIN
                    IF NEW.model_version = '1.1.0-failing' AND NEW.is_active = true THEN
                        RAISE EXCEPTION 'Simulated database failure while activating target model';
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;

                CREATE TRIGGER trg_test_fail_target_activation
                BEFORE UPDATE ON model_versions
                FOR EACH ROW
                EXECUTE FUNCTION test_fail_target_activation();
                """);
        }

        try
        {
            await using var db = _testDb.CreateDbContext();
            var service = new ModelVersionPromotionService(db);

            var ex = await Assert.ThrowsAsync<DbUpdateException>(
                () => service.PromoteByVersionAsync("1.1.0-failing"));
            Assert.Contains("Simulated database failure", ex.InnerException?.Message ?? ex.Message);
        }
        finally
        {
            await using var cleanupDb = _testDb.CreateDbContext();
            await cleanupDb.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS trg_test_fail_target_activation ON model_versions;
                DROP FUNCTION IF EXISTS test_fail_target_activation();
                """);
        }

        await using (var verifyDb = _testDb.CreateDbContext())
        {
            var current = await verifyDb.ModelVersions.SingleAsync(m => m.Version == "1.0.0-current");
            var failing = await verifyDb.ModelVersions.SingleAsync(m => m.Version == "1.1.0-failing");

            Assert.True(current.IsActive);
            Assert.False(failing.IsActive);
        }
    }

    [Fact]
    public async Task PromoteByVersionAsync_ConcurrentPromotions_ShouldSerializeAndLeaveExactlyOneActiveModel()
    {
        await using (var setupDb = _testDb.CreateDbContext())
        {
            setupDb.ModelVersions.AddRange(
                BuildModelVersion("1.0.0-initial", ModelValidationStatuses.Validated, isActive: true),
                BuildModelVersion("2.0.0-candidate-a", ModelValidationStatuses.Validated, isActive: false),
                BuildModelVersion("2.0.1-candidate-b", ModelValidationStatuses.Validated, isActive: false));
            await setupDb.SaveChangesAsync();
        }

        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<ModelVersionPromotionResult> RunPromotionAsync(string targetVersion)
        {
            await startGate.Task;
            await using var db = _testDb.CreateDbContext();
            var service = new ModelVersionPromotionService(db);
            return await service.PromoteByVersionAsync(targetVersion);
        }

        var taskA = RunPromotionAsync("2.0.0-candidate-a");
        var taskB = RunPromotionAsync("2.0.1-candidate-b");

        startGate.SetResult();
        var results = await Task.WhenAll(taskA, taskB);

        Assert.All(results, r => Assert.Equal(ModelVersionPromotionStatus.Promoted, r.Status));

        await using (var verifyDb = _testDb.CreateDbContext())
        {
            var activeModels = await verifyDb.ModelVersions
                .Where(m => m.IsActive)
                .ToListAsync();

            Assert.Single(activeModels);
            Assert.Contains(activeModels[0].Version, new[] { "2.0.0-candidate-a", "2.0.1-candidate-b" });

            var initial = await verifyDb.ModelVersions.SingleAsync(m => m.Version == "1.0.0-initial");
            Assert.False(initial.IsActive);
        }
    }

    [Fact]
    public async Task DatabaseUniqueIndex_ShouldRejectSecondActiveModel_AndAllowMultipleInactiveModels()
    {
        // Multiple inactive models are allowed
        await using (var db = _testDb.CreateDbContext())
        {
            db.ModelVersions.AddRange(
                BuildModelVersion("1.0.0-inactive-1", ModelValidationStatuses.Validated, isActive: false),
                BuildModelVersion("1.0.1-inactive-2", ModelValidationStatuses.Validated, isActive: false),
                BuildModelVersion("1.0.2-inactive-3", "prototype_historical_demo_candidate", isActive: false));
            await db.SaveChangesAsync();
        }

        // First active model succeeds
        await using (var db1 = _testDb.CreateDbContext())
        {
            db1.ModelVersions.Add(BuildModelVersion("1.1.0-active-1", ModelValidationStatuses.Validated, isActive: true));
            await db1.SaveChangesAsync();
        }

        // Second active model directly inserted into DB is rejected by uq_model_versions_single_active
        await using (var db2 = _testDb.CreateDbContext())
        {
            db2.ModelVersions.Add(BuildModelVersion("1.2.0-active-2", ModelValidationStatuses.Validated, isActive: true));
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => db2.SaveChangesAsync(),
                Npgsql.PostgresErrorCodes.UniqueViolation,
                "uq_model_versions_single_active");
        }
    }
}
