using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Interventions;
using ChurnIntelligence.Infrastructure.Tenancy;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class InterventionRecommendationPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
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
    public async Task InterventionRecommendationService_ShouldListGetById_IsolateTenants_AndScopeToRunOnPostgreSql()
    {
        Guid tenantAId;
        Guid tenantBId;
        Guid runA1Id;
        Guid runA2Id;
        Guid runBId;
        Guid recA1Id;
        Guid recA2Id;
        Guid recBId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var userA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-a@acme.io");
            var userB = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-b@beta.io");
            var tenantA = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userA.Id, "Tenant A", "tenant-a");
            var tenantB = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userB.Id, "Tenant B", "tenant-b");
            var mv = await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, "1.0.0-pg-ir");

            tenantAId = tenantA.TenantId;
            tenantBId = tenantB.TenantId;

            await using var dbA = _testDb.CreateDbContext(CreateContext(tenantAId));
            var accA = await PostgreSqlSeedHelper.CreateAccountAsync(dbA, tenantAId, "ACC-A");
            var subA = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbA, tenantAId, accA.Id, "SUB-A");
            var runA1 = await PostgreSqlSeedHelper.CreatePredictionRunAsync(dbA, tenantAId, mv.Id);
            var runA2 = await PostgreSqlSeedHelper.CreatePredictionRunAsync(dbA, tenantAId, mv.Id);
            var predA1 = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(dbA, tenantAId, runA1.Id, subA.Id);
            runA1Id = runA1.Id;
            runA2Id = runA2.Id;

            var now = DateTimeOffset.UtcNow;
            var recA2 = new InterventionRecommendation
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                ChurnPredictionId = predA1.Id,
                AssignedToUserId = userA.Id,
                RecommendationType = "csm_playbook",
                RuleCode = "RULE_2",
                PriorityRank = 2,
                TopKCutoffPct = 10.00m,
                Status = InterventionRecommendationStatuses.Pending,
                RuleContext = "{\"reason\":\"high_prob\"}",
                RecommendedAt = now,
                UpdatedAt = now
            };
            var recA1 = new InterventionRecommendation
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                ChurnPredictionId = predA1.Id,
                RecommendationType = "executive_outreach",
                RuleCode = "RULE_1",
                PriorityRank = 1,
                TopKCutoffPct = 5.00m,
                Status = InterventionRecommendationStatuses.InProgress,
                RecommendedAt = now,
                UpdatedAt = now
            };
            dbA.InterventionRecommendations.AddRange(recA2, recA1);
            await dbA.SaveChangesAsync();
            recA1Id = recA1.Id;
            recA2Id = recA2.Id;

            await using var dbB = _testDb.CreateDbContext(CreateContext(tenantBId));
            var accB = await PostgreSqlSeedHelper.CreateAccountAsync(dbB, tenantBId, "ACC-B");
            var subB = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbB, tenantBId, accB.Id, "SUB-B");
            var runB = await PostgreSqlSeedHelper.CreatePredictionRunAsync(dbB, tenantBId, mv.Id);
            var predB = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(dbB, tenantBId, runB.Id, subB.Id);
            runBId = runB.Id;

            var recB = new InterventionRecommendation
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantBId,
                ChurnPredictionId = predB.Id,
                RecommendationType = "executive_outreach",
                RuleCode = "RULE_B",
                PriorityRank = 1,
                Status = InterventionRecommendationStatuses.Pending,
                RecommendedAt = now,
                UpdatedAt = now
            };
            dbB.InterventionRecommendations.Add(recB);
            await dbB.SaveChangesAsync();
            recBId = recB.Id;
        }

        await using var queryDbA = _testDb.CreateDbContext(CreateContext(tenantAId));
        var serviceA = new InterventionRecommendationService(queryDbA, CreateContext(tenantAId));

        // Ordered list (PriorityRank ASC)
        var listA = await serviceA.ListByRunAsync(new ListInterventionRecommendationsQuery(runA1Id));
        Assert.NotNull(listA);
        Assert.Equal(2, listA.TotalCount);
        Assert.Equal([recA1Id, recA2Id], listA.Items.Select(x => x.Id).ToArray());
        Assert.Equal("SUB-A", listA.Items[0].Prediction.Subscription.ExternalSubscriptionId);
        Assert.Equal("ACC-A", listA.Items[0].Prediction.Subscription.Account.ExternalAccountId);

        // Status filter
        var filteredA = await serviceA.ListByRunAsync(new ListInterventionRecommendationsQuery(
            runA1Id,
            Status: InterventionRecommendationStatuses.Pending));
        Assert.NotNull(filteredA);
        Assert.Single(filteredA.Items);
        Assert.Equal(recA2Id, filteredA.Items[0].Id);

        // Single record retrieval
        var detailA = await serviceA.GetByIdAsync(runA1Id, recA1Id);
        Assert.NotNull(detailA);
        Assert.Equal(recA1Id, detailA.Id);

        // Wrong runId -> null
        Assert.Null(await serviceA.GetByIdAsync(runA2Id, recA1Id));

        // Tenant isolation: Tenant A cannot access Tenant B's run or recommendation
        Assert.Null(await serviceA.ListByRunAsync(new ListInterventionRecommendationsQuery(runBId)));
        Assert.Null(await serviceA.GetByIdAsync(runBId, recBId));
    }
}
