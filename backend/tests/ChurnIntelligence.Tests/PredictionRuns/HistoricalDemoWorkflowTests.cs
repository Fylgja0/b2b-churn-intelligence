using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Application.Abstractions.MlInference;
using ChurnIntelligence.Application.Abstractions.PredictionOutcomes;
using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Domain.Modeling;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Interventions;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.PredictionOutcomes;
using ChurnIntelligence.Infrastructure.PredictionRuns;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChurnIntelligence.Tests.PredictionRuns;

public sealed class HistoricalDemoWorkflowTests
{
    private const string PrototypeVersion = "1.0.0-prototype";
    private const string PrototypeValidationStatus = "prototype_historical_demo_candidate";
    private static readonly string ValidSha = new('a', 64);

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "ChurnIntelligence.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FakeInferenceClient(
        Func<IReadOnlyList<ChurnInferenceRecord>, CancellationToken, Task<ChurnInferenceResponse>> handler)
        : IChurnInferenceClient
    {
        public Task<ChurnInferenceResponse> PredictAsync(
            IReadOnlyList<ChurnInferenceRecord> records,
            CancellationToken cancellationToken = default) =>
            handler(records, cancellationToken);
    }

    private static AppDbContext CreateInMemoryDb(string name, ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(name)
            .Options;
        return new AppDbContext(options, tenantContext);
    }

    private static ITenantContext CreateTenantContext(Guid tenantId, string role = TenantRoles.Owner)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, role);
        return ctx;
    }

    private static ModelVersion BuildModelVersion(
        string version,
        string validationStatus,
        bool isActive) => new()
    {
        Id = Guid.CreateVersion7(),
        Version = version,
        ModelName = "gradient_boosting",
        ConfigurationKey = "balanced_gb_region_excluded",
        TargetName = "target_churn_365d",
        CalibrationMethod = "sigmoid",
        Scenario = "region_excluded",
        ArtifactLocation = $"ml/artifacts/models/final/{version}.joblib",
        ArtifactSha256 = ValidSha,
        ObservationDate = new DateOnly(2024, 12, 31),
        DatasetCutoffDate = new DateOnly(2025, 12, 31),
        ValidationStatus = validationStatus,
        IsActive = isActive,
        FeatureSchema = "{}",
        ModelParameters = "{}",
        CreatedAt = DateTimeOffset.UtcNow
    };

    private static async Task<(Guid TenantId, Guid UserId, Guid SubscriptionId)> SeedTenantWithSubscriptionAsync(
        AppDbContext db,
        Guid tenantId,
        Guid userId,
        bool addTenantMember = true)
    {
        var account = new Account
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ExternalAccountId = $"EXT-{Guid.NewGuid():N}"[..16],
            AccountName = "Demo Corp",
            Segment = "enterprise",
            AcquisitionChannel = "outbound",
            Region = null,
            AccountCreatedDate = new DateOnly(2024, 1, 1),
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.Accounts.Add(account);

        var subscription = new Subscription
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            AccountId = account.Id,
            ExternalSubscriptionId = $"SUB-{Guid.NewGuid():N}"[..16],
            PlanName = "pro_annual",
            Status = SubscriptionStatuses.Active,
            MrrAmount = 1200m,
            Seats = 10,
            SubscriptionStartDate = new DateOnly(2024, 6, 1),
            SubscriptionEndDate = null,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.Subscriptions.Add(subscription);

        if (addTenantMember)
        {
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = tenantId,
                UserId = userId,
                Role = TenantRoles.Owner,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
        }

        await db.SaveChangesAsync();
        return (tenantId, userId, subscription.Id);
    }

    private static WebApplicationFactory<Program> CreateFactory(
        string databaseName,
        string environmentName,
        bool enableHistoricalDemo,
        IChurnInferenceClient? inferenceClient = null)
    {
        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environmentName);
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=localhost;Database=test;Username=test;Password=test");
            builder.UseSetting("Jwt:Issuer", "https://auth.churn-intelligence.test");
            builder.UseSetting("Jwt:Audience", "churn-intelligence-api");
            builder.UseSetting("Jwt:SigningKey", signingKey);
            builder.UseSetting("Jwt:AccessTokenMinutes", "15");
            builder.UseSetting(
                "PredictionRuns:EnableHistoricalDemo",
                enableHistoricalDemo ? "true" : "false");

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.AddDbContext<AppDbContext>(options =>
                    options.UseInMemoryDatabase(databaseName));

                if (inferenceClient is not null)
                {
                    services.RemoveAll<IChurnInferenceClient>();
                    services.AddSingleton(inferenceClient);
                }
            });
        });
    }

    private static async Task<AuthResponse> RegisterAsync(HttpClient client, string email)
    {
        var res = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest(email, "correct horse battery staple"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    private static async Task<CreateTenantResponse> CreateTenantAsync(
        HttpClient client,
        string token,
        string name,
        string slug)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/tenants")
        {
            Content = JsonContent.Create(new CreateTenantRequest(name, slug))
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<CreateTenantResponse>())!;
    }

    private static HttpRequestMessage CreateTenantRequest(
        HttpMethod method,
        string uri,
        string token,
        Guid tenantId,
        HttpContent? content = null)
    {
        var req = new HttpRequestMessage(method, uri) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenantId.ToString());
        return req;
    }

    [Fact]
    public async Task NormalCohort_ShouldAcceptValidatedActiveModel_AndRejectUnvalidatedOrInactiveFallback()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var ctx = CreateTenantContext(tenantId);

        // 1. Validated active model succeeds
        await using (var db = CreateInMemoryDb($"norm-valid-{Guid.NewGuid():N}", ctx))
        {
            await SeedTenantWithSubscriptionAsync(db, tenantId, userId);
            db.ModelVersions.Add(BuildModelVersion("2.0.0-val", ModelValidationStatuses.Validated, isActive: true));
            await db.SaveChangesAsync();

            var service = new HistoricalCohortService(db, ctx);
            var res = await service.PrepareHistoricalCohortAsync();
            Assert.True(res.Succeeded);
            Assert.NotNull(res.Summary);
            Assert.Equal("historical_simulation", res.Summary.RunType);
            Assert.Equal(ModelValidationStatuses.Validated, res.Summary.ValidationStatus);
            Assert.False(res.Summary.IsDemo);
        }

        // 2. Unvalidated active model is rejected
        await using (var db = CreateInMemoryDb($"norm-unval-{Guid.NewGuid():N}", ctx))
        {
            await SeedTenantWithSubscriptionAsync(db, tenantId, userId);
            db.ModelVersions.Add(BuildModelVersion(PrototypeVersion, PrototypeValidationStatus, isActive: true));
            await db.SaveChangesAsync();

            var service = new HistoricalCohortService(db, ctx);
            var res = await service.PrepareHistoricalCohortAsync();
            Assert.False(res.Succeeded);
            Assert.Equal(HistoricalCohortFailureReason.ActiveModelNotValidated, res.FailureReason);
        }

        // 3. No active model does not fall back to inactive prototype candidate
        await using (var db = CreateInMemoryDb($"norm-nofallback-{Guid.NewGuid():N}", ctx))
        {
            await SeedTenantWithSubscriptionAsync(db, tenantId, userId);
            db.ModelVersions.Add(BuildModelVersion(PrototypeVersion, PrototypeValidationStatus, isActive: false));
            await db.SaveChangesAsync();

            var service = new HistoricalCohortService(
                db,
                ctx,
                new FakeHostEnvironment(Environments.Development),
                Options.Create(new PredictionRunOptions { EnableHistoricalDemo = true }));

            var res = await service.PrepareHistoricalCohortAsync();
            Assert.False(res.Succeeded);
            Assert.Equal(HistoricalCohortFailureReason.ActiveModelNotFound, res.FailureReason);
        }
    }

    [Fact]
    public async Task DemoCohort_ShouldRequireBothDevelopmentAndFlag_AndEnforceCandidateSelectionRules()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var ctx = CreateTenantContext(tenantId);

        // 1. Rejected in Production even if flag is true
        await using (var db = CreateInMemoryDb($"demo-prod-{Guid.NewGuid():N}", ctx))
        {
            await SeedTenantWithSubscriptionAsync(db, tenantId, userId);
            db.ModelVersions.Add(BuildModelVersion(PrototypeVersion, PrototypeValidationStatus, isActive: false));
            await db.SaveChangesAsync();

            var service = new HistoricalCohortService(
                db,
                ctx,
                new FakeHostEnvironment(Environments.Production),
                Options.Create(new PredictionRunOptions { EnableHistoricalDemo = true }));

            var res = await service.PrepareHistoricalDemoCohortAsync();
            Assert.False(res.Succeeded);
            Assert.Equal(HistoricalCohortFailureReason.HistoricalDemoDisabled, res.FailureReason);
        }

        // 2. Rejected in Development when flag is false
        await using (var db = CreateInMemoryDb($"demo-flagoff-{Guid.NewGuid():N}", ctx))
        {
            await SeedTenantWithSubscriptionAsync(db, tenantId, userId);
            db.ModelVersions.Add(BuildModelVersion(PrototypeVersion, PrototypeValidationStatus, isActive: false));
            await db.SaveChangesAsync();

            var service = new HistoricalCohortService(
                db,
                ctx,
                new FakeHostEnvironment(Environments.Development),
                Options.Create(new PredictionRunOptions { EnableHistoricalDemo = false }));

            var res = await service.PrepareHistoricalDemoCohortAsync();
            Assert.False(res.Succeeded);
            Assert.Equal(HistoricalCohortFailureReason.HistoricalDemoDisabled, res.FailureReason);
        }

        // 3. Rejects active prototype candidate (must be inactive)
        await using (var db = CreateInMemoryDb($"demo-active-{Guid.NewGuid():N}", ctx))
        {
            await SeedTenantWithSubscriptionAsync(db, tenantId, userId);
            db.ModelVersions.Add(BuildModelVersion(PrototypeVersion, PrototypeValidationStatus, isActive: true));
            await db.SaveChangesAsync();

            var service = new HistoricalCohortService(
                db,
                ctx,
                new FakeHostEnvironment(Environments.Development),
                Options.Create(new PredictionRunOptions { EnableHistoricalDemo = true }));

            var res = await service.PrepareHistoricalDemoCohortAsync();
            Assert.False(res.Succeeded);
            Assert.Equal(HistoricalCohortFailureReason.DemoCandidateNotFound, res.FailureReason);
        }

        // 4. Rejects missing candidate
        await using (var db = CreateInMemoryDb($"demo-missing-{Guid.NewGuid():N}", ctx))
        {
            await SeedTenantWithSubscriptionAsync(db, tenantId, userId);
            db.ModelVersions.Add(BuildModelVersion("2.0.0-val", ModelValidationStatuses.Validated, isActive: false));
            await db.SaveChangesAsync();

            var service = new HistoricalCohortService(
                db,
                ctx,
                new FakeHostEnvironment(Environments.Development),
                Options.Create(new PredictionRunOptions { EnableHistoricalDemo = true }));

            var res = await service.PrepareHistoricalDemoCohortAsync();
            Assert.False(res.Succeeded);
            Assert.Equal(HistoricalCohortFailureReason.DemoCandidateNotFound, res.FailureReason);
        }

        // 5. Rejects multiple eligible candidates
        await using (var db = CreateInMemoryDb($"demo-multi-{Guid.NewGuid():N}", ctx))
        {
            await SeedTenantWithSubscriptionAsync(db, tenantId, userId);
            db.ModelVersions.Add(BuildModelVersion("1.0.0-proto-a", PrototypeValidationStatus, isActive: false));
            db.ModelVersions.Add(BuildModelVersion("1.0.0-proto-b", PrototypeValidationStatus, isActive: false));
            await db.SaveChangesAsync();

            var service = new HistoricalCohortService(
                db,
                ctx,
                new FakeHostEnvironment(Environments.Development),
                Options.Create(new PredictionRunOptions { EnableHistoricalDemo = true }));

            var res = await service.PrepareHistoricalDemoCohortAsync();
            Assert.False(res.Succeeded);
            Assert.Equal(HistoricalCohortFailureReason.MultipleDemoCandidatesFound, res.FailureReason);
        }

        // 6. Selects exactly one inactive candidate when Development + flag enabled
        await using (var db = CreateInMemoryDb($"demo-ok-{Guid.NewGuid():N}", ctx))
        {
            await SeedTenantWithSubscriptionAsync(db, tenantId, userId);
            var candidate = BuildModelVersion(PrototypeVersion, PrototypeValidationStatus, isActive: false);
            db.ModelVersions.Add(candidate);
            await db.SaveChangesAsync();

            var service = new HistoricalCohortService(
                db,
                ctx,
                new FakeHostEnvironment(Environments.Development),
                Options.Create(new PredictionRunOptions { EnableHistoricalDemo = true }));

            var res = await service.PrepareHistoricalDemoCohortAsync();
            Assert.True(res.Succeeded);
            Assert.Equal(candidate.Id, res.ModelVersionId);
            Assert.NotNull(res.Summary);
            Assert.Equal("historical_demo", res.Summary.RunType);
            Assert.Equal(PrototypeValidationStatus, res.Summary.ValidationStatus);
            Assert.True(res.Summary.IsDemo);
            Assert.False((await db.ModelVersions.SingleAsync(m => m.Id == candidate.Id)).IsActive);
        }
    }

    [Fact]
    public async Task DemoEndpoint_ShouldPersistHistoricalDemoRun_KeepModelInactive_AndEnforceInferenceHashCheck()
    {
        var dbName = $"demo-endpoint-{Guid.NewGuid():N}";
        var inference = new FakeInferenceClient((records, _) => Task.FromResult(
            new ChurnInferenceResponse(
                ModelVersion: PrototypeVersion,
                ArtifactSha256: ValidSha,
                Predictions: records.Select(_ => new ChurnInferencePrediction(0.42)).ToList())));

        using var factory = CreateFactory(dbName, Environments.Development, enableHistoricalDemo: true, inference);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "demo-owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Demo Tenant", "demo-tenant");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);

            var proto = BuildModelVersion(PrototypeVersion, PrototypeValidationStatus, isActive: false);
            db.ModelVersions.Add(proto);
            await SeedTenantWithSubscriptionAsync(db, tenant.TenantId, owner.User.Id, addTenantMember: false);
        }

        using var previewReq = CreateTenantRequest(
            HttpMethod.Get,
            "/api/prediction-runs/historical-demo/preview",
            owner.AccessToken,
            tenant.TenantId);
        var previewRes = await client.SendAsync(previewReq);
        Assert.Equal(HttpStatusCode.OK, previewRes.StatusCode);

        var summary = await previewRes.Content.ReadFromJsonAsync<HistoricalCohortSummaryDto>();
        Assert.NotNull(summary);
        Assert.True(summary.IsDemo);
        Assert.Equal("historical_demo", summary.RunType);
        Assert.Equal(PrototypeValidationStatus, summary.ValidationStatus);

        using var execReq = CreateTenantRequest(
            HttpMethod.Post,
            "/api/prediction-runs/historical-demo",
            owner.AccessToken,
            tenant.TenantId);
        var execRes = await client.SendAsync(execReq);
        Assert.Equal(HttpStatusCode.Created, execRes.StatusCode);

        var runDto = await execRes.Content.ReadFromJsonAsync<PredictionRunDto>();
        Assert.NotNull(runDto);
        Assert.Equal("historical_demo", runDto.RunType);
        Assert.Equal("completed", runDto.Status);
        Assert.Equal(PrototypeValidationStatus, runDto.ModelVersion.ValidationStatus);
        Assert.False(runDto.ModelVersion.IsActive);

        // Viewer cannot execute demo (403)
        var viewer = await RegisterAsync(client, "demo-viewer@acme.io");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = tenant.TenantId,
                UserId = viewer.User.Id,
                Role = TenantRoles.Viewer,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using var viewerExecReq = CreateTenantRequest(
            HttpMethod.Post,
            "/api/prediction-runs/historical-demo",
            viewer.AccessToken,
            tenant.TenantId);
        var viewerExecRes = await client.SendAsync(viewerExecReq);
        Assert.Equal(HttpStatusCode.Forbidden, viewerExecRes.StatusCode);
    }

    [Fact]
    public async Task DemoExecution_ShouldFailRun_WhenInferenceArtifactSha256Mismatches()
    {
        var dbName = $"demo-hash-mismatch-{Guid.NewGuid():N}";
        var inference = new FakeInferenceClient((records, _) => Task.FromResult(
            new ChurnInferenceResponse(
                ModelVersion: PrototypeVersion,
                ArtifactSha256: new string('b', 64),
                Predictions: records.Select(_ => new ChurnInferencePrediction(0.42)).ToList())));

        using var factory = CreateFactory(dbName, Environments.Development, enableHistoricalDemo: true, inference);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "hash-owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Hash Tenant", "hash-tenant");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);

            db.ModelVersions.Add(BuildModelVersion(PrototypeVersion, PrototypeValidationStatus, isActive: false));
            await SeedTenantWithSubscriptionAsync(db, tenant.TenantId, owner.User.Id, addTenantMember: false);
        }

        using var execReq = CreateTenantRequest(
            HttpMethod.Post,
            "/api/prediction-runs/historical-demo",
            owner.AccessToken,
            tenant.TenantId);
        var execRes = await client.SendAsync(execReq);
        Assert.Equal(HttpStatusCode.Created, execRes.StatusCode);

        var runDto = await execRes.Content.ReadFromJsonAsync<PredictionRunDto>();
        Assert.NotNull(runDto);
        Assert.Equal("historical_demo", runDto.RunType);
        Assert.Equal("failed", runDto.Status);
        Assert.Contains("artifact_sha256 mismatch", runDto.ErrorMessage);
    }

    [Fact]
    public async Task InterventionsAndOutcomes_ShouldRejectDemoAndUnvalidatedRuns_WhileAllowingValidatedRuns()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var ctx = CreateTenantContext(tenantId);

        await using var db = CreateInMemoryDb($"ops-isolation-{Guid.NewGuid():N}", ctx);
        var (_, _, subscriptionId) = await SeedTenantWithSubscriptionAsync(db, tenantId, userId);

        var protoModel = BuildModelVersion(PrototypeVersion, PrototypeValidationStatus, isActive: false);
        var validModel = BuildModelVersion("2.0.0-val", ModelValidationStatuses.Validated, isActive: true);
        db.ModelVersions.AddRange(protoModel, validModel);

        var demoRun = new PredictionRun
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ModelVersionId = protoModel.Id,
            InitiatedByUserId = userId,
            RunType = PredictionRunExecutionService.HistoricalDemoRunType,
            ObservationDate = new DateOnly(2024, 12, 31),
            Status = PredictionRunExecutionService.CompletedStatus,
            TotalScored = 1,
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow
        };

        var unvalidatedSimRun = new PredictionRun
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ModelVersionId = protoModel.Id,
            InitiatedByUserId = userId,
            RunType = PredictionRunExecutionService.HistoricalSimulationRunType,
            ObservationDate = new DateOnly(2024, 12, 31),
            Status = PredictionRunExecutionService.CompletedStatus,
            TotalScored = 1,
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow
        };

        var validatedSimRun = new PredictionRun
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ModelVersionId = validModel.Id,
            InitiatedByUserId = userId,
            RunType = PredictionRunExecutionService.HistoricalSimulationRunType,
            ObservationDate = new DateOnly(2024, 12, 31),
            Status = PredictionRunExecutionService.CompletedStatus,
            TotalScored = 1,
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow
        };

        db.PredictionRuns.AddRange(demoRun, unvalidatedSimRun, validatedSimRun);

        var demoPred = new ChurnPrediction
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            PredictionRunId = demoRun.Id,
            SubscriptionId = subscriptionId,
            ChurnProbability = 0.85m,
            RankPosition = 1,
            InputFeatures = "{}",
            ScoredAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var unvalPred = new ChurnPrediction
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            PredictionRunId = unvalidatedSimRun.Id,
            SubscriptionId = subscriptionId,
            ChurnProbability = 0.85m,
            RankPosition = 1,
            InputFeatures = "{}",
            ScoredAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var validPred = new ChurnPrediction
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            PredictionRunId = validatedSimRun.Id,
            SubscriptionId = subscriptionId,
            ChurnProbability = 0.85m,
            RankPosition = 1,
            InputFeatures = "{}",
            ScoredAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.ChurnPredictions.AddRange(demoPred, unvalPred, validPred);

        // Manually inserted recommendation row on demoRun to verify mutation path guards
        var rogueDemoRec = new InterventionRecommendation
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ChurnPredictionId = demoPred.Id,
            RecommendationType = InterventionRecommendationTypes.RetentionReview,
            RuleCode = "top_k_10_pct",
            PriorityRank = 1,
            TopKCutoffPct = 10,
            Status = InterventionRecommendationStatuses.Pending,
            RuleContext = "{}",
            RecommendedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.InterventionRecommendations.Add(rogueDemoRec);
        await db.SaveChangesAsync();

        var decisionService = new InterventionDecisionService(
            db,
            ctx,
            TimeProvider.System,
            NullLogger<InterventionDecisionService>.Instance);
        var eventService = new InterventionEventService(db, ctx, TimeProvider.System);
        var outcomeService = new PredictionOutcomeService(db, ctx, TimeProvider.System);

        // 1. Recommendation generation rejects demo & unvalidated runs
        var genDemo = await decisionService.GenerateTopKAsync(
            new GenerateTopKRecommendationsCommand(demoRun.Id, 10, userId));
        Assert.False(genDemo.Succeeded);
        Assert.Equal(GenerateTopKRecommendationsFailureReason.NonOperationalPredictionRun, genDemo.FailureReason);

        var genUnval = await decisionService.GenerateTopKAsync(
            new GenerateTopKRecommendationsCommand(unvalidatedSimRun.Id, 10, userId));
        Assert.False(genUnval.Succeeded);
        Assert.Equal(GenerateTopKRecommendationsFailureReason.NonOperationalPredictionRun, genUnval.FailureReason);

        // 2. Assignee, status, and event mutations reject demo runs
        var assignDemo = await decisionService.UpdateAssigneeAsync(
            new UpdateRecommendationAssigneeCommand(demoRun.Id, rogueDemoRec.Id, userId, userId));
        Assert.False(assignDemo.Succeeded);
        Assert.Equal(UpdateRecommendationFailureReason.NonOperationalPredictionRun, assignDemo.FailureReason);

        var statusDemo = await decisionService.UpdateStatusAsync(
            new UpdateRecommendationStatusCommand(demoRun.Id, rogueDemoRec.Id, InterventionRecommendationStatuses.InProgress, null, userId));
        Assert.False(statusDemo.Succeeded);
        Assert.Equal(UpdateRecommendationFailureReason.NonOperationalPredictionRun, statusDemo.FailureReason);

        var eventDemo = await eventService.CreateAsync(
            new CreateInterventionEventCommand(demoRun.Id, rogueDemoRec.Id, InterventionEventTypes.Contacted, InterventionEventChannels.Email, null, null, userId));
        Assert.False(eventDemo.Succeeded);
        Assert.Equal(CreateInterventionEventFailureReason.NonOperationalPredictionRun, eventDemo.FailureReason);

        // 3. Outcome creation rejects demo & unvalidated runs
        var outcomeDemo = await outcomeService.CreateAsync(
            new CreatePredictionOutcomeCommand(demoRun.Id, demoPred.Id, true, new DateOnly(2025, 3, 1), "crm"));
        Assert.Equal(PredictionOutcomeCreationStatus.NonOperationalPredictionRun, outcomeDemo.Status);

        var outcomeUnval = await outcomeService.CreateAsync(
            new CreatePredictionOutcomeCommand(unvalidatedSimRun.Id, unvalPred.Id, true, new DateOnly(2025, 3, 1), "crm"));
        Assert.Equal(PredictionOutcomeCreationStatus.NonOperationalPredictionRun, outcomeUnval.Status);

        // 4. Validated run succeeds for both recommendation generation and outcome creation
        var genValid = await decisionService.GenerateTopKAsync(
            new GenerateTopKRecommendationsCommand(validatedSimRun.Id, 10, userId));
        Assert.True(genValid.Succeeded);

        var outcomeValid = await outcomeService.CreateAsync(
            new CreatePredictionOutcomeCommand(validatedSimRun.Id, validPred.Id, true, new DateOnly(2025, 3, 1), "crm"));
        Assert.Equal(PredictionOutcomeCreationStatus.Success, outcomeValid.Status);
    }
}
