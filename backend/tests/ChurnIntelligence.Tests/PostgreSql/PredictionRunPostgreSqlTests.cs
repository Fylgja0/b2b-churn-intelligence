using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.PredictionRuns;
using ChurnIntelligence.Infrastructure.Tenancy;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class PredictionRunPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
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

    private static TenantContext CreateContext(Guid tenantId, string role = TenantRoles.Owner)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, role);
        return ctx;
    }

    [Fact]
    public async Task PredictionRunService_JoinProjection_ShouldExecuteOnPostgreSql_AndIsolateTenants()
    {
        Guid tenantAId;
        Guid tenantBId;
        Guid modelVersionId;
        Guid runAId;
        Guid runBId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var userA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-a@acme.io");
            var userB = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-b@beta.io");
            var tenantA = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userA.Id, "Tenant A", "tenant-a");
            var tenantB = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userB.Id, "Tenant B", "tenant-b");
            var modelVersion = await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, "1.0.0-pg");

            tenantAId = tenantA.TenantId;
            tenantBId = tenantB.TenantId;
            modelVersionId = modelVersion.Id;
        }

        await using (var dbA = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var runA = await PostgreSqlSeedHelper.CreatePredictionRunAsync(dbA, tenantAId, modelVersionId);
            runAId = runA.Id;
        }

        await using (var dbB = _testDb.CreateDbContext(CreateContext(tenantBId)))
        {
            var runB = await PostgreSqlSeedHelper.CreatePredictionRunAsync(dbB, tenantBId, modelVersionId);
            runBId = runB.Id;
        }

        await using var queryDbA = _testDb.CreateDbContext(CreateContext(tenantAId));
        var serviceA = new PredictionRunService(queryDbA, CreateContext(tenantAId));

        var listA = await serviceA.ListAsync(new ListPredictionRunsQuery(
            Page: 1,
            PageSize: 20,
            Status: " completed ",
            RunType: " historical_simulation ",
            ModelVersionId: modelVersionId));

        Assert.Equal(1, listA.TotalCount);
        Assert.Single(listA.Items);
        Assert.Equal(runAId, listA.Items[0].Id);
        Assert.Equal(tenantAId, listA.Items[0].TenantId);
        Assert.Equal("1.0.0-pg", listA.Items[0].ModelVersion.Version);
        Assert.Equal("gradient_boosting", listA.Items[0].ModelVersion.ModelName);

        var detailA = await serviceA.GetByIdAsync(runAId);
        Assert.NotNull(detailA);
        Assert.Equal(runAId, detailA.Id);
        Assert.Equal("1.0.0-pg", detailA.ModelVersion.Version);

        // Tenant A must not see Tenant B's PredictionRun via GetByIdAsync
        var crossTenantDetail = await serviceA.GetByIdAsync(runBId);
        Assert.Null(crossTenantDetail);

        // historical_demo run_type should be accepted by ck_prediction_runs_type constraint
        await using (var demoDb = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            demoDb.PredictionRuns.Add(new Domain.Entities.PredictionRun
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                ModelVersionId = modelVersionId,
                RunType = PredictionRunExecutionService.HistoricalDemoRunType,
                ObservationDate = new DateOnly(2024, 12, 31),
                Status = PredictionRunExecutionService.CompletedStatus,
                TotalScored = 5,
                StartedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow,
                CreatedAt = DateTimeOffset.UtcNow
            });
            await demoDb.SaveChangesAsync();
        }

        var demoList = await serviceA.ListAsync(new ListPredictionRunsQuery(
            Page: 1,
            PageSize: 20,
            RunType: PredictionRunExecutionService.HistoricalDemoRunType));
        Assert.Equal(1, demoList.TotalCount);
        Assert.Equal(PredictionRunExecutionService.HistoricalDemoRunType, demoList.Items[0].RunType);
    }
}
