using System.Net;
using System.Text.Json;
using ChurnIntelligence.Application.Abstractions.ChurnPredictions;
using ChurnIntelligence.Application.Abstractions.MlInference;
using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.ChurnPredictions;
using ChurnIntelligence.Infrastructure.PredictionRuns;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class PredictionRunExecutionPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
{
    private const string DefaultModelVersion = "1.0.0-pg-exec";
    private PostgreSqlTestDatabase _testDb = null!;

    public async Task InitializeAsync()
    {
        _testDb = await PostgreSqlTestDatabase.CreateAsync(fixture);
    }

    public async Task DisposeAsync()
    {
        await _testDb.DisposeAsync();
    }

    private static TenantContext CreateContext(Guid tenantId, string role = TenantRoles.Owner)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, role);
        return ctx;
    }

    private sealed class FakeInferenceClient(
        Func<IReadOnlyList<ChurnInferenceRecord>, int, CancellationToken, Task<ChurnInferenceResponse>> handler)
        : IChurnInferenceClient
    {
        public int CallCount { get; private set; }

        public Task<ChurnInferenceResponse> PredictAsync(
            IReadOnlyList<ChurnInferenceRecord> records,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return handler(records, CallCount, cancellationToken);
        }
    }

    private sealed class StubCohortService(HistoricalCohortPreparationResult result) : IHistoricalCohortService
    {
        public Task<HistoricalCohortPreparationResult> PrepareHistoricalCohortAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(result);

        public Task<HistoricalCohortPreparationResult> PrepareHistoricalDemoCohortAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }

    [Fact]
    public async Task ExecuteHistoricalSimulation_ShouldPersistRunAndPredictions_EnforceConstraints_AndIsolateTenants_OnPostgreSql()
    {
        Guid tenantAId;
        Guid tenantBId;
        Guid userAId;
        Guid modelVersionId;
        Guid subA1Id;
        Guid subA2Id;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var userA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "exec-a@acme.io");
            var userB = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "exec-b@beta.io");
            var tenantA = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userA.Id, "Exec Tenant A", "exec-tenant-a");
            var tenantB = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userB.Id, "Exec Tenant B", "exec-tenant-b");
            var model = await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, DefaultModelVersion);

            userAId = userA.Id;
            tenantAId = tenantA.TenantId;
            tenantBId = tenantB.TenantId;
            modelVersionId = model.Id;
        }

        await using (var dbA = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var accA = await PostgreSqlSeedHelper.CreateAccountAsync(
                dbA,
                tenantAId,
                externalAccountId: "ACC-A1",
                segment: "enterprise",
                acquisitionChannel: "referral");

            var subA1 = await PostgreSqlSeedHelper.CreateSubscriptionAsync(
                dbA,
                tenantAId,
                accA.Id,
                externalSubscriptionId: "SUB-A1",
                planName: "Growth");
            var subA2 = await PostgreSqlSeedHelper.CreateSubscriptionAsync(
                dbA,
                tenantAId,
                accA.Id,
                externalSubscriptionId: "SUB-A2",
                planName: "Scale");

            // Excluded subscription (started after T0 = 2024-12-31)
            var now = DateTimeOffset.UtcNow;
            dbA.Subscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                AccountId = accA.Id,
                ExternalSubscriptionId = "SUB-A-EXCLUDED",
                PlanName = "Starter",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 99m,
                SubscriptionStartDate = new DateOnly(2025, 2, 1),
                CreatedAt = now,
                UpdatedAt = now
            });
            await dbA.SaveChangesAsync();

            subA1Id = subA1.Id;
            subA2Id = subA2.Id;
        }

        await using (var dbB = _testDb.CreateDbContext(CreateContext(tenantBId)))
        {
            var accB = await PostgreSqlSeedHelper.CreateAccountAsync(dbB, tenantBId, externalAccountId: "ACC-B1");
            await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbB, tenantBId, accB.Id, externalSubscriptionId: "SUB-B1");
        }

        // Execute historical simulation for Tenant A
        var orderedSubIds = new[] { subA1Id, subA2Id }.OrderBy(id => id).ToArray();
        var inference = new FakeInferenceClient((records, _, _) =>
        {
            Assert.Equal(2, records.Count);
            return Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                new string('a', 64),
                [
                    new ChurnInferencePrediction(0.3333335), // rounds to 0.333334 (rank 2)
                    new ChurnInferencePrediction(0.8765436)  // rounds to 0.876544 (rank 1)
                ]));
        });

        HistoricalSimulationExecutionResult execResult;
        await using (var execDb = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var ctxA = CreateContext(tenantAId);
            var cohortService = new HistoricalCohortService(execDb, ctxA);
            var executionService = new PredictionRunExecutionService(
                execDb,
                ctxA,
                cohortService,
                inference,
                TimeProvider.System,
                NullLogger<PredictionRunExecutionService>.Instance);

            execResult = await executionService.ExecuteHistoricalSimulationAsync(
                new ExecuteHistoricalSimulationCommand(userAId));
        }

        Assert.True(execResult.RunCreated);
        Assert.NotNull(execResult.PredictionRunId);
        Assert.Equal("completed", execResult.Status);
        Assert.Equal(2, execResult.TotalScored);
        Assert.Null(execResult.ErrorMessage);
        Assert.Equal(1, inference.CallCount);

        // Verify via fresh PostgreSQL DbContext & read services
        await using (var readDbA = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var runEntity = await readDbA.PredictionRuns.SingleAsync(r => r.Id == execResult.PredictionRunId);
            Assert.Equal(tenantAId, runEntity.TenantId);
            Assert.Equal(modelVersionId, runEntity.ModelVersionId);
            Assert.Equal(userAId, runEntity.InitiatedByUserId);
            Assert.Equal("historical_simulation", runEntity.RunType);
            Assert.Equal("completed", runEntity.Status);
            Assert.Equal(2, runEntity.TotalScored);
            Assert.Null(runEntity.ErrorMessage);
            Assert.NotNull(runEntity.RunConfig);

            using (var cfgDoc = JsonDocument.Parse(runEntity.RunConfig))
            {
                Assert.Equal(2, cfgDoc.RootElement.GetProperty("prepared_record_count").GetInt32());
                Assert.Equal(1, cfgDoc.RootElement.GetProperty("excluded_started_after_observation_date").GetInt32());
            }

            var runServiceA = new PredictionRunService(readDbA, CreateContext(tenantAId));
            var runDto = await runServiceA.GetByIdAsync(execResult.PredictionRunId.Value);
            Assert.NotNull(runDto);
            Assert.Equal("completed", runDto.Status);
            Assert.Equal(2, runDto.TotalScored);
            Assert.Null(runDto.ErrorMessage);
            Assert.Equal(DefaultModelVersion, runDto.ModelVersion.Version);

            var predServiceA = new ChurnPredictionService(readDbA, CreateContext(tenantAId));
            var predsPage = await predServiceA.ListByRunAsync(new ListChurnPredictionsQuery(execResult.PredictionRunId.Value));
            Assert.NotNull(predsPage);
            Assert.Equal(2, predsPage.TotalCount);
            Assert.Equal(orderedSubIds[1], predsPage.Items[0].SubscriptionId);
            Assert.Equal(1, predsPage.Items[0].RankPosition);
            Assert.Equal(0.876544m, predsPage.Items[0].ChurnProbability);

            Assert.Equal(orderedSubIds[0], predsPage.Items[1].SubscriptionId);
            Assert.Equal(2, predsPage.Items[1].RankPosition);
            Assert.Equal(0.333334m, predsPage.Items[1].ChurnProbability);
        }

        // Verify Tenant B is completely unaffected and isolated
        await using (var readDbB = _testDb.CreateDbContext(CreateContext(tenantBId)))
        {
            Assert.Empty(await readDbB.PredictionRuns.ToListAsync());
            Assert.Empty(await readDbB.ChurnPredictions.ToListAsync());

            var runServiceB = new PredictionRunService(readDbB, CreateContext(tenantBId));
            Assert.Null(await runServiceB.GetByIdAsync(execResult.PredictionRunId.Value));

            var predServiceB = new ChurnPredictionService(readDbB, CreateContext(tenantBId));
            Assert.Null(await predServiceB.ListByRunAsync(new ListChurnPredictionsQuery(execResult.PredictionRunId.Value)));
        }
    }

    [Fact]
    public async Task ExecuteHistoricalSimulation_ShouldLeaveZeroPredictions_WhenInferenceFails_OnPostgreSql()
    {
        Guid tenantId;
        Guid userId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "fail-pg@acme.io");
            var tenant = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Fail Tenant", "fail-tenant");
            await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, DefaultModelVersion);
            userId = user.Id;
            tenantId = tenant.TenantId;
        }

        await using (var seedDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var acc = await PostgreSqlSeedHelper.CreateAccountAsync(seedDb, tenantId);
            await PostgreSqlSeedHelper.CreateSubscriptionAsync(seedDb, tenantId, acc.Id);
        }

        var inference = new FakeInferenceClient((_, _, _) =>
            throw new ChurnInferenceException(
                "ML inference service returned HTTP 500.",
                HttpStatusCode.InternalServerError));

        HistoricalSimulationExecutionResult execResult;
        await using (var execDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var ctx = CreateContext(tenantId);
            var service = new PredictionRunExecutionService(
                execDb,
                ctx,
                new HistoricalCohortService(execDb, ctx),
                inference,
                TimeProvider.System,
                NullLogger<PredictionRunExecutionService>.Instance);

            execResult = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));
        }

        Assert.True(execResult.RunCreated);
        Assert.NotNull(execResult.PredictionRunId);
        Assert.Equal("failed", execResult.Status);
        Assert.Equal(0, execResult.TotalScored);
        Assert.Equal("ML inference service returned HTTP 500.", execResult.ErrorMessage);

        await using var verifyDb = _testDb.CreateDbContext(CreateContext(tenantId));
        var runService = new PredictionRunService(verifyDb, CreateContext(tenantId));
        var dto = await runService.GetByIdAsync(execResult.PredictionRunId.Value);
        Assert.NotNull(dto);
        Assert.Equal("failed", dto.Status);
        Assert.Equal(0, dto.TotalScored);
        Assert.Equal("ML inference service returned HTTP 500.", dto.ErrorMessage);
        Assert.NotNull(dto.CompletedAt);

        Assert.Empty(await verifyDb.ChurnPredictions.ToListAsync());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulation_ShouldRollBackAtomically_AndPersistFailedRun_WhenPostgreSqlConstraintFails()
    {
        Guid tenantId;
        Guid userId;
        Guid modelVersionId;
        Guid validSubId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "atomic-pg@acme.io");
            var tenant = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Atomic Tenant", "atomic-tenant");
            var model = await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, DefaultModelVersion);
            userId = user.Id;
            tenantId = tenant.TenantId;
            modelVersionId = model.Id;
        }

        await using (var seedDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var acc = await PostgreSqlSeedHelper.CreateAccountAsync(seedDb, tenantId);
            var sub = await PostgreSqlSeedHelper.CreateSubscriptionAsync(seedDb, tenantId, acc.Id);
            validSubId = sub.Id;
        }

        // First subscription exists, second subscription does NOT exist -> PostgreSQL fk_churn_predictions_subscription
        // fails during final SaveChangesAsync, proving atomic rollback leaves 0 predictions and fallback saves failed run.
        var nonExistentSubId = Guid.CreateVersion7();
        var stubCohort = new StubCohortService(new HistoricalCohortPreparationResult(
            Succeeded: true,
            FailureReason: HistoricalCohortFailureReason.None,
            ErrorMessage: null,
            ModelVersionId: modelVersionId,
            Summary: new HistoricalCohortSummaryDto(
                ModelVersion: DefaultModelVersion,
                ArtifactSha256: new string('a', 64),
                ObservationDate: new DateOnly(2024, 12, 31),
                DatasetCutoffDate: new DateOnly(2025, 12, 31),
                TotalSubscriptions: 2,
                EligibleSubscriptions: 2,
                ExcludedStartedAfterObservationDate: 0,
                ExcludedEndedOnOrBeforeObservationDate: 0,
                PreparedRecordCount: 2),
            Records:
            [
                new HistoricalCohortFeatureRecord(validSubId, "SMB", "organic", 365, 300, 2, "Growth"),
                new HistoricalCohortFeatureRecord(nonExistentSubId, "SMB", "organic", 365, 300, 2, "Growth")
            ]));

        var inference = new FakeInferenceClient((_, _, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                new string('a', 64),
                [
                    new ChurnInferencePrediction(0.8),
                    new ChurnInferencePrediction(0.2)
                ])));

        HistoricalSimulationExecutionResult execResult;
        await using (var execDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var ctx = CreateContext(tenantId);
            var service = new PredictionRunExecutionService(
                execDb,
                ctx,
                stubCohort,
                inference,
                TimeProvider.System,
                NullLogger<PredictionRunExecutionService>.Instance);

            execResult = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

            // Pending ChurnPredictions must have been detached from ChangeTracker
            Assert.Empty(execDb.ChangeTracker.Entries<ChurnPrediction>());
        }

        Assert.True(execResult.RunCreated);
        Assert.NotNull(execResult.PredictionRunId);
        Assert.Equal("failed", execResult.Status);
        Assert.Equal(0, execResult.TotalScored);
        Assert.Equal("Prediction run failed while persisting prediction results.", execResult.ErrorMessage);

        // Verify on fresh PostgreSQL connection: run is failed and ZERO predictions were persisted
        await using var verifyDb = _testDb.CreateDbContext(CreateContext(tenantId));
        var run = await verifyDb.PredictionRuns.SingleAsync(r => r.Id == execResult.PredictionRunId);
        Assert.Equal("failed", run.Status);
        Assert.Equal(0, run.TotalScored);
        Assert.NotNull(run.CompletedAt);
        Assert.Equal("Prediction run failed while persisting prediction results.", run.ErrorMessage);
        Assert.Empty(await verifyDb.ChurnPredictions.ToListAsync());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulation_ShouldCompleteWithZeroPredictions_WhenCohortIsEmpty_OnPostgreSql()
    {
        Guid tenantId;
        Guid userId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "empty-pg@acme.io");
            var tenant = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Empty Tenant", "empty-tenant");
            await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, DefaultModelVersion);
            userId = user.Id;
            tenantId = tenant.TenantId;
        }

        var inference = new FakeInferenceClient((_, _, _) =>
            throw new InvalidOperationException("Inference must not be called for empty cohort."));

        HistoricalSimulationExecutionResult execResult;
        await using (var execDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var ctx = CreateContext(tenantId);
            var service = new PredictionRunExecutionService(
                execDb,
                ctx,
                new HistoricalCohortService(execDb, ctx),
                inference,
                TimeProvider.System,
                NullLogger<PredictionRunExecutionService>.Instance);

            execResult = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));
        }

        Assert.True(execResult.RunCreated);
        Assert.Equal("completed", execResult.Status);
        Assert.Equal(0, execResult.TotalScored);
        Assert.Equal(0, inference.CallCount);

        await using var verifyDb = _testDb.CreateDbContext(CreateContext(tenantId));
        var run = await verifyDb.PredictionRuns.SingleAsync(r => r.Id == execResult.PredictionRunId);
        Assert.Equal("completed", run.Status);
        Assert.Equal(0, run.TotalScored);
        Assert.NotNull(run.CompletedAt);
        Assert.Null(run.ErrorMessage);
        Assert.Empty(await verifyDb.ChurnPredictions.ToListAsync());
    }
}
