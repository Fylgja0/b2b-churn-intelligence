using ChurnIntelligence.Application.Abstractions.ChurnPredictions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.ChurnPredictions;
using ChurnIntelligence.Infrastructure.Tenancy;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class ChurnPredictionPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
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
    public async Task ChurnPredictionService_JoinProjectionAndOrdering_ShouldExecuteOnPostgreSql_AndIsolateTenants()
    {
        Guid tenantAId;
        Guid tenantBId;
        Guid runAId;
        Guid runBId;
        Guid predA1Id;
        Guid predA2Id;
        Guid predB1Id;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var userA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-a@acme.io");
            var userB = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-b@beta.io");
            var tenantA = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userA.Id, "Tenant A", "tenant-a");
            var tenantB = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userB.Id, "Tenant B", "tenant-b");
            var modelVersion = await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, "1.0.0-pg-cp");

            tenantAId = tenantA.TenantId;
            tenantBId = tenantB.TenantId;

            await using var dbA = _testDb.CreateDbContext(CreateContext(tenantAId));
            var accA = await PostgreSqlSeedHelper.CreateAccountAsync(dbA, tenantAId, "ACC-A1");
            var subA1 = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbA, tenantAId, accA.Id, "SUB-A1");
            var subA2 = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbA, tenantAId, accA.Id, "SUB-A2");
            var runA = await PostgreSqlSeedHelper.CreatePredictionRunAsync(dbA, tenantAId, modelVersion.Id);
            runAId = runA.Id;

            var predA2 = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(dbA, tenantAId, runAId, subA2.Id, 0.450000m, rankPosition: 2);
            var predA1 = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(dbA, tenantAId, runAId, subA1.Id, 0.890000m, rankPosition: 1);
            predA1Id = predA1.Id;
            predA2Id = predA2.Id;

            await using var dbB = _testDb.CreateDbContext(CreateContext(tenantBId));
            var accB = await PostgreSqlSeedHelper.CreateAccountAsync(dbB, tenantBId, "ACC-B1");
            var subB1 = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbB, tenantBId, accB.Id, "SUB-B1");
            var runB = await PostgreSqlSeedHelper.CreatePredictionRunAsync(dbB, tenantBId, modelVersion.Id);
            runBId = runB.Id;

            var predB1 = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(dbB, tenantBId, runBId, subB1.Id, 0.720000m, rankPosition: 1);
            predB1Id = predB1.Id;
        }

        await using var queryDbA = _testDb.CreateDbContext(CreateContext(tenantAId));
        var serviceA = new ChurnPredictionService(queryDbA, CreateContext(tenantAId));

        var listA = await serviceA.ListByRunAsync(new ListChurnPredictionsQuery(runAId, Page: 1, PageSize: 20));
        Assert.NotNull(listA);
        Assert.Equal(2, listA.TotalCount);
        Assert.Equal([predA1Id, predA2Id], listA.Items.Select(x => x.Id).ToArray());
        Assert.Equal("SUB-A1", listA.Items[0].Subscription.ExternalSubscriptionId);
        Assert.Equal("ACC-A1", listA.Items[0].Subscription.Account.ExternalAccountId);

        // Filtering and sorting execute cleanly on PostgreSQL
        var filteredA = await serviceA.ListByRunAsync(new ListChurnPredictionsQuery(
            runAId,
            Page: 1,
            PageSize: 10,
            Search: "sub-a2",
            MinProbability: 0.40m,
            MaxProbability: 0.50m,
            SortBy: ChurnPredictionSortFields.ChurnProbability,
            SortDirection: ChurnPredictionSortDirections.Asc));
        Assert.NotNull(filteredA);
        Assert.Equal(1, filteredA.TotalCount);
        Assert.Equal([predA2Id], filteredA.Items.Select(x => x.Id).ToArray());

        var sortedByProbAsc = await serviceA.ListByRunAsync(new ListChurnPredictionsQuery(
            runAId,
            Page: 1,
            PageSize: 10,
            SortBy: ChurnPredictionSortFields.ChurnProbability,
            SortDirection: ChurnPredictionSortDirections.Asc));
        Assert.NotNull(sortedByProbAsc);
        Assert.Equal(2, sortedByProbAsc.TotalCount);
        Assert.Equal([predA2Id, predA1Id], sortedByProbAsc.Items.Select(x => x.Id).ToArray());

        var detailA1 = await serviceA.GetByIdAsync(runAId, predA1Id);
        Assert.NotNull(detailA1);
        Assert.Equal(predA1Id, detailA1.Id);
        Assert.Equal("SUB-A1", detailA1.Subscription.ExternalSubscriptionId);
        Assert.Equal("ACC-A1", detailA1.Subscription.Account.ExternalAccountId);

        // Tenant A cannot list or get Tenant B's run/predictions
        var crossList = await serviceA.ListByRunAsync(new ListChurnPredictionsQuery(runBId));
        Assert.Null(crossList);

        var crossDetail = await serviceA.GetByIdAsync(runBId, predB1Id);
        Assert.Null(crossDetail);
    }
}
