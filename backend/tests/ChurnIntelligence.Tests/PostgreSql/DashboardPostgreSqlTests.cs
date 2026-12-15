using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Dashboard;
using ChurnIntelligence.Infrastructure.Tenancy;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class DashboardPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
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
    public async Task GetSummaryAsync_ShouldReturnZeroCountsAndEmptyCollections_ForEmptyTenant()
    {
        Guid tenantId;
        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "empty-dash@acme.io");
            tenantId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Empty Co", "empty-co")).TenantId;
        }

        var ctx = CreateContext(tenantId, TenantRoles.Viewer);
        await using var db = _testDb.CreateDbContext(ctx);
        var service = new DashboardService(db, ctx);

        var summary = await service.GetSummaryAsync();

        Assert.Equal(tenantId, summary.TenantId);
        Assert.Equal(0, summary.TotalAccounts);
        Assert.Equal(0, summary.ActiveSubscriptions);
        Assert.Equal(0, summary.TotalPredictionRuns);
        Assert.Equal(0, summary.CompletedPredictionRuns);
        Assert.Equal(0, summary.OpenInterventions);
        Assert.Empty(summary.RecentPredictionRuns);
        Assert.Empty(summary.RecentOpenInterventions);
    }

    [Fact]
    public async Task GetSummaryAsync_ShouldAggregateProjectAndIsolateTenantsOnPostgreSql()
    {
        Guid tenantAId;
        Guid tenantBId;
        var now = DateTimeOffset.UtcNow;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var userA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "dash-a@acme.io");
            var userB = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "dash-b@beta.io");
            tenantAId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userA.Id, "Tenant A", "tenant-a")).TenantId;
            tenantBId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userB.Id, "Tenant B", "tenant-b")).TenantId;

            var model = new ModelVersion
            {
                Id = Guid.CreateVersion7(),
                Version = "v2.1.0",
                ModelName = "churn_gb_prod",
                ConfigurationKey = "default",
                TargetName = "churn_365d",
                CalibrationMethod = "sigmoid",
                Scenario = "baseline",
                ArtifactLocation = "artifacts/v2.joblib",
                ArtifactSha256 = new string('b', 64),
                ObservationDate = new DateOnly(2025, 1, 1),
                DatasetCutoffDate = new DateOnly(2025, 1, 1),
                ValidationStatus = "validated",
                IsActive = true,
                FeatureSchema = "[]",
                ModelParameters = "{}",
                CreatedAt = now
            };
            setupDb.ModelVersions.Add(model);
            await setupDb.SaveChangesAsync();

            // Seed Tenant A
            await using (var dbA = _testDb.CreateDbContext(CreateContext(tenantAId)))
            {
                var accNamed = new Account
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantAId,
                    ExternalAccountId = "EXT-A1",
                    AccountName = "Acme Named Corp",
                    Segment = "Enterprise",
                    AcquisitionChannel = "organic",
                    AccountCreatedDate = new DateOnly(2024, 1, 1),
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var accFallback = new Account
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantAId,
                    ExternalAccountId = "EXT-A2",
                    AccountName = null,
                    Segment = "SMB",
                    AcquisitionChannel = "outbound",
                    AccountCreatedDate = new DateOnly(2024, 2, 1),
                    CreatedAt = now,
                    UpdatedAt = now
                };
                dbA.Accounts.AddRange(accNamed, accFallback);

                var subActive1 = new Subscription
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantAId,
                    AccountId = accNamed.Id,
                    ExternalSubscriptionId = "SUB-A1",
                    PlanName = "Enterprise",
                    Status = SubscriptionStatuses.Active,
                    MrrAmount = 1200m,
                    SubscriptionStartDate = new DateOnly(2024, 1, 1),
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var subActive2 = new Subscription
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantAId,
                    AccountId = accFallback.Id,
                    ExternalSubscriptionId = "SUB-A2",
                    PlanName = "Pro",
                    Status = SubscriptionStatuses.Active,
                    MrrAmount = 250m,
                    SubscriptionStartDate = new DateOnly(2024, 2, 1),
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var subCancelled = new Subscription
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantAId,
                    AccountId = accFallback.Id,
                    ExternalSubscriptionId = "SUB-A3",
                    PlanName = "Starter",
                    Status = SubscriptionStatuses.Cancelled,
                    MrrAmount = 49m,
                    SubscriptionStartDate = new DateOnly(2024, 2, 1),
                    SubscriptionEndDate = new DateOnly(2024, 5, 1),
                    CreatedAt = now,
                    UpdatedAt = now
                };
                dbA.Subscriptions.AddRange(subActive1, subActive2, subCancelled);

                var runOlder = new PredictionRun
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantAId,
                    ModelVersionId = model.Id,
                    RunType = "historical_simulation",
                    ObservationDate = new DateOnly(2025, 1, 1),
                    Status = "completed",
                    TotalScored = 2,
                    CreatedAt = now.AddHours(-3),
                    CompletedAt = now.AddHours(-2)
                };
                var runNewer = new PredictionRun
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantAId,
                    ModelVersionId = model.Id,
                    RunType = "historical_simulation",
                    ObservationDate = new DateOnly(2025, 2, 1),
                    Status = "failed",
                    TotalScored = 0,
                    CreatedAt = now.AddMinutes(-15)
                };
                dbA.PredictionRuns.AddRange(runOlder, runNewer);

                var pred1 = new ChurnPrediction
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantAId,
                    PredictionRunId = runOlder.Id,
                    SubscriptionId = subActive1.Id,
                    ChurnProbability = 0.78m,
                    RankPosition = 1,
                    InputFeatures = """{"segment":"SMB","acquisition_channel":"organic","account_age_days_at_t0":120,"subscription_tenure_days_at_t0":45,"subscription_start_month":2,"plan_name":"Growth"}""",
                    ScoredAt = now
                };
                var pred2 = new ChurnPrediction
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantAId,
                    PredictionRunId = runOlder.Id,
                    SubscriptionId = subActive2.Id,
                    ChurnProbability = 0.61m,
                    RankPosition = 2,
                    InputFeatures = """{"segment":"SMB","acquisition_channel":"organic","account_age_days_at_t0":120,"subscription_tenure_days_at_t0":45,"subscription_start_month":2,"plan_name":"Growth"}""",
                    ScoredAt = now
                };
                var pred3 = new ChurnPrediction
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantAId,
                    PredictionRunId = runOlder.Id,
                    SubscriptionId = subCancelled.Id,
                    ChurnProbability = 0.25m,
                    RankPosition = 3,
                    InputFeatures = """{"segment":"SMB","acquisition_channel":"organic","account_age_days_at_t0":120,"subscription_tenure_days_at_t0":45,"subscription_start_month":2,"plan_name":"Growth"}""",
                    ScoredAt = now
                };
                dbA.ChurnPredictions.AddRange(pred1, pred2, pred3);

                dbA.InterventionRecommendations.AddRange(
                    new InterventionRecommendation
                    {
                        Id = Guid.CreateVersion7(),
                        TenantId = tenantAId,
                        ChurnPredictionId = pred1.Id,
                        RecommendationType = "executive_outreach",
                        RuleCode = "TOP_K_PRIORITY",
                        PriorityRank = 1,
                        Status = InterventionRecommendationStatuses.Pending,
                        RecommendedAt = now.AddMinutes(-20),
                        UpdatedAt = now
                    },
                    new InterventionRecommendation
                    {
                        Id = Guid.CreateVersion7(),
                        TenantId = tenantAId,
                        ChurnPredictionId = pred2.Id,
                        RecommendationType = "csm_check_in",
                        RuleCode = "TOP_K_PRIORITY",
                        PriorityRank = 2,
                        Status = InterventionRecommendationStatuses.InProgress,
                        RecommendedAt = now.AddMinutes(-5),
                        UpdatedAt = now
                    },
                    new InterventionRecommendation
                    {
                        Id = Guid.CreateVersion7(),
                        TenantId = tenantAId,
                        ChurnPredictionId = pred3.Id,
                        RecommendationType = "discount_offer",
                        RuleCode = "TOP_K_PRIORITY",
                        PriorityRank = 3,
                        Status = InterventionRecommendationStatuses.Completed,
                        RecommendedAt = now,
                        UpdatedAt = now
                    });

                await dbA.SaveChangesAsync();
            }

            // Seed Tenant B (must be isolated from Tenant A)
            await using (var dbB = _testDb.CreateDbContext(CreateContext(tenantBId)))
            {
                var accB = new Account
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantBId,
                    ExternalAccountId = "EXT-B1",
                    AccountName = "Beta Isolated",
                    Segment = "Enterprise",
                    AcquisitionChannel = "organic",
                    AccountCreatedDate = new DateOnly(2024, 3, 1),
                    CreatedAt = now,
                    UpdatedAt = now
                };
                dbB.Accounts.Add(accB);
                dbB.Subscriptions.Add(new Subscription
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantBId,
                    AccountId = accB.Id,
                    ExternalSubscriptionId = "SUB-B1",
                    PlanName = "Enterprise",
                    Status = SubscriptionStatuses.Active,
                    MrrAmount = 999m,
                    SubscriptionStartDate = new DateOnly(2024, 3, 1),
                    CreatedAt = now,
                    UpdatedAt = now
                });
                await dbB.SaveChangesAsync();
            }
        }

        var ctxA = CreateContext(tenantAId);
        await using var queryDbA = _testDb.CreateDbContext(ctxA);
        var serviceA = new DashboardService(queryDbA, ctxA);

        var summary = await serviceA.GetSummaryAsync();

        Assert.Equal(tenantAId, summary.TenantId);
        Assert.Equal(2, summary.TotalAccounts);
        Assert.Equal(2, summary.ActiveSubscriptions);
        Assert.Equal(2, summary.TotalPredictionRuns);
        Assert.Equal(1, summary.CompletedPredictionRuns);
        Assert.Equal(2, summary.OpenInterventions);

        Assert.Equal(2, summary.RecentPredictionRuns.Count);
        Assert.Equal("failed", summary.RecentPredictionRuns[0].Status);
        Assert.Equal("v2.1.0", summary.RecentPredictionRuns[0].ModelVersion);
        Assert.Equal("churn_gb_prod", summary.RecentPredictionRuns[0].ModelName);
        Assert.Equal("completed", summary.RecentPredictionRuns[1].Status);

        Assert.Equal(2, summary.RecentOpenInterventions.Count);
        // Ordered by RecommendedAt desc: pred2 (InProgress, -5m, null AccountName -> ExternalAccountId) then pred1 (Pending, -20m, AccountName)
        Assert.Equal("EXT-A2", summary.RecentOpenInterventions[0].AccountDisplayName);
        Assert.Equal(InterventionRecommendationStatuses.InProgress, summary.RecentOpenInterventions[0].Status);
        Assert.Equal("Acme Named Corp", summary.RecentOpenInterventions[1].AccountDisplayName);
        Assert.Equal(InterventionRecommendationStatuses.Pending, summary.RecentOpenInterventions[1].Status);
    }
}
