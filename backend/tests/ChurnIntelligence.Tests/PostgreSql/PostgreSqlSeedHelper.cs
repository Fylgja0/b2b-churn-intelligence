using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Infrastructure.Identity;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;

namespace ChurnIntelligence.Tests.PostgreSql;

internal static class PostgreSqlSeedHelper
{
    public static async Task<AppUser> CreateUserAsync(
        AppDbContext db,
        string email)
    {
        var user = new AppUser
        {
            Id = Guid.CreateVersion7(),
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            EmailConfirmed = true,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            ConcurrencyStamp = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTimeOffset.UtcNow
        };

        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    public static async Task<ProvisionedTenant> ProvisionTenantAsync(
        AppDbContext db,
        Guid ownerUserId,
        string name,
        string slug)
    {
        var service = new TenantProvisioningService(db, TimeProvider.System);
        var result = await service.CreateTenantAsync(new CreateTenantCommand(ownerUserId, name, slug));
        if (!result.Succeeded || result.Tenant is null)
        {
            throw new InvalidOperationException($"Failed to provision test tenant '{slug}'.");
        }

        return result.Tenant;
    }

    public static async Task<Account> CreateAccountAsync(
        AppDbContext db,
        Guid tenantId,
        string externalAccountId = "ACC-001",
        string segment = "SMB",
        string acquisitionChannel = "organic")
    {
        var now = DateTimeOffset.UtcNow;
        var account = new Account
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ExternalAccountId = externalAccountId,
            AccountName = $"Account {externalAccountId}",
            Segment = segment,
            AcquisitionChannel = acquisitionChannel,
            AccountCreatedDate = new DateOnly(2024, 1, 1),
            CreatedAt = now,
            UpdatedAt = now
        };

        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        return account;
    }

    public static async Task<Subscription> CreateSubscriptionAsync(
        AppDbContext db,
        Guid tenantId,
        Guid accountId,
        string externalSubscriptionId = "SUB-001",
        string planName = "Growth",
        string status = SubscriptionStatuses.Active,
        decimal mrrAmount = 199.00m,
        int? seats = 5)
    {
        var now = DateTimeOffset.UtcNow;
        var subscription = new Subscription
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            AccountId = accountId,
            ExternalSubscriptionId = externalSubscriptionId,
            PlanName = planName,
            Status = status,
            MrrAmount = mrrAmount,
            Seats = seats,
            SubscriptionStartDate = new DateOnly(2024, 2, 1),
            CreatedAt = now,
            UpdatedAt = now
        };

        db.Subscriptions.Add(subscription);
        await db.SaveChangesAsync();
        return subscription;
    }

    public static async Task<ModelVersion> CreateModelVersionAsync(
        AppDbContext db,
        string version = "1.0.0-prototype",
        string targetName = "target_churn_365d",
        string validationStatus = "validated",
        bool isActive = true)
    {
        var model = new ModelVersion
        {
            Id = Guid.CreateVersion7(),
            Version = version,
            ModelName = "gradient_boosting",
            ConfigurationKey = "balanced_gb_region_excluded",
            TargetName = targetName,
            CalibrationMethod = "sigmoid",
            Scenario = "region_excluded",
            ArtifactLocation = "ml/artifacts/models/final/model.joblib",
            ArtifactSha256 = new string('a', 64),
            ObservationDate = new DateOnly(2024, 12, 31),
            DatasetCutoffDate = new DateOnly(2025, 12, 31),
            ValidationStatus = validationStatus,
            IsActive = isActive,
            FeatureSchema = "{\"features\":[\"segment\",\"acquisition_channel\",\"account_age_days_at_t0\",\"subscription_tenure_days_at_t0\",\"subscription_start_month\",\"plan_name\"]}",
            ModelParameters = "{\"n_estimators\":100}",
            CreatedAt = DateTimeOffset.UtcNow
        };

        db.ModelVersions.Add(model);
        await db.SaveChangesAsync();
        return model;
    }

    public static async Task<PredictionRun> CreatePredictionRunAsync(
        AppDbContext db,
        Guid tenantId,
        Guid modelVersionId,
        Guid? initiatedByUserId = null,
        DateOnly? observationDate = null)
    {
        var now = DateTimeOffset.UtcNow;
        var run = new PredictionRun
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ModelVersionId = modelVersionId,
            InitiatedByUserId = initiatedByUserId,
            RunType = "historical_simulation",
            ObservationDate = observationDate ?? new DateOnly(2024, 12, 31),
            Status = "completed",
            TotalScored = 1,
            StartedAt = now,
            CompletedAt = now,
            CreatedAt = now
        };

        db.PredictionRuns.Add(run);
        await db.SaveChangesAsync();
        return run;
    }

    public static async Task<ChurnPrediction> CreateChurnPredictionAsync(
        AppDbContext db,
        Guid tenantId,
        Guid predictionRunId,
        Guid subscriptionId,
        decimal probability = 0.420000m,
        int rankPosition = 1)
    {
        var now = DateTimeOffset.UtcNow;
        var prediction = new ChurnPrediction
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            PredictionRunId = predictionRunId,
            SubscriptionId = subscriptionId,
            ChurnProbability = probability,
            RankPosition = rankPosition,
            InputFeatures = """{"segment":"SMB","acquisition_channel":"organic","account_age_days_at_t0":120,"subscription_tenure_days_at_t0":45,"subscription_start_month":2,"plan_name":"Growth"}""",
            ScoredAt = now,
            CreatedAt = now
        };

        db.ChurnPredictions.Add(prediction);
        await db.SaveChangesAsync();
        return prediction;
    }

    public static async Task<InterventionEvent> CreateInterventionEventAsync(
        AppDbContext db,
        Guid tenantId,
        Guid subscriptionId,
        Guid? actorUserId = null)
    {
        var now = DateTimeOffset.UtcNow;
        var ev = new InterventionEvent
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            RecommendationId = null,
            SubscriptionId = subscriptionId,
            ActorUserId = actorUserId,
            EventType = "created",
            Channel = "system",
            OccurredAt = now,
            CreatedAt = now
        };

        db.InterventionEvents.Add(ev);
        await db.SaveChangesAsync();
        return ev;
    }
}
