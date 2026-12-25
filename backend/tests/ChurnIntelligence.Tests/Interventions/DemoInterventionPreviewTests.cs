using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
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
using Microsoft.Extensions.Options;
using Xunit;

namespace ChurnIntelligence.Tests.Interventions;

public sealed class DemoInterventionPreviewTests
{
    private const string TestIssuer = "https://auth.churn-intelligence.test";
    private const string TestAudience = "churn-intelligence-api";
    private static readonly string ValidSha = new('b', 64);

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "ChurnIntelligence.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static WebApplicationFactory<Program> CreateFactory(
        string databaseName,
        string environment = "Exhibition",
        bool enableHistoricalDemo = true)
    {
        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=localhost;Database=test;Username=test;Password=test");
            builder.UseSetting("Jwt:Issuer", TestIssuer);
            builder.UseSetting("Jwt:Audience", TestAudience);
            builder.UseSetting("Jwt:SigningKey", signingKey);
            builder.UseSetting("Jwt:AccessTokenMinutes", "15");
            builder.UseSetting("AuthSecurity:AllowPublicRegistration", "true");
            builder.UseSetting("AuthSecurity:EnableRateLimiting", "false");
            builder.UseSetting("PredictionRuns:EnableHistoricalDemo", enableHistoricalDemo ? "true" : "false");

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();

                services.AddDbContext<AppDbContext>(options =>
                    options.UseInMemoryDatabase(databaseName));
            });
        });
    }

    [Theory]
    [InlineData("Development", true, true)]
    [InlineData("Development", false, false)]
    [InlineData("Exhibition", true, true)]
    [InlineData("Exhibition", false, false)]
    [InlineData("Staging", true, false)]
    [InlineData("Production", true, false)]
    public async Task HistoricalDemoPreview_ShouldRespectEnvironmentAndFlagMatrix(
        string environmentName,
        bool enableFlag,
        bool expectedSucceeded)
    {
        var tenantId = Guid.CreateVersion7();
        var tenantContext = new TenantContext();
        tenantContext.SetTenant(tenantId, TenantRoles.Owner);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"demo-env-matrix-{Guid.NewGuid():N}")
            .Options;

        await using var db = new AppDbContext(options, tenantContext);
        db.ModelVersions.Add(new ModelVersion
        {
            Id = Guid.CreateVersion7(),
            Version = "1.0.0-prototype",
            ModelName = "gradient_boosting",
            ConfigurationKey = "balanced_gb_region_excluded",
            TargetName = "target_churn_365d",
            CalibrationMethod = "sigmoid",
            Scenario = "region_excluded",
            ArtifactLocation = "ml/artifacts/models/final/1.0.0-prototype.joblib",
            ArtifactSha256 = ValidSha,
            ObservationDate = new DateOnly(2024, 12, 31),
            DatasetCutoffDate = new DateOnly(2025, 12, 31),
            ValidationStatus = HistoricalCohortService.PrototypeHistoricalDemoCandidateStatus,
            IsActive = false,
            FeatureSchema = "{}",
            ModelParameters = "{}",
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        var service = new HistoricalCohortService(
            db,
            tenantContext,
            new FakeHostEnvironment(environmentName),
            Options.Create(new PredictionRunOptions { EnableHistoricalDemo = enableFlag }));

        var result = await service.PrepareHistoricalDemoCohortAsync();

        Assert.Equal(expectedSucceeded, result.Succeeded);
        if (!expectedSucceeded)
        {
            Assert.Equal(HistoricalCohortFailureReason.HistoricalDemoDisabled, result.FailureReason);
        }
    }

    [Fact]
    public async Task DemoRecommendationPreview_ShouldMatchTopK_BeReadOnly_EnforceGuards_AndIsolateTenants()
    {
        var dbName = $"demo-preview-api-{Guid.NewGuid():N}";
        await using var factory = CreateFactory(dbName, environment: "Exhibition", enableHistoricalDemo: true);

        using var clientA = factory.CreateClient();
        var (tokenA, tenantA) = await RegisterAndCreateTenantAsync(clientA, "owner-a@acme.io", "tenant-a");
        clientA.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        clientA.DefaultRequestHeaders.Add("X-Tenant-Id", tenantA.ToString());

        using var clientB = factory.CreateClient();
        var (tokenB, tenantB) = await RegisterAndCreateTenantAsync(clientB, "owner-b@acme.io", "tenant-b");
        clientB.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
        clientB.DefaultRequestHeaders.Add("X-Tenant-Id", tenantB.ToString());

        Guid demoRunId;
        Guid runningDemoRunId;
        Guid operationalRunId;

        using (var scope = factory.Services.CreateScope())
        {
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenantA, TenantRoles.Owner);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var demoModel = new ModelVersion
            {
                Id = Guid.CreateVersion7(),
                Version = "1.0.0-prototype",
                ModelName = "gb",
                ConfigurationKey = "cfg",
                TargetName = "target_churn_365d",
                CalibrationMethod = "sigmoid",
                Scenario = "region_excluded",
                ArtifactLocation = "model.joblib",
                ArtifactSha256 = ValidSha,
                ObservationDate = new DateOnly(2024, 12, 31),
                DatasetCutoffDate = new DateOnly(2025, 12, 31),
                ValidationStatus = HistoricalCohortService.PrototypeHistoricalDemoCandidateStatus,
                IsActive = false,
                FeatureSchema = "{}",
                ModelParameters = "{}",
                CreatedAt = DateTimeOffset.UtcNow
            };

            var validatedModel = new ModelVersion
            {
                Id = Guid.CreateVersion7(),
                Version = "2.0.0",
                ModelName = "gb",
                ConfigurationKey = "cfg",
                TargetName = "target_churn_365d",
                CalibrationMethod = "sigmoid",
                Scenario = "region_excluded",
                ArtifactLocation = "model2.joblib",
                ArtifactSha256 = ValidSha,
                ObservationDate = new DateOnly(2024, 12, 31),
                DatasetCutoffDate = new DateOnly(2025, 12, 31),
                ValidationStatus = "validated",
                IsActive = true,
                FeatureSchema = "{}",
                ModelParameters = "{}",
                CreatedAt = DateTimeOffset.UtcNow
            };

            db.ModelVersions.AddRange(demoModel, validatedModel);

            var demoRun = new PredictionRun
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA,
                ModelVersionId = demoModel.Id,
                RunType = PredictionRunExecutionService.HistoricalDemoRunType,
                Status = "completed",
                TotalScored = 20,
                CreatedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow
            };
            demoRunId = demoRun.Id;

            var runningDemoRun = new PredictionRun
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA,
                ModelVersionId = demoModel.Id,
                RunType = PredictionRunExecutionService.HistoricalDemoRunType,
                Status = "running",
                TotalScored = 0,
                CreatedAt = DateTimeOffset.UtcNow
            };
            runningDemoRunId = runningDemoRun.Id;

            var operationalRun = new PredictionRun
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA,
                ModelVersionId = validatedModel.Id,
                RunType = PredictionRunExecutionService.HistoricalSimulationRunType,
                Status = "completed",
                TotalScored = 20,
                CreatedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow
            };
            operationalRunId = operationalRun.Id;

            db.PredictionRuns.AddRange(demoRun, runningDemoRun, operationalRun);

            for (var i = 1; i <= 20; i++)
            {
                var account = new Account
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantA,
                    ExternalAccountId = $"ACC-{i:000}",
                    AccountName = $"Account {i}",
                    Segment = "mid_market",
                    AcquisitionChannel = "inbound",
                    Region = "eu",
                    AccountCreatedDate = new DateOnly(2024, 1, 1),
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                };

                var subscription = new Subscription
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantA,
                    AccountId = account.Id,
                    ExternalSubscriptionId = $"SUB-{i:000}",
                    PlanName = "Pro",
                    Status = SubscriptionStatuses.Active,
                    MrrAmount = 250m + i,
                    Seats = 10,
                    SubscriptionStartDate = new DateOnly(2024, 2, 1),
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                };

                var prob = Math.Round(0.99m - (i * 0.03m), 6);
                db.Accounts.Add(account);
                db.Subscriptions.Add(subscription);
                db.ChurnPredictions.Add(new ChurnPrediction
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantA,
                    PredictionRunId = demoRun.Id,
                    SubscriptionId = subscription.Id,
                    ChurnProbability = prob,
                    RankPosition = i,
                    CreatedAt = DateTimeOffset.UtcNow
                });
            }

            await db.SaveChangesAsync();
        }

        // Verify supported capacities 5%, 10%, 15%, 20%
        int[] capacities = [5, 10, 15, 20];
        foreach (var pct in capacities)
        {
            var previewRes = await clientA.GetAsync($"/api/prediction-runs/{demoRunId}/recommendations/preview?capacityPct={pct}");
            Assert.Equal(HttpStatusCode.OK, previewRes.StatusCode);

            var dto = await previewRes.Content.ReadFromJsonAsync<DemoRecommendationPreviewDto>();
            Assert.NotNull(dto);
            Assert.True(dto.IsPreviewOnly);
            Assert.True(dto.IsDemo);
            Assert.Equal("historical_demo", dto.RunType);
            Assert.True(
                InterventionRecommendationTypes.IsValid(dto.RecommendationType)
                || dto.RecommendationType == InterventionRecommendationTypes.RuleBasedMixed);
            Assert.Equal($"TOP_K_{pct}_PERCENT", dto.RuleCode);
            Assert.Equal(TopKDecisionEngine.CalculateTargetCount(20, pct), dto.SelectedCount);
            Assert.Equal(dto.SelectedCount, dto.Items.Count);
            Assert.Equal(1, dto.Items[0].PriorityRank);
            Assert.Equal("ACC-001", dto.Items[0].ExternalAccountId);
            Assert.Equal("SUB-001", dto.Items[0].ExternalSubscriptionId);
            Assert.Equal("Pro", dto.Items[0].PlanName);
            Assert.All(dto.Items, item =>
            {
                Assert.True(item.IsReadOnlyPreview);
                Assert.True(InterventionRecommendationTypes.IsValid(item.RecommendationType));
                Assert.True(InterventionRecommendationPriorityLevels.IsValid(item.PriorityLevel));
                Assert.False(string.IsNullOrWhiteSpace(item.MatchedRuleCode));
                Assert.False(string.IsNullOrWhiteSpace(item.RecommendationTitle));
                Assert.False(string.IsNullOrWhiteSpace(item.RecommendationReason));
                Assert.False(string.IsNullOrWhiteSpace(item.SuggestedAction));
            });
        }

        // Zero DB writes occurred
        using (var scope = factory.Services.CreateScope())
        {
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenantA, TenantRoles.Owner);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(0, await db.InterventionRecommendations.CountAsync());
            Assert.Equal(0, await db.InterventionEvents.CountAsync());
        }

        // Invalid capacity -> 400
        var invalidCapRes = await clientA.GetAsync($"/api/prediction-runs/{demoRunId}/recommendations/preview?capacityPct=12");
        Assert.Equal(HttpStatusCode.BadRequest, invalidCapRes.StatusCode);

        // Non-completed demo run -> 409
        var runningRes = await clientA.GetAsync($"/api/prediction-runs/{runningDemoRunId}/recommendations/preview?capacityPct=10");
        Assert.Equal(HttpStatusCode.Conflict, runningRes.StatusCode);

        // Operational run -> 409
        var operationalRes = await clientA.GetAsync($"/api/prediction-runs/{operationalRunId}/recommendations/preview?capacityPct=10");
        Assert.Equal(HttpStatusCode.Conflict, operationalRes.StatusCode);

        // Cross-tenant access -> 404
        var crossTenantRes = await clientB.GetAsync($"/api/prediction-runs/{demoRunId}/recommendations/preview?capacityPct=10");
        Assert.Equal(HttpStatusCode.NotFound, crossTenantRes.StatusCode);

        // Operational generate on demo run remains blocked with 409 Conflict
        var generateOnDemo = await clientA.PostAsJsonAsync(
            $"/api/prediction-runs/{demoRunId}/recommendations/generate",
            new { capacityPct = 10 });
        Assert.Equal(HttpStatusCode.Conflict, generateOnDemo.StatusCode);
    }

    private static async Task<(string AccessToken, Guid TenantId)> RegisterAndCreateTenantAsync(
        HttpClient client,
        string email,
        string slugPrefix)
    {
        var reg = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest(email, "VeryStrongPass123!"));
        Assert.Equal(HttpStatusCode.Created, reg.StatusCode);
        var auth = await reg.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(auth);

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/tenants")
        {
            Content = JsonContent.Create(new { name = slugPrefix, slug = $"{slugPrefix}-{Guid.NewGuid():N}"[..24] })
        };
        createReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        var tenantRes = await client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, tenantRes.StatusCode);
        var tenantJson = await tenantRes.Content.ReadFromJsonAsync<JsonElement>();
        var tenantId = tenantJson.GetProperty("tenantId").GetGuid();

        return (auth.AccessToken, tenantId);
    }
}
