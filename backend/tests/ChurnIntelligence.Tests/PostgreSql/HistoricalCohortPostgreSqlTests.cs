using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.PredictionRuns;
using ChurnIntelligence.Infrastructure.Tenancy;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class HistoricalCohortPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
{
    private static readonly DateOnly ObservationDate = new(2024, 12, 31);
    private static readonly DateOnly DatasetCutoffDate = new(2025, 12, 31);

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

    private static ModelVersion BuildModelVersion(string version, bool isActive) => new()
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
        ObservationDate = ObservationDate,
        DatasetCutoffDate = DatasetCutoffDate,
        ValidationStatus = "prototype_historical_demo_candidate",
        IsActive = isActive,
        FeatureSchema = "{}",
        ModelParameters = "{}",
        CreatedAt = DateTimeOffset.UtcNow
    };

    [Fact]
    public async Task PrepareHistoricalCohortAsync_ShouldEnforceCohortRules_Features_AndTenantIsolation_OnPostgreSql()
    {
        Guid tenantAId;
        Guid tenantBId;
        Guid activeModelId;

        Guid subStartOnT0Id;
        Guid subCancelledAfterT0Id;
        Guid subMidMarketActiveId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var userA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "cohort-a@acme.io");
            var userB = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "cohort-b@beta.io");
            var tenantA = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userA.Id, "Cohort Tenant A", "cohort-tenant-a");
            var tenantB = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userB.Id, "Cohort Tenant B", "cohort-tenant-b");

            tenantAId = tenantA.TenantId;
            tenantBId = tenantB.TenantId;

            var activeModel = BuildModelVersion("1.0.0-prototype", isActive: true);
            activeModelId = activeModel.Id;
            setupDb.ModelVersions.Add(activeModel);
            await setupDb.SaveChangesAsync();
        }

        await using (var dbA = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var now = DateTimeOffset.UtcNow;

            var accEnterprise = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                ExternalAccountId = "A-ENT-1",
                Segment = "enterprise",
                AcquisitionChannel = "referral",
                AccountCreatedDate = new DateOnly(2023, 1, 1), // 730 days before 2024-12-31
                CreatedAt = now,
                UpdatedAt = now
            };

            var accSmb = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                ExternalAccountId = "A-SMB-1",
                Segment = "SMB",
                AcquisitionChannel = "organic",
                AccountCreatedDate = new DateOnly(2024, 12, 31), // 0 days at T0
                CreatedAt = now,
                UpdatedAt = now
            };

            var accMidMarket = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                ExternalAccountId = "A-MM-1",
                Segment = "mid_market",
                AcquisitionChannel = "paid_search",
                AccountCreatedDate = new DateOnly(2024, 6, 15), // 199 days before 2024-12-31
                CreatedAt = now,
                UpdatedAt = now
            };

            dbA.Accounts.AddRange(accEnterprise, accSmb, accMidMarket);

            // 1. Eligible: SubscriptionStartDate == T0 (tenure = 0, month = 12)
            var subStartOnT0 = new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                AccountId = accSmb.Id,
                ExternalSubscriptionId = "S-START-T0",
                PlanName = "Growth",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 199m,
                SubscriptionStartDate = new DateOnly(2024, 12, 31),
                SubscriptionEndDate = null,
                CreatedAt = now,
                UpdatedAt = now
            };
            subStartOnT0Id = subStartOnT0.Id;

            // 2. Eligible: SubscriptionEndDate > T0 AND Status == cancelled (must be included, no status filtering)
            var subCancelledAfterT0 = new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                AccountId = accEnterprise.Id,
                ExternalSubscriptionId = "S-CANCELLED-AFTER-T0",
                PlanName = "Growth",
                Status = SubscriptionStatuses.Cancelled,
                MrrAmount = 499m,
                SubscriptionStartDate = new DateOnly(2023, 10, 8), // 450 days before 2024-12-31
                SubscriptionEndDate = new DateOnly(2025, 3, 15),
                CreatedAt = now,
                UpdatedAt = now
            };
            subCancelledAfterT0Id = subCancelledAfterT0.Id;

            // 3. Eligible: Active mid_market subscription
            var subMidMarketActive = new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                AccountId = accMidMarket.Id,
                ExternalSubscriptionId = "S-MM-ACTIVE",
                PlanName = "Growth",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 299m,
                SubscriptionStartDate = new DateOnly(2024, 7, 1), // 183 days before 2024-12-31
                SubscriptionEndDate = null,
                CreatedAt = now,
                UpdatedAt = now
            };
            subMidMarketActiveId = subMidMarketActive.Id;

            // 4. Excluded: SubscriptionEndDate == T0
            var subEndedOnT0 = new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                AccountId = accEnterprise.Id,
                ExternalSubscriptionId = "S-ENDED-T0",
                PlanName = "Growth",
                Status = SubscriptionStatuses.Cancelled,
                MrrAmount = 499m,
                SubscriptionStartDate = new DateOnly(2024, 1, 1),
                SubscriptionEndDate = new DateOnly(2024, 12, 31),
                CreatedAt = now,
                UpdatedAt = now
            };

            // 5. Excluded: SubscriptionStartDate > T0
            var subStartedAfterT0 = new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantAId,
                AccountId = accSmb.Id,
                ExternalSubscriptionId = "S-AFTER-T0",
                PlanName = "Growth",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 99m,
                SubscriptionStartDate = new DateOnly(2025, 1, 1),
                SubscriptionEndDate = null,
                CreatedAt = now,
                UpdatedAt = now
            };

            dbA.Subscriptions.AddRange(
                subStartOnT0,
                subCancelledAfterT0,
                subMidMarketActive,
                subEndedOnT0,
                subStartedAfterT0);

            await dbA.SaveChangesAsync();
        }

        // Seed Tenant B with an eligible subscription that must NEVER be seen by Tenant A
        await using (var dbB = _testDb.CreateDbContext(CreateContext(tenantBId)))
        {
            var accB = await PostgreSqlSeedHelper.CreateAccountAsync(
                dbB,
                tenantBId,
                externalAccountId: "B-ENT-1",
                segment: "enterprise",
                acquisitionChannel: "referral");
            await PostgreSqlSeedHelper.CreateSubscriptionAsync(
                dbB,
                tenantBId,
                accB.Id,
                externalSubscriptionId: "S-TENANT-B",
                planName: "Growth");
        }

        await using var queryDbA = _testDb.CreateDbContext(CreateContext(tenantAId));
        var serviceA = new HistoricalCohortService(queryDbA, CreateContext(tenantAId));

        var result = await serviceA.PrepareHistoricalCohortAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(HistoricalCohortFailureReason.None, result.FailureReason);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(activeModelId, result.ModelVersionId);
        Assert.NotNull(result.Summary);

        Assert.Equal("1.0.0-prototype", result.Summary.ModelVersion);
        Assert.Equal(ObservationDate, result.Summary.ObservationDate);
        Assert.Equal(DatasetCutoffDate, result.Summary.DatasetCutoffDate);
        Assert.Equal(5, result.Summary.TotalSubscriptions);
        Assert.Equal(3, result.Summary.EligibleSubscriptions);
        Assert.Equal(1, result.Summary.ExcludedStartedAfterObservationDate);
        Assert.Equal(1, result.Summary.ExcludedEndedOnOrBeforeObservationDate);
        Assert.Equal(3, result.Summary.PreparedRecordCount);

        // Partition check
        Assert.Equal(
            result.Summary.TotalSubscriptions,
            result.Summary.EligibleSubscriptions
            + result.Summary.ExcludedStartedAfterObservationDate
            + result.Summary.ExcludedEndedOnOrBeforeObservationDate);

        // Deterministic ordering by SubscriptionId ascending
        var expectedOrder = new[] { subStartOnT0Id, subCancelledAfterT0Id, subMidMarketActiveId }
            .OrderBy(id => id)
            .ToArray();
        Assert.Equal(expectedOrder, result.Records.Select(r => r.SubscriptionId).ToArray());

        var byId = result.Records.ToDictionary(r => r.SubscriptionId);

        var startOnT0Record = byId[subStartOnT0Id];
        Assert.Equal("SMB", startOnT0Record.Segment);
        Assert.Equal("organic", startOnT0Record.AcquisitionChannel);
        Assert.Equal(0, startOnT0Record.AccountAgeDaysAtT0);
        Assert.Equal(0, startOnT0Record.SubscriptionTenureDaysAtT0);
        Assert.Equal(12, startOnT0Record.SubscriptionStartMonth);
        Assert.Equal("Growth", startOnT0Record.PlanName);

        var cancelledAfterT0Record = byId[subCancelledAfterT0Id];
        Assert.Equal("enterprise", cancelledAfterT0Record.Segment);
        Assert.Equal("referral", cancelledAfterT0Record.AcquisitionChannel);
        Assert.Equal(730, cancelledAfterT0Record.AccountAgeDaysAtT0);
        Assert.Equal(450, cancelledAfterT0Record.SubscriptionTenureDaysAtT0);
        Assert.Equal(10, cancelledAfterT0Record.SubscriptionStartMonth);
        Assert.Equal("Growth", cancelledAfterT0Record.PlanName);

        var midMarketRecord = byId[subMidMarketActiveId];
        Assert.Equal("mid_market", midMarketRecord.Segment);
        Assert.Equal("paid_search", midMarketRecord.AcquisitionChannel);
        Assert.Equal(199, midMarketRecord.AccountAgeDaysAtT0);
        Assert.Equal(183, midMarketRecord.SubscriptionTenureDaysAtT0);
        Assert.Equal(7, midMarketRecord.SubscriptionStartMonth);
        Assert.Equal("Growth", midMarketRecord.PlanName);
    }

    [Fact]
    public async Task PrepareHistoricalCohortAsync_ShouldReturnFailure_WhenNoActiveModelExists_OrMultipleActiveModelsExist()
    {
        Guid tenantId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "model-state@acme.io");
            var tenant = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Model State Tenant", "model-state-tenant");
            tenantId = tenant.TenantId;

            setupDb.ModelVersions.Add(BuildModelVersion("1.0.0-inactive", isActive: false));
            await setupDb.SaveChangesAsync();
        }

        await using (var queryDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var service = new HistoricalCohortService(queryDb, CreateContext(tenantId));
            var noActiveResult = await service.PrepareHistoricalCohortAsync();

            Assert.False(noActiveResult.Succeeded);
            Assert.Equal(HistoricalCohortFailureReason.ActiveModelNotFound, noActiveResult.FailureReason);
            Assert.Null(noActiveResult.ModelVersionId);
            Assert.Null(noActiveResult.Summary);
            Assert.Empty(noActiveResult.Records);
        }

        await using (var setupDb = _testDb.CreateDbContext())
        {
            setupDb.ModelVersions.AddRange(
                BuildModelVersion("1.0.0-active-a", isActive: true),
                BuildModelVersion("1.0.1-active-b", isActive: true));
            await setupDb.SaveChangesAsync();
        }

        await using (var queryDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var service = new HistoricalCohortService(queryDb, CreateContext(tenantId));
            var multipleActiveResult = await service.PrepareHistoricalCohortAsync();

            Assert.False(multipleActiveResult.Succeeded);
            Assert.Equal(HistoricalCohortFailureReason.MultipleActiveModelsFound, multipleActiveResult.FailureReason);
            Assert.Null(multipleActiveResult.ModelVersionId);
            Assert.Null(multipleActiveResult.Summary);
            Assert.Empty(multipleActiveResult.Records);
        }
    }

    [Fact]
    public async Task PrepareHistoricalCohortAsync_ShouldThrowDataIntegrityError_WhenAccountAgeIsNegative()
    {
        Guid tenantId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "neg-age@acme.io");
            var tenant = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Neg Age Tenant", "neg-age-tenant");
            tenantId = tenant.TenantId;

            setupDb.ModelVersions.Add(BuildModelVersion("1.0.0-prototype", isActive: true));
            await setupDb.SaveChangesAsync();
        }

        await using (var db = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var now = DateTimeOffset.UtcNow;
            var account = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                ExternalAccountId = "A-FUTURE",
                Segment = "SMB",
                AcquisitionChannel = "organic",
                AccountCreatedDate = new DateOnly(2025, 1, 15), // After ObservationDate (2024-12-31)
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Accounts.Add(account);

            db.Subscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                AccountId = account.Id,
                ExternalSubscriptionId = "S-VALID-T0",
                PlanName = "Growth",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 199m,
                SubscriptionStartDate = new DateOnly(2024, 6, 1),
                CreatedAt = now,
                UpdatedAt = now
            });

            await db.SaveChangesAsync();
        }

        await using var queryDb = _testDb.CreateDbContext(CreateContext(tenantId));
        var service = new HistoricalCohortService(queryDb, CreateContext(tenantId));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.PrepareHistoricalCohortAsync());
        Assert.Contains("Negative account age at T0", ex.Message);
    }
}
