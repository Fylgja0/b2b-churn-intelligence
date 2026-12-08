using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.ChurnPredictions;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.ChurnPredictions;

public sealed class ChurnPredictionEndpointsTests
{
    private static WebApplicationFactory<Program> CreateFactory(string databaseName)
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

                services.AddDbContext<AppDbContext>(options =>
                    options.UseInMemoryDatabase(databaseName));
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

    private static HttpRequestMessage CreateTenantRequestMessage(
        HttpMethod method,
        string uri,
        string token,
        Guid tenantId)
    {
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenantId.ToString());
        return req;
    }

    private static ModelVersion CreateModelVersion(string version = "1.0.0") => new()
    {
        Id = Guid.CreateVersion7(),
        Version = version,
        ModelName = "gradient_boosting",
        ConfigurationKey = "balanced_gb_region_excluded",
        TargetName = "target_churn_365d",
        CalibrationMethod = "sigmoid",
        Scenario = "region_excluded",
        ArtifactLocation = $"s3://models/{version}/model.joblib",
        ArtifactSha256 = new string('a', 64),
        ObservationDate = new DateOnly(2024, 12, 31),
        DatasetCutoffDate = new DateOnly(2025, 12, 31),
        ValidationStatus = "validated",
        IsActive = true,
        FeatureSchema = "{\"features\":[\"segment\",\"plan_name\"]}",
        ModelParameters = "{\"n_estimators\":100}",
        CreatedAt = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)
    };

    private static Account CreateAccount(Guid tenantId, string externalId) => new()
    {
        Id = Guid.CreateVersion7(),
        TenantId = tenantId,
        ExternalAccountId = externalId,
        AccountName = $"Account {externalId}",
        Segment = "Enterprise",
        AcquisitionChannel = "organic",
        Region = "EU",
        AccountCreatedDate = new DateOnly(2024, 1, 1),
        Metadata = "{\"secret\":\"account_internal\"}",
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow
    };

    private static Subscription CreateSubscription(Guid tenantId, Guid accountId, string externalId) => new()
    {
        Id = Guid.CreateVersion7(),
        TenantId = tenantId,
        AccountId = accountId,
        ExternalSubscriptionId = externalId,
        PlanName = "Scale",
        Status = SubscriptionStatuses.Active,
        MrrAmount = 499.00m,
        Seats = 25,
        SubscriptionStartDate = new DateOnly(2024, 2, 1),
        SubscriptionEndDate = null,
        Metadata = "{\"secret\":\"subscription_internal\"}",
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow
    };

    private static PredictionRun CreatePredictionRun(Guid tenantId, Guid modelVersionId) => new()
    {
        Id = Guid.CreateVersion7(),
        TenantId = tenantId,
        ModelVersionId = modelVersionId,
        RunType = "batch_scoring",
        ObservationDate = new DateOnly(2024, 12, 31),
        Status = "completed",
        TotalScored = 1,
        StartedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
        CompletedAt = DateTimeOffset.UtcNow,
        CreatedAt = DateTimeOffset.UtcNow
    };

    private static ChurnPrediction CreatePrediction(
        Guid tenantId,
        Guid runId,
        Guid subscriptionId,
        decimal probability,
        int rankPosition,
        Guid? id = null) => new()
    {
        Id = id ?? Guid.CreateVersion7(),
        TenantId = tenantId,
        PredictionRunId = runId,
        SubscriptionId = subscriptionId,
        ChurnProbability = probability,
        RankPosition = rankPosition,
        InputFeatures = "{\"segment\":\"Enterprise\",\"acquisition_channel\":\"organic\",\"account_age_days_at_t0\":120,\"subscription_tenure_days_at_t0\":90,\"subscription_start_month\":2,\"plan_name\":\"Scale\"}",
        ScoredAt = new DateTimeOffset(2025, 2, 1, 10, 0, 0, TimeSpan.Zero),
        CreatedAt = new DateTimeOffset(2025, 2, 1, 10, 0, 1, TimeSpan.Zero)
    };

    [Fact]
    public async Task List_ShouldPaginateAndOrderDeterministicallyByRankPositionAndId()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion();
        var acc = CreateAccount(tenant.TenantId, "ACC-1");
        var sub1 = CreateSubscription(tenant.TenantId, acc.Id, "SUB-1");
        var sub2 = CreateSubscription(tenant.TenantId, acc.Id, "SUB-2");
        var sub3 = CreateSubscription(tenant.TenantId, acc.Id, "SUB-3");
        var sub4 = CreateSubscription(tenant.TenantId, acc.Id, "SUB-4");
        var run = CreatePredictionRun(tenant.TenantId, mv.Id);

        var idTieLow = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var idTieHigh = Guid.Parse("00000000-0000-0000-0000-000000000002");

        var pRank3 = CreatePrediction(tenant.TenantId, run.Id, sub1.Id, 0.300000m, 3);
        var pRank2High = CreatePrediction(tenant.TenantId, run.Id, sub2.Id, 0.650000m, 2, idTieHigh);
        var pRank2Low = CreatePrediction(tenant.TenantId, run.Id, sub3.Id, 0.650000m, 2, idTieLow);
        var pRank1 = CreatePrediction(tenant.TenantId, run.Id, sub4.Id, 0.910000m, 1);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);

            db.ModelVersions.Add(mv);
            db.Accounts.Add(acc);
            db.Subscriptions.AddRange(sub1, sub2, sub3, sub4);
            db.PredictionRuns.Add(run);
            db.ChurnPredictions.AddRange(pRank3, pRank2High, pRank2Low, pRank1);
            await db.SaveChangesAsync();
        }

        // Page 1, pageSize 2 -> pRank1, pRank2Low
        using var page1Req = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/predictions?page=1&pageSize=2",
            owner.AccessToken,
            tenant.TenantId);
        var page1Res = await client.SendAsync(page1Req);
        Assert.Equal(HttpStatusCode.OK, page1Res.StatusCode);

        var page1 = await page1Res.Content.ReadFromJsonAsync<PagedResult<ChurnPredictionDto>>();
        Assert.NotNull(page1);
        Assert.Equal(4, page1.TotalCount);
        Assert.Equal(1, page1.Page);
        Assert.Equal(2, page1.PageSize);
        Assert.Equal([pRank1.Id, pRank2Low.Id], page1.Items.Select(x => x.Id).ToArray());

        // Page 2, pageSize 2 -> pRank2High, pRank3
        using var page2Req = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/predictions?page=2&pageSize=2",
            owner.AccessToken,
            tenant.TenantId);
        var page2Res = await client.SendAsync(page2Req);
        Assert.Equal(HttpStatusCode.OK, page2Res.StatusCode);

        var page2 = await page2Res.Content.ReadFromJsonAsync<PagedResult<ChurnPredictionDto>>();
        Assert.NotNull(page2);
        Assert.Equal([pRank2High.Id, pRank3.Id], page2.Items.Select(x => x.Id).ToArray());

        // Large page number should not overflow offset
        using var overflowReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/predictions?page={int.MaxValue}&pageSize=20",
            owner.AccessToken,
            tenant.TenantId);
        var overflowRes = await client.SendAsync(overflowReq);
        Assert.Equal(HttpStatusCode.OK, overflowRes.StatusCode);

        var overflow = await overflowRes.Content.ReadFromJsonAsync<PagedResult<ChurnPredictionDto>>();
        Assert.NotNull(overflow);
        Assert.Empty(overflow.Items);
        Assert.Equal(4, overflow.TotalCount);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page=-1")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    public async Task List_ShouldReturnBadRequest_WhenPaginationParametersAreInvalid(string query)
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        using var req = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{Guid.CreateVersion7()}/predictions?{query}",
            owner.AccessToken,
            tenant.TenantId);
        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task List_ShouldReturnEmptyPagedResult_WhenRunExistsWithNoPredictions_And404WhenRunMissing()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion();
        var run = CreatePredictionRun(tenant.TenantId, mv.Id);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);
            db.ModelVersions.Add(mv);
            db.PredictionRuns.Add(run);
            await db.SaveChangesAsync();
        }

        // Existing run with 0 predictions -> 200 empty PagedResult
        using var emptyReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/predictions",
            owner.AccessToken,
            tenant.TenantId);
        var emptyRes = await client.SendAsync(emptyReq);
        Assert.Equal(HttpStatusCode.OK, emptyRes.StatusCode);

        var paged = await emptyRes.Content.ReadFromJsonAsync<PagedResult<ChurnPredictionDto>>();
        Assert.NotNull(paged);
        Assert.Empty(paged.Items);
        Assert.Equal(0, paged.TotalCount);

        // Missing run -> 404
        using var missingRunReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{Guid.CreateVersion7()}/predictions",
            owner.AccessToken,
            tenant.TenantId);
        var missingRunRes = await client.SendAsync(missingRunReq);
        Assert.Equal(HttpStatusCode.NotFound, missingRunRes.StatusCode);
    }

    [Fact]
    public async Task GetById_ShouldReturnDetailWithSummaries_And404WhenMissingOrWrongRun()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion();
        var acc = CreateAccount(tenant.TenantId, "ACC-001");
        var sub = CreateSubscription(tenant.TenantId, acc.Id, "SUB-001");
        var run1 = CreatePredictionRun(tenant.TenantId, mv.Id);
        var run2 = CreatePredictionRun(tenant.TenantId, mv.Id);
        var prediction = CreatePrediction(tenant.TenantId, run1.Id, sub.Id, 0.875000m, 1);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);

            db.ModelVersions.Add(mv);
            db.Accounts.Add(acc);
            db.Subscriptions.Add(sub);
            db.PredictionRuns.AddRange(run1, run2);
            db.ChurnPredictions.Add(prediction);
            await db.SaveChangesAsync();
        }

        // Valid detail request
        using var detailReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run1.Id}/predictions/{prediction.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var detailRes = await client.SendAsync(detailReq);
        Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);

        var dto = await detailRes.Content.ReadFromJsonAsync<ChurnPredictionDto>();
        Assert.NotNull(dto);
        Assert.Equal(prediction.Id, dto.Id);
        Assert.Equal(tenant.TenantId, dto.TenantId);
        Assert.Equal(run1.Id, dto.PredictionRunId);
        Assert.Equal(sub.Id, dto.SubscriptionId);
        Assert.Equal(0.875000m, dto.ChurnProbability);
        Assert.Equal(1, dto.RankPosition);

        Assert.NotNull(dto.Subscription);
        Assert.Equal(sub.Id, dto.Subscription.Id);
        Assert.Equal("SUB-001", dto.Subscription.ExternalSubscriptionId);
        Assert.Equal("Scale", dto.Subscription.PlanName);
        Assert.Equal(SubscriptionStatuses.Active, dto.Subscription.Status);
        Assert.Equal(499.00m, dto.Subscription.MrrAmount);
        Assert.Equal(25, dto.Subscription.Seats);

        Assert.NotNull(dto.Subscription.Account);
        Assert.Equal(acc.Id, dto.Subscription.Account.Id);
        Assert.Equal("ACC-001", dto.Subscription.Account.ExternalAccountId);
        Assert.Equal("Account ACC-001", dto.Subscription.Account.AccountName);
        Assert.Equal("Enterprise", dto.Subscription.Account.Segment);
        Assert.Equal("EU", dto.Subscription.Account.Region);

        // Missing predictionId -> 404
        using var missingPredReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run1.Id}/predictions/{Guid.CreateVersion7()}",
            owner.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(missingPredReq)).StatusCode);

        // Prediction belongs to run1, requested under run2 -> 404
        using var wrongRunReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run2.Id}/predictions/{prediction.Id}",
            owner.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(wrongRunReq)).StatusCode);
    }

    [Fact]
    public async Task TenantIsolation_ShouldBlockCrossTenantListAndDetail()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var ownerA = await RegisterAsync(client, "a@acme.io");
        var ownerB = await RegisterAsync(client, "b@beta.io");
        var tenantA = await CreateTenantAsync(client, ownerA.AccessToken, "Acme", "acme");
        var tenantB = await CreateTenantAsync(client, ownerB.AccessToken, "Beta", "beta");

        var mv = CreateModelVersion();
        var accB = CreateAccount(tenantB.TenantId, "ACC-B");
        var subB = CreateSubscription(tenantB.TenantId, accB.Id, "SUB-B");
        var runB = CreatePredictionRun(tenantB.TenantId, mv.Id);
        var predB = CreatePrediction(tenantB.TenantId, runB.Id, subB.Id, 0.750000m, 1);

        using (var scopeB = factory.Services.CreateScope())
        {
            var db = scopeB.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scopeB.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenantB.TenantId, TenantRoles.Owner);

            db.ModelVersions.Add(mv);
            db.Accounts.Add(accB);
            db.Subscriptions.Add(subB);
            db.PredictionRuns.Add(runB);
            db.ChurnPredictions.Add(predB);
            await db.SaveChangesAsync();
        }

        // Tenant A querying Tenant B's runId under Tenant A header -> 404
        using var crossListReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}/predictions",
            ownerA.AccessToken,
            tenantA.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossListReq)).StatusCode);

        using var crossDetailReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}/predictions/{predB.Id}",
            ownerA.AccessToken,
            tenantA.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossDetailReq)).StatusCode);

        // Tenant A user spoofing Tenant B header -> 404
        using var spoofListReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}/predictions",
            ownerA.AccessToken,
            tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(spoofListReq)).StatusCode);

        using var spoofDetailReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}/predictions/{predB.Id}",
            ownerA.AccessToken,
            tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(spoofDetailReq)).StatusCode);
    }

    [Fact]
    public async Task Endpoints_ShouldReturnBadRequest_WhenTenantHeaderMissing_AndUnauthorized_WhenNoToken()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var runId = Guid.CreateVersion7();
        var predId = Guid.CreateVersion7();

        // Missing tenant header -> 400
        using var listNoTenant = new HttpRequestMessage(HttpMethod.Get, $"/api/prediction-runs/{runId}/predictions");
        listNoTenant.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.AccessToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(listNoTenant)).StatusCode);

        using var detailNoTenant = new HttpRequestMessage(HttpMethod.Get, $"/api/prediction-runs/{runId}/predictions/{predId}");
        detailNoTenant.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.AccessToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(detailNoTenant)).StatusCode);

        // No auth token -> 401
        using var listUnauth = new HttpRequestMessage(HttpMethod.Get, $"/api/prediction-runs/{runId}/predictions");
        listUnauth.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenant.TenantId.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(listUnauth)).StatusCode);

        using var detailUnauth = new HttpRequestMessage(HttpMethod.Get, $"/api/prediction-runs/{runId}/predictions/{predId}");
        detailUnauth.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenant.TenantId.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(detailUnauth)).StatusCode);
    }

    [Fact]
    public async Task ViewerRole_ShouldBeAllowedToReadListAndDetail()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var viewer = await RegisterAsync(client, "viewer@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion();
        var acc = CreateAccount(tenant.TenantId, "ACC-V");
        var sub = CreateSubscription(tenant.TenantId, acc.Id, "SUB-V");
        var run = CreatePredictionRun(tenant.TenantId, mv.Id);
        var pred = CreatePrediction(tenant.TenantId, run.Id, sub.Id, 0.500000m, 1);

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
            db.ModelVersions.Add(mv);
            db.Accounts.Add(acc);
            db.Subscriptions.Add(sub);
            db.PredictionRuns.Add(run);
            db.ChurnPredictions.Add(pred);
            await db.SaveChangesAsync();
        }

        using var listReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/predictions",
            viewer.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(listReq)).StatusCode);

        using var detailReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/predictions/{pred.Id}",
            viewer.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(detailReq)).StatusCode);
    }

    [Fact]
    public async Task ApiResponses_ShouldNotExposeInputFeaturesOrMetadata()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion();
        var acc = CreateAccount(tenant.TenantId, "ACC-SEC");
        var sub = CreateSubscription(tenant.TenantId, acc.Id, "SUB-SEC");
        var run = CreatePredictionRun(tenant.TenantId, mv.Id);
        var pred = CreatePrediction(tenant.TenantId, run.Id, sub.Id, 0.800000m, 1);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);

            db.ModelVersions.Add(mv);
            db.Accounts.Add(acc);
            db.Subscriptions.Add(sub);
            db.PredictionRuns.Add(run);
            db.ChurnPredictions.Add(pred);
            await db.SaveChangesAsync();
        }

        using var listReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/predictions",
            owner.AccessToken,
            tenant.TenantId);
        var listRes = await client.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);

        using (var listJson = JsonDocument.Parse(await listRes.Content.ReadAsStringAsync()))
        {
            var items = listJson.RootElement.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            AssertNoForbiddenFields(items[0]);
        }

        using var detailReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/predictions/{pred.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var detailRes = await client.SendAsync(detailReq);
        Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);

        using (var detailJson = JsonDocument.Parse(await detailRes.Content.ReadAsStringAsync()))
        {
            AssertNoForbiddenFields(detailJson.RootElement);
        }
    }

    private static void AssertNoForbiddenFields(JsonElement predictionElement)
    {
        Assert.False(predictionElement.TryGetProperty("inputFeatures", out _), "inputFeatures must not be exposed.");

        var subscription = predictionElement.GetProperty("subscription");
        Assert.False(subscription.TryGetProperty("metadata", out _), "subscription.metadata must not be exposed.");

        var account = subscription.GetProperty("account");
        Assert.False(account.TryGetProperty("metadata", out _), "account.metadata must not be exposed.");
    }
}
