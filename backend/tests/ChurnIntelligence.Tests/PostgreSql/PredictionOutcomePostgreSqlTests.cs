using ChurnIntelligence.Application.Abstractions.PredictionOutcomes;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.PredictionOutcomes;
using ChurnIntelligence.Infrastructure.Tenancy;
using Npgsql;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class PredictionOutcomePostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
{
    private PostgreSqlTestDatabase _testDb = null!;

    private sealed class DeterministicTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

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

    [Fact]
    public async Task PredictionOutcomeService_ShouldPersistRetrieveIsolate_AndEnforceConstraintsOnPostgreSql()
    {
        Guid tenantAId;
        Guid tenantBId;
        Guid runAId;
        Guid predAId;
        Guid runBId;
        Guid predBId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var userA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-a@acme.io");
            var userB = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-b@beta.io");
            var tenantA = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userA.Id, "Tenant A", "tenant-a");
            var tenantB = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userB.Id, "Tenant B", "tenant-b");
            var mv = await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, "1.0.0-pg-po");

            tenantAId = tenantA.TenantId;
            tenantBId = tenantB.TenantId;

            await using var dbA = _testDb.CreateDbContext(CreateContext(tenantAId));
            var accA = await PostgreSqlSeedHelper.CreateAccountAsync(dbA, tenantAId, "ACC-A");
            var subA = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbA, tenantAId, accA.Id, "SUB-A");
            var runA = await PostgreSqlSeedHelper.CreatePredictionRunAsync(dbA, tenantAId, mv.Id);
            var predA = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(dbA, tenantAId, runA.Id, subA.Id);
            runAId = runA.Id;
            predAId = predA.Id;

            await using var dbB = _testDb.CreateDbContext(CreateContext(tenantBId));
            var accB = await PostgreSqlSeedHelper.CreateAccountAsync(dbB, tenantBId, "ACC-B");
            var subB = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbB, tenantBId, accB.Id, "SUB-B");
            var runB = await PostgreSqlSeedHelper.CreatePredictionRunAsync(dbB, tenantBId, mv.Id);
            var predB = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(dbB, tenantBId, runB.Id, subB.Id);
            runBId = runB.Id;
            predBId = predB.Id;
        }

        var fixedNow = new DateTimeOffset(2026, 12, 8, 17, 0, 0, TimeSpan.Zero);
        var timeProvider = new DeterministicTimeProvider(fixedNow);

        // 1. Insert and retrieve outcome for Tenant A
        await using (var dbA = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var serviceA = new PredictionOutcomeService(dbA, CreateContext(tenantAId), timeProvider);

            var createResult = await serviceA.CreateAsync(new CreatePredictionOutcomeCommand(
                runAId,
                predAId,
                ObservedChurn: true,
                OutcomeDate: new DateOnly(2025, 6, 15),
                OutcomeSource: "crm_sync"));

            Assert.Equal(PredictionOutcomeCreationStatus.Success, createResult.Status);
            Assert.NotNull(createResult.Outcome);
            Assert.Equal(fixedNow, createResult.Outcome.ObservedAt);
            Assert.Equal(fixedNow, createResult.Outcome.CreatedAt);

            var retrieved = await serviceA.GetByPredictionAsync(runAId, predAId);
            Assert.NotNull(retrieved);
            Assert.Equal(createResult.Outcome.Id, retrieved.Id);

            // Duplicate via service -> AlreadyExists
            var duplicateResult = await serviceA.CreateAsync(new CreatePredictionOutcomeCommand(
                runAId,
                predAId,
                ObservedChurn: true,
                OutcomeDate: new DateOnly(2025, 6, 16),
                OutcomeSource: "manual_review"));
            Assert.Equal(PredictionOutcomeCreationStatus.AlreadyExists, duplicateResult.Status);

            // Tenant A cannot read or create for Tenant B's prediction
            Assert.Null(await serviceA.GetByPredictionAsync(runBId, predBId));
            var crossCreate = await serviceA.CreateAsync(new CreatePredictionOutcomeCommand(
                runBId,
                predBId,
                ObservedChurn: true,
                OutcomeDate: new DateOnly(2025, 6, 15),
                OutcomeSource: "crm_sync"));
            Assert.Equal(PredictionOutcomeCreationStatus.PredictionNotFound, crossCreate.Status);
        }

        // 2. Direct DB unique constraint violation on uq_prediction_outcomes_tenant_prediction
        await using (var dbDup = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            dbDup.PredictionOutcomes.Add(new PredictionOutcome
            {
                TenantId = tenantAId,
                ChurnPredictionId = predAId,
                ObservedChurn = true,
                OutcomeDate = new DateOnly(2025, 6, 15),
                ObservedAt = fixedNow,
                OutcomeSource = "crm_sync",
                CreatedAt = fixedNow
            });

            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => dbDup.SaveChangesAsync(),
                PostgresErrorCodes.UniqueViolation,
                "uq_prediction_outcomes_tenant_prediction");
        }

        // 3. Composite foreign key fk_prediction_outcomes_prediction rejects cross-tenant ChurnPredictionId
        await using (var dbCrossFk = _testDb.CreateDbContext(CreateContext(tenantBId)))
        {
            dbCrossFk.PredictionOutcomes.Add(new PredictionOutcome
            {
                TenantId = tenantBId,
                ChurnPredictionId = predAId,
                ObservedChurn = true,
                OutcomeDate = new DateOnly(2025, 6, 15),
                ObservedAt = fixedNow,
                OutcomeSource = "crm_sync",
                CreatedAt = fixedNow
            });

            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => dbCrossFk.SaveChangesAsync(),
                PostgresErrorCodes.ForeignKeyViolation,
                "fk_prediction_outcomes_prediction");
        }
    }

    [Theory]
    [InlineData("target_churn_90d", 90)]
    [InlineData("target_churn_180d", 180)]
    [InlineData("target_churn_365d", 365)]
    public async Task PredictionOutcomeService_ShouldEnforceTargetHorizonAndDateBoundariesOnPostgreSql(
        string targetName,
        int horizonDays)
    {
        var obsDate = new DateOnly(2025, 1, 1);
        var windowEnd = obsDate.AddDays(horizonDays);

        Guid tenantId;
        Guid runPosId;
        Guid predPosId;
        Guid runNegId;
        Guid predNegId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, $"owner-{horizonDays}@acme.io");
            var tenant = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, $"Tenant {horizonDays}", $"tenant-{horizonDays}");
            var mv = await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, $"1.0.0-pg-{horizonDays}", targetName);
            tenantId = tenant.TenantId;

            await using var db = _testDb.CreateDbContext(CreateContext(tenantId));
            var acc1 = await PostgreSqlSeedHelper.CreateAccountAsync(db, tenantId, $"ACC-POS-{horizonDays}");
            var sub1 = await PostgreSqlSeedHelper.CreateSubscriptionAsync(db, tenantId, acc1.Id, $"SUB-POS-{horizonDays}");
            var runPos = await PostgreSqlSeedHelper.CreatePredictionRunAsync(db, tenantId, mv.Id, observationDate: obsDate);
            var predPos = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(db, tenantId, runPos.Id, sub1.Id);
            runPosId = runPos.Id;
            predPosId = predPos.Id;

            var acc2 = await PostgreSqlSeedHelper.CreateAccountAsync(db, tenantId, $"ACC-NEG-{horizonDays}");
            var sub2 = await PostgreSqlSeedHelper.CreateSubscriptionAsync(db, tenantId, acc2.Id, $"SUB-NEG-{horizonDays}");
            var runNeg = await PostgreSqlSeedHelper.CreatePredictionRunAsync(db, tenantId, mv.Id, observationDate: obsDate);
            var predNeg = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(db, tenantId, runNeg.Id, sub2.Id);
            runNegId = runNeg.Id;
            predNegId = predNeg.Id;
        }

        // 1. Positive outcome boundary checks at UTC date = windowEnd
        var atWindowEndUtc = new DateTimeOffset(windowEnd.Year, windowEnd.Month, windowEnd.Day, 12, 0, 0, TimeSpan.Zero);
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var service = new PredictionOutcomeService(db, CreateContext(tenantId), new DeterministicTimeProvider(atWindowEndUtc));

            // OutcomeDate == T0 -> ValidationError
            var eqT0 = await service.CreateAsync(new CreatePredictionOutcomeCommand(runPosId, predPosId, true, obsDate, "crm_sync"));
            Assert.Equal(PredictionOutcomeCreationStatus.ValidationError, eqT0.Status);
            Assert.Equal(nameof(CreatePredictionOutcomeCommand.OutcomeDate), eqT0.ErrorField);

            // OutcomeDate > windowEnd -> ValidationError
            var afterEnd = await service.CreateAsync(new CreatePredictionOutcomeCommand(runPosId, predPosId, true, windowEnd.AddDays(1), "crm_sync"));
            Assert.Equal(PredictionOutcomeCreationStatus.ValidationError, afterEnd.Status);
            Assert.Equal(nameof(CreatePredictionOutcomeCommand.OutcomeDate), afterEnd.ErrorField);

            // OutcomeDate == windowEnd -> Success
            var exactEnd = await service.CreateAsync(new CreatePredictionOutcomeCommand(runPosId, predPosId, true, windowEnd, "crm_sync"));
            Assert.Equal(PredictionOutcomeCreationStatus.Success, exactEnd.Status);
            Assert.Equal(windowEnd, exactEnd.Outcome!.OutcomeDate);

            // Negative outcome on inclusive windowEnd itself -> ObservationWindowIncomplete
            var negOnEnd = await service.CreateAsync(new CreatePredictionOutcomeCommand(runNegId, predNegId, false, null, "historical_dataset"));
            Assert.Equal(PredictionOutcomeCreationStatus.ObservationWindowIncomplete, negOnEnd.Status);
            Assert.Contains($"{horizonDays}-day", negOnEnd.ErrorMessage);
        }

        // 2. Negative outcome on first UTC calendar day after windowEnd -> Success
        var dayAfterEnd = windowEnd.AddDays(1);
        var afterWindowEndUtc = new DateTimeOffset(dayAfterEnd.Year, dayAfterEnd.Month, dayAfterEnd.Day, 0, 1, 0, TimeSpan.Zero);
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var service = new PredictionOutcomeService(db, CreateContext(tenantId), new DeterministicTimeProvider(afterWindowEndUtc));
            var negAfterEnd = await service.CreateAsync(new CreatePredictionOutcomeCommand(runNegId, predNegId, false, null, "historical_dataset"));
            Assert.Equal(PredictionOutcomeCreationStatus.Success, negAfterEnd.Status);
            Assert.False(negAfterEnd.Outcome!.ObservedChurn);
            Assert.Null(negAfterEnd.Outcome.OutcomeDate);
        }
    }

    [Theory]
    [InlineData("target_churn_90d", 90)]
    [InlineData("target_churn_180d", 180)]
    [InlineData("target_churn_365d", 365)]
    public async Task PredictionOutcomeService_ShouldReturnValidationError_WhenWindowEndOverflowsDateOnlyMaxValueOnPostgreSql(
        string targetName,
        int horizonDays)
    {
        var overflowObs = DateOnly.MaxValue.AddDays(-horizonDays + 1);

        Guid tenantId;
        Guid runId;
        Guid predId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, $"owner-ovf-{horizonDays}@acme.io");
            var tenant = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, $"Tenant Overflow {horizonDays}", $"tenant-ovf-{horizonDays}");
            var mv = await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, $"1.0.0-pg-ovf-{horizonDays}", targetName);
            tenantId = tenant.TenantId;

            await using var db = _testDb.CreateDbContext(CreateContext(tenantId));
            var acc = await PostgreSqlSeedHelper.CreateAccountAsync(db, tenantId, $"ACC-OVF-{horizonDays}");
            var sub = await PostgreSqlSeedHelper.CreateSubscriptionAsync(db, tenantId, acc.Id, $"SUB-OVF-{horizonDays}");
            var run = await PostgreSqlSeedHelper.CreatePredictionRunAsync(db, tenantId, mv.Id, observationDate: overflowObs);
            var pred = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(db, tenantId, run.Id, sub.Id);
            runId = run.Id;
            predId = pred.Id;
        }

        var maxUtc = new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var service = new PredictionOutcomeService(db, CreateContext(tenantId), new DeterministicTimeProvider(maxUtc));

            var negResult = await service.CreateAsync(new CreatePredictionOutcomeCommand(runId, predId, false, null, "historical_dataset"));
            Assert.Equal(PredictionOutcomeCreationStatus.ValidationError, negResult.Status);
            Assert.Equal(nameof(PredictionRun.ObservationDate), negResult.ErrorField);
            Assert.Contains("representable", negResult.ErrorMessage);

            var posResult = await service.CreateAsync(new CreatePredictionOutcomeCommand(runId, predId, true, DateOnly.MaxValue, "crm_sync"));
            Assert.Equal(PredictionOutcomeCreationStatus.ValidationError, posResult.Status);
            Assert.Equal(nameof(PredictionRun.ObservationDate), posResult.ErrorField);
            Assert.Contains("representable", posResult.ErrorMessage);
        }
    }

    [Theory]
    [InlineData("target_churn_90d", 90)]
    [InlineData("target_churn_180d", 180)]
    [InlineData("target_churn_365d", 365)]
    public async Task PredictionOutcomeService_ShouldHandleExactDateOnlyMaxValueWindowEnd_OnPostgreSql(
        string targetName,
        int horizonDays)
    {
        var obsAtMaxBoundary = DateOnly.MaxValue.AddDays(-horizonDays);

        Guid tenantId;
        Guid runId;
        Guid predId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, $"owner-max-{horizonDays}@acme.io");
            var tenant = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, $"Tenant Max {horizonDays}", $"tenant-max-{horizonDays}");
            var mv = await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, $"1.0.0-pg-max-{horizonDays}", targetName);
            tenantId = tenant.TenantId;

            await using var db = _testDb.CreateDbContext(CreateContext(tenantId));
            var acc = await PostgreSqlSeedHelper.CreateAccountAsync(db, tenantId, $"ACC-MAX-{horizonDays}");
            var sub = await PostgreSqlSeedHelper.CreateSubscriptionAsync(db, tenantId, acc.Id, $"SUB-MAX-{horizonDays}");
            var run = await PostgreSqlSeedHelper.CreatePredictionRunAsync(db, tenantId, mv.Id, observationDate: obsAtMaxBoundary);
            var pred = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(db, tenantId, run.Id, sub.Id);
            runId = run.Id;
            predId = pred.Id;
        }

        var maxUtc = new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var service = new PredictionOutcomeService(db, CreateContext(tenantId), new DeterministicTimeProvider(maxUtc));

            var negResult = await service.CreateAsync(new CreatePredictionOutcomeCommand(runId, predId, false, null, "historical_dataset"));
            Assert.Equal(PredictionOutcomeCreationStatus.ValidationError, negResult.Status);
            Assert.Equal(nameof(PredictionRun.ObservationDate), negResult.ErrorField);
            Assert.Contains("representable", negResult.ErrorMessage);

            var posResult = await service.CreateAsync(new CreatePredictionOutcomeCommand(runId, predId, true, DateOnly.MaxValue, "crm_sync"));
            Assert.Equal(PredictionOutcomeCreationStatus.Success, posResult.Status);
            Assert.True(posResult.Outcome!.ObservedChurn);
            Assert.Equal(DateOnly.MaxValue, posResult.Outcome.OutcomeDate);
        }
    }
}
