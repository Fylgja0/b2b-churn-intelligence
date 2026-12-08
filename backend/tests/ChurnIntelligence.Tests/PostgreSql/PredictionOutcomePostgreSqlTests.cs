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
}
