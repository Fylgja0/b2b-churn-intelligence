using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Tenancy;
using Npgsql;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class CheckConstraintPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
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

    private static TenantContext CreateContext(Guid tenantId)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, TenantRoles.Owner);
        return ctx;
    }

    private async Task<(Guid TenantId, Guid UserId, Guid AccountId, Guid SubscriptionId, Guid PredictionRunId)> SeedBaselineAsync()
    {
        await using var db = _testDb.CreateDbContext();
        var user = await PostgreSqlSeedHelper.CreateUserAsync(db, "owner@acme.io");
        var tenant = await PostgreSqlSeedHelper.ProvisionTenantAsync(db, user.Id, "Acme", "acme");

        await using var scopedDb = _testDb.CreateDbContext(CreateContext(tenant.TenantId));
        var account = await PostgreSqlSeedHelper.CreateAccountAsync(scopedDb, tenant.TenantId, "ACC-BASE");
        var subscription = await PostgreSqlSeedHelper.CreateSubscriptionAsync(scopedDb, tenant.TenantId, account.Id, "SUB-BASE");
        var model = await PostgreSqlSeedHelper.CreateModelVersionAsync(scopedDb);
        var run = await PostgreSqlSeedHelper.CreatePredictionRunAsync(scopedDb, tenant.TenantId, model.Id, user.Id);

        return (tenant.TenantId, user.Id, account.Id, subscription.Id, run.Id);
    }

    [Theory]
    [InlineData("   ", "SMB", "organic", "ck_accounts_external_id_nonempty")]
    [InlineData("ACC-1", "   ", "organic", "ck_accounts_segment_nonempty")]
    [InlineData("ACC-1", "SMB", "   ", "ck_accounts_channel_nonempty")]
    public async Task Account_CheckConstraints_ShouldReturn23514(
        string externalId,
        string segment,
        string channel,
        string expectedConstraint)
    {
        var (tenantId, _, _, _, _) = await SeedBaselineAsync();
        await using var db = _testDb.CreateDbContext(CreateContext(tenantId));

        await PostgresExceptionAssertions.AssertConstraintViolationAsync(
            () => PostgreSqlSeedHelper.CreateAccountAsync(db, tenantId, externalId, segment, channel),
            PostgresErrorCodes.CheckViolation,
            expectedConstraint);
    }

    [Fact]
    public async Task Subscription_CheckConstraints_ShouldReturn23514()
    {
        var (tenantId, _, accountId, _, _) = await SeedBaselineAsync();

        // 1) ck_subscriptions_mrr_nonneg
        await using (var db1 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => PostgreSqlSeedHelper.CreateSubscriptionAsync(db1, tenantId, accountId, "S-MRR", mrrAmount: -1m),
                PostgresErrorCodes.CheckViolation,
                "ck_subscriptions_mrr_nonneg");
        }

        // 2) ck_subscriptions_seats_positive
        await using (var db2 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => PostgreSqlSeedHelper.CreateSubscriptionAsync(db2, tenantId, accountId, "S-SEATS", seats: 0),
                PostgresErrorCodes.CheckViolation,
                "ck_subscriptions_seats_positive");
        }

        // 3) ck_subscriptions_dates_order
        await using (var db3 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var now = DateTimeOffset.UtcNow;
            db3.Subscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                AccountId = accountId,
                ExternalSubscriptionId = "S-DATES",
                PlanName = "Growth",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 100m,
                Seats = 1,
                SubscriptionStartDate = new DateOnly(2024, 5, 10),
                SubscriptionEndDate = new DateOnly(2024, 5, 1),
                CreatedAt = now,
                UpdatedAt = now
            });

            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => db3.SaveChangesAsync(),
                PostgresErrorCodes.CheckViolation,
                "ck_subscriptions_dates_order");
        }

        // 4) ck_subscriptions_status
        await using (var db4 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => PostgreSqlSeedHelper.CreateSubscriptionAsync(db4, tenantId, accountId, "S-STATUS", status: "invalid"),
                PostgresErrorCodes.CheckViolation,
                "ck_subscriptions_status");
        }
    }

    [Fact]
    public async Task ChurnPrediction_CheckConstraints_ShouldReturn23514()
    {
        var (tenantId, _, _, subscriptionId, runId) = await SeedBaselineAsync();
        const string validFeatures = """{"segment":"SMB","acquisition_channel":"organic","account_age_days_at_t0":120,"subscription_tenure_days_at_t0":45,"subscription_start_month":2,"plan_name":"Growth"}""";
        var now = DateTimeOffset.UtcNow;

        // 1) ck_churn_predictions_prob_range
        await using (var db1 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            db1.ChurnPredictions.Add(new ChurnPrediction
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                PredictionRunId = runId,
                SubscriptionId = subscriptionId,
                ChurnProbability = 1.500000m,
                RankPosition = 1,
                InputFeatures = validFeatures,
                ScoredAt = now,
                CreatedAt = now
            });
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => db1.SaveChangesAsync(),
                PostgresErrorCodes.CheckViolation,
                "ck_churn_predictions_prob_range");
        }

        // 2) ck_churn_predictions_rank_positive
        await using (var db2 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            db2.ChurnPredictions.Add(new ChurnPrediction
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                PredictionRunId = runId,
                SubscriptionId = subscriptionId,
                ChurnProbability = 0.500000m,
                RankPosition = 0,
                InputFeatures = validFeatures,
                ScoredAt = now,
                CreatedAt = now
            });
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => db2.SaveChangesAsync(),
                PostgresErrorCodes.CheckViolation,
                "ck_churn_predictions_rank_positive");
        }

        // 3) ck_churn_predictions_features_object (JSON array instead of object)
        await using (var db3 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            db3.ChurnPredictions.Add(new ChurnPrediction
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                PredictionRunId = runId,
                SubscriptionId = subscriptionId,
                ChurnProbability = 0.500000m,
                RankPosition = 1,
                InputFeatures = "[]",
                ScoredAt = now,
                CreatedAt = now
            });
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => db3.SaveChangesAsync(),
                PostgresErrorCodes.CheckViolation,
                "ck_churn_predictions_features_object");
        }

        // 4) ck_churn_predictions_required_features (missing plan_name)
        await using (var db4 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            db4.ChurnPredictions.Add(new ChurnPrediction
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                PredictionRunId = runId,
                SubscriptionId = subscriptionId,
                ChurnProbability = 0.500000m,
                RankPosition = 1,
                InputFeatures = """{"segment":"SMB","acquisition_channel":"organic","account_age_days_at_t0":120,"subscription_tenure_days_at_t0":45,"subscription_start_month":2}""",
                ScoredAt = now,
                CreatedAt = now
            });
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => db4.SaveChangesAsync(),
                PostgresErrorCodes.CheckViolation,
                "ck_churn_predictions_required_features");
        }
    }

    [Fact]
    public async Task InterventionEvent_CheckConstraints_ShouldReturn23514()
    {
        var (tenantId, userId, _, subscriptionId, _) = await SeedBaselineAsync();
        var now = DateTimeOffset.UtcNow;

        // 1) ck_intervention_events_target_consistency (both null)
        await using (var db1 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            db1.InterventionEvents.Add(new InterventionEvent
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                RecommendationId = null,
                SubscriptionId = null,
                ActorUserId = userId,
                EventType = "created",
                Channel = "system",
                OccurredAt = now,
                CreatedAt = now
            });
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => db1.SaveChangesAsync(),
                PostgresErrorCodes.CheckViolation,
                "ck_intervention_events_target_consistency");
        }

        // 2) ck_intervention_events_type
        await using (var db2 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            db2.InterventionEvents.Add(new InterventionEvent
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                RecommendationId = null,
                SubscriptionId = subscriptionId,
                ActorUserId = userId,
                EventType = "invalid_event_type",
                Channel = "system",
                OccurredAt = now,
                CreatedAt = now
            });
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => db2.SaveChangesAsync(),
                PostgresErrorCodes.CheckViolation,
                "ck_intervention_events_type");
        }

        // 3) ck_intervention_events_channel
        await using (var db3 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            db3.InterventionEvents.Add(new InterventionEvent
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                RecommendationId = null,
                SubscriptionId = subscriptionId,
                ActorUserId = userId,
                EventType = "created",
                Channel = "invalid_channel",
                OccurredAt = now,
                CreatedAt = now
            });
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => db3.SaveChangesAsync(),
                PostgresErrorCodes.CheckViolation,
                "ck_intervention_events_channel");
        }
    }
}
