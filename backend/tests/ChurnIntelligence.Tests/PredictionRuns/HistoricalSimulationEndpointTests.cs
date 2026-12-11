using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.ChurnPredictions;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.MlInference;
using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.PredictionRuns;

public sealed class HistoricalSimulationEndpointTests
{
    private const string DefaultModelVersion = "1.0.0-prototype";

    private sealed class FakeInferenceClient(
        Func<IReadOnlyList<ChurnInferenceRecord>, CancellationToken, Task<ChurnInferenceResponse>> handler)
        : IChurnInferenceClient
    {
        public int CallCount { get; private set; }

        public Task<ChurnInferenceResponse> PredictAsync(
            IReadOnlyList<ChurnInferenceRecord> records,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return handler(records, cancellationToken);
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(
        string databaseName,
        IChurnInferenceClient inferenceClient)
    {
        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=localhost;Database=test;Username=test;Password=test");
            builder.UseSetting("Jwt:Issuer", "https://auth.churn-intelligence.test");
            builder.UseSetting("Jwt:Audience", "churn-intelligence-api");
            builder.UseSetting("Jwt:SigningKey", signingKey);
            builder.UseSetting("Jwt:AccessTokenMinutes", "15");

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<IChurnInferenceClient>();

                services.AddDbContext<AppDbContext>(options =>
                    options.UseInMemoryDatabase(databaseName));
                services.AddSingleton(inferenceClient);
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

    private static ModelVersion CreateModelVersion(string version = DefaultModelVersion, bool isActive = true) => new()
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
        ObservationDate = new DateOnly(2024, 12, 31),
        DatasetCutoffDate = new DateOnly(2025, 12, 31),
        ValidationStatus = "prototype_historical_demo_candidate",
        IsActive = isActive,
        FeatureSchema = "{}",
        ModelParameters = "{}",
        CreatedAt = DateTimeOffset.UtcNow
    };

    private static async Task SeedCohortAsync(
        WebApplicationFactory<Program> factory,
        Guid tenantId,
        bool addActiveModel = true,
        int eligibleSubscriptions = 2)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
        setter.SetTenant(tenantId, TenantRoles.Owner);

        if (addActiveModel)
        {
            db.ModelVersions.Add(CreateModelVersion());
        }

        var now = DateTimeOffset.UtcNow;
        var account = new Account
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ExternalAccountId = $"ACC-{Guid.NewGuid():N}"[..16],
            Segment = "enterprise",
            AcquisitionChannel = "referral",
            AccountCreatedDate = new DateOnly(2023, 1, 1),
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Accounts.Add(account);

        for (var i = 0; i < eligibleSubscriptions; i++)
        {
            db.Subscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                AccountId = account.Id,
                ExternalSubscriptionId = $"SUB-{i + 1}-{Guid.NewGuid():N}"[..20],
                PlanName = "Growth",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 299m,
                SubscriptionStartDate = new DateOnly(2024, 3, 1 + i),
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync();
    }

    private static async Task AddTenantMemberAsync(
        WebApplicationFactory<Program> factory,
        Guid tenantId,
        Guid userId,
        string role)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
        setter.SetTenant(tenantId, TenantRoles.Owner);

        db.TenantMembers.Add(new TenantMember
        {
            TenantId = tenantId,
            UserId = userId,
            Role = role,
            Status = "active",
            JoinedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task PostHistoricalSimulation_ShouldReturn201Created_AndAllowReadingRunAndPredictionsViaGetEndpoints()
    {
        var inference = new FakeInferenceClient((records, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                new string('a', 64),
                records.Select((_, idx) => new ChurnInferencePrediction(0.2 + idx * 0.5)).ToList())));

        using var factory = CreateFactory($"sim-ok-{Guid.NewGuid():N}", inference);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        await SeedCohortAsync(factory, tenant.TenantId, addActiveModel: true, eligibleSubscriptions: 2);

        using var postReq = CreateTenantRequest(
            HttpMethod.Post,
            "/api/prediction-runs/historical-simulation",
            owner.AccessToken,
            tenant.TenantId);
        var postRes = await client.SendAsync(postReq);

        Assert.Equal(HttpStatusCode.Created, postRes.StatusCode);
        Assert.NotNull(postRes.Headers.Location);

        var createdRun = await postRes.Content.ReadFromJsonAsync<PredictionRunDto>();
        Assert.NotNull(createdRun);
        Assert.Equal(tenant.TenantId, createdRun.TenantId);
        Assert.Equal("historical_simulation", createdRun.RunType);
        Assert.Equal("completed", createdRun.Status);
        Assert.Equal(2, createdRun.TotalScored);
        Assert.Null(createdRun.ErrorMessage);
        Assert.Equal(DefaultModelVersion, createdRun.ModelVersion.Version);
        Assert.Contains(createdRun.Id.ToString(), postRes.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);

        // Verify InitiatedByUserId was persisted from JWT sub
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);

            var runEntity = await db.PredictionRuns.SingleAsync(r => r.Id == createdRun.Id);
            Assert.Equal(owner.User.Id, runEntity.InitiatedByUserId);
        }

        // Verify GET /api/prediction-runs/{id}
        using var getRunReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{createdRun.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var getRunRes = await client.SendAsync(getRunReq);
        Assert.Equal(HttpStatusCode.OK, getRunRes.StatusCode);
        var fetchedRun = await getRunRes.Content.ReadFromJsonAsync<PredictionRunDto>();
        Assert.NotNull(fetchedRun);
        Assert.Equal(createdRun.Id, fetchedRun.Id);
        Assert.Equal("completed", fetchedRun.Status);
        Assert.Equal(2, fetchedRun.TotalScored);

        // Verify GET /api/prediction-runs/{id}/predictions
        using var getPredsReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{createdRun.Id}/predictions",
            owner.AccessToken,
            tenant.TenantId);
        var getPredsRes = await client.SendAsync(getPredsReq);
        Assert.Equal(HttpStatusCode.OK, getPredsRes.StatusCode);
        var preds = await getPredsRes.Content.ReadFromJsonAsync<PagedResult<ChurnPredictionDto>>();
        Assert.NotNull(preds);
        Assert.Equal(2, preds.TotalCount);
        Assert.Equal(1, preds.Items[0].RankPosition);
        Assert.Equal(0.700000m, preds.Items[0].ChurnProbability);
        Assert.Equal(2, preds.Items[1].RankPosition);
        Assert.Equal(0.200000m, preds.Items[1].ChurnProbability);
    }

    [Fact]
    public async Task PostHistoricalSimulation_ShouldReturn201CreatedWithFailedDto_WhenInferenceFails()
    {
        var inference = new FakeInferenceClient((_, _) =>
            throw new ChurnInferenceException(
                "ML inference service returned HTTP 503.",
                HttpStatusCode.ServiceUnavailable));

        using var factory = CreateFactory($"sim-fail-{Guid.NewGuid():N}", inference);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner-fail@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme Fail", "acme-fail");
        await SeedCohortAsync(factory, tenant.TenantId, addActiveModel: true, eligibleSubscriptions: 2);

        using var postReq = CreateTenantRequest(
            HttpMethod.Post,
            "/api/prediction-runs/historical-simulation",
            owner.AccessToken,
            tenant.TenantId);
        var postRes = await client.SendAsync(postReq);

        Assert.Equal(HttpStatusCode.Created, postRes.StatusCode);
        Assert.NotNull(postRes.Headers.Location);

        var failedRun = await postRes.Content.ReadFromJsonAsync<PredictionRunDto>();
        Assert.NotNull(failedRun);
        Assert.Equal("failed", failedRun.Status);
        Assert.Equal(0, failedRun.TotalScored);
        Assert.Equal("ML inference service returned HTTP 503.", failedRun.ErrorMessage);
        Assert.NotNull(failedRun.CompletedAt);

        // Predictions endpoint returns empty page for failed run
        using var getPredsReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{failedRun.Id}/predictions",
            owner.AccessToken,
            tenant.TenantId);
        var getPredsRes = await client.SendAsync(getPredsReq);
        Assert.Equal(HttpStatusCode.OK, getPredsRes.StatusCode);
        var preds = await getPredsRes.Content.ReadFromJsonAsync<PagedResult<ChurnPredictionDto>>();
        Assert.NotNull(preds);
        Assert.Equal(0, preds.TotalCount);
        Assert.Empty(preds.Items);
    }

    [Fact]
    public async Task PostHistoricalSimulation_ShouldReturn404_WhenNoActiveModel_And409_WhenMultipleActiveModels()
    {
        var inference = new FakeInferenceClient((_, _) =>
            throw new InvalidOperationException("Inference must not be called when model resolution fails."));

        using var factory = CreateFactory($"sim-model-err-{Guid.NewGuid():N}", inference);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner-model@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Model Err", "model-err");

        // 404 when no active model
        using (var req404 = CreateTenantRequest(
                   HttpMethod.Post,
                   "/api/prediction-runs/historical-simulation",
                   owner.AccessToken,
                   tenant.TenantId))
        {
            var res404 = await client.SendAsync(req404);
            Assert.Equal(HttpStatusCode.NotFound, res404.StatusCode);
            var problem = await res404.Content.ReadFromJsonAsync<ProblemDetails>();
            Assert.NotNull(problem);
            Assert.Equal(404, problem.Status);
        }

        // Seed 2 active models -> 409 Conflict
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.ModelVersions.AddRange(
                CreateModelVersion("1.0.0-a", isActive: true),
                CreateModelVersion("1.0.1-b", isActive: true));
            await db.SaveChangesAsync();
        }

        using (var req409 = CreateTenantRequest(
                   HttpMethod.Post,
                   "/api/prediction-runs/historical-simulation",
                   owner.AccessToken,
                   tenant.TenantId))
        {
            var res409 = await client.SendAsync(req409);
            Assert.Equal(HttpStatusCode.Conflict, res409.StatusCode);
            var problem = await res409.Content.ReadFromJsonAsync<ProblemDetails>();
            Assert.NotNull(problem);
            Assert.Equal(409, problem.Status);
        }

        Assert.Equal(0, inference.CallCount);
    }

    [Theory]
    [InlineData(TenantRoles.Owner, HttpStatusCode.Created)]
    [InlineData(TenantRoles.Admin, HttpStatusCode.Created)]
    [InlineData(TenantRoles.Analyst, HttpStatusCode.Created)]
    [InlineData(TenantRoles.Viewer, HttpStatusCode.Forbidden)]
    public async Task PostHistoricalSimulation_ShouldEnforceTenantWriteAuthorizationPolicy(
        string role,
        HttpStatusCode expectedStatus)
    {
        var inference = new FakeInferenceClient((records, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                new string('a', 64),
                records.Select(_ => new ChurnInferencePrediction(0.4)).ToList())));

        using var factory = CreateFactory($"sim-auth-{role}-{Guid.NewGuid():N}", inference);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner-auth@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Auth Tenant", "auth-tenant");
        await SeedCohortAsync(factory, tenant.TenantId, addActiveModel: true, eligibleSubscriptions: 1);

        AuthResponse caller = owner;
        if (role != TenantRoles.Owner)
        {
            caller = await RegisterAsync(client, $"{role}@acme.io");
            await AddTenantMemberAsync(factory, tenant.TenantId, caller.User.Id, role);
        }

        using var req = CreateTenantRequest(
            HttpMethod.Post,
            "/api/prediction-runs/historical-simulation",
            caller.AccessToken,
            tenant.TenantId);
        var res = await client.SendAsync(req);

        Assert.Equal(expectedStatus, res.StatusCode);

        if (expectedStatus == HttpStatusCode.Created)
        {
            var dto = await res.Content.ReadFromJsonAsync<PredictionRunDto>();
            Assert.NotNull(dto);

            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);

            var run = await db.PredictionRuns.SingleAsync(r => r.Id == dto.Id);
            Assert.Equal(caller.User.Id, run.InitiatedByUserId);
        }
        else
        {
            Assert.Equal(0, inference.CallCount);
        }
    }

    [Fact]
    public async Task PostHistoricalSimulation_ShouldIgnoreSpoofedUserIdInRequestBody_AndUseJwtSubClaim()
    {
        var inference = new FakeInferenceClient((records, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                new string('a', 64),
                records.Select(_ => new ChurnInferencePrediction(0.55)).ToList())));

        using var factory = CreateFactory($"sim-spoof-{Guid.NewGuid():N}", inference);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "real-owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Spoof Test", "spoof-test");
        await SeedCohortAsync(factory, tenant.TenantId, addActiveModel: true, eligibleSubscriptions: 1);

        var spoofedUserId = Guid.CreateVersion7();
        var spoofedPayload = JsonSerializer.Serialize(new
        {
            initiatedByUserId = spoofedUserId,
            userId = spoofedUserId
        });

        using var req = CreateTenantRequest(
            HttpMethod.Post,
            "/api/prediction-runs/historical-simulation",
            owner.AccessToken,
            tenant.TenantId,
            new StringContent(spoofedPayload, Encoding.UTF8, "application/json"));

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var dto = await res.Content.ReadFromJsonAsync<PredictionRunDto>();
        Assert.NotNull(dto);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
        setter.SetTenant(tenant.TenantId, TenantRoles.Owner);

        var run = await db.PredictionRuns.SingleAsync(r => r.Id == dto.Id);
        Assert.Equal(owner.User.Id, run.InitiatedByUserId);
        Assert.NotEqual(spoofedUserId, run.InitiatedByUserId);
    }

    [Fact]
    public async Task PostHistoricalSimulation_ShouldEnforceTenantIsolation()
    {
        var inference = new FakeInferenceClient((records, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                new string('a', 64),
                records.Select(_ => new ChurnInferencePrediction(0.42)).ToList())));

        using var factory = CreateFactory($"sim-iso-{Guid.NewGuid():N}", inference);
        using var client = factory.CreateClient();

        var ownerA = await RegisterAsync(client, "a@acme.io");
        var ownerB = await RegisterAsync(client, "b@beta.io");
        var tenantA = await CreateTenantAsync(client, ownerA.AccessToken, "Acme", "acme");
        var tenantB = await CreateTenantAsync(client, ownerB.AccessToken, "Beta", "beta");

        await SeedCohortAsync(factory, tenantA.TenantId, addActiveModel: true, eligibleSubscriptions: 1);
        await SeedCohortAsync(factory, tenantB.TenantId, addActiveModel: false, eligibleSubscriptions: 3);

        // Owner A cannot execute simulation on Tenant B -> 404
        using var crossTenantReq = CreateTenantRequest(
            HttpMethod.Post,
            "/api/prediction-runs/historical-simulation",
            ownerA.AccessToken,
            tenantB.TenantId);
        var crossTenantRes = await client.SendAsync(crossTenantReq);
        Assert.Equal(HttpStatusCode.NotFound, crossTenantRes.StatusCode);
        Assert.Equal(0, inference.CallCount);

        // Owner A executes simulation on Tenant A -> scores ONLY Tenant A's 1 subscription
        using var validReq = CreateTenantRequest(
            HttpMethod.Post,
            "/api/prediction-runs/historical-simulation",
            ownerA.AccessToken,
            tenantA.TenantId);
        var validRes = await client.SendAsync(validReq);
        Assert.Equal(HttpStatusCode.Created, validRes.StatusCode);

        var runA = await validRes.Content.ReadFromJsonAsync<PredictionRunDto>();
        Assert.NotNull(runA);
        Assert.Equal(tenantA.TenantId, runA.TenantId);
        Assert.Equal(1, runA.TotalScored);

        // Owner B cannot see Tenant A's run
        using var ownerBGetRunA = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{runA.Id}",
            ownerB.AccessToken,
            tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(ownerBGetRunA)).StatusCode);
    }
}
