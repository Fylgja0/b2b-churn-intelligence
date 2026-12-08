using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.Interventions;

public sealed class InterventionRecommendationEndpointsTests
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

    private static ModelVersion CreateModelVersion() => new()
    {
        Id = Guid.CreateVersion7(),
        Version = $"v-{Guid.NewGuid():N}",
        ModelName = "gradient_boosting",
        ConfigurationKey = "balanced_gb_region_excluded",
        TargetName = "target_churn_365d",
        CalibrationMethod = "sigmoid",
        Scenario = "region_excluded",
        ArtifactLocation = "s3://models/v1/model.joblib",
        ArtifactSha256 = new string('a', 64),
        ObservationDate = new DateOnly(2024, 12, 31),
        DatasetCutoffDate = new DateOnly(2025, 12, 31),
        ValidationStatus = "validated",
        IsActive = true,
        FeatureSchema = "{\"features\":[\"segment\"]}",
        ModelParameters = "{\"n_estimators\":100}",
        CreatedAt = DateTimeOffset.UtcNow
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
        Seats = 20,
        SubscriptionStartDate = new DateOnly(2024, 2, 1),
        Metadata = "{\"secret\":\"sub_internal\"}",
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
        int rankPosition) => new()
    {
        Id = Guid.CreateVersion7(),
        TenantId = tenantId,
        PredictionRunId = runId,
        SubscriptionId = subscriptionId,
        ChurnProbability = probability,
        RankPosition = rankPosition,
        InputFeatures = "{\"segment\":\"Enterprise\"}",
        ScoredAt = DateTimeOffset.UtcNow,
        CreatedAt = DateTimeOffset.UtcNow
    };

    private static InterventionRecommendation CreateRecommendation(
        Guid tenantId,
        Guid predictionId,
        int priorityRank,
        string status,
        string ruleCode,
        Guid? assignedToUserId = null,
        Guid? id = null) => new()
    {
        Id = id ?? Guid.CreateVersion7(),
        TenantId = tenantId,
        ChurnPredictionId = predictionId,
        AssignedToUserId = assignedToUserId,
        RecommendationType = "executive_outreach",
        RuleCode = ruleCode,
        PriorityRank = priorityRank,
        TopKCutoffPct = 10.00m,
        Status = status,
        RuleContext = "{\"mrr_tier\":\"enterprise\"}",
        RecommendedAt = new DateTimeOffset(2025, 2, 1, 10, 0, 0, TimeSpan.Zero),
        UpdatedAt = new DateTimeOffset(2025, 2, 1, 10, 5, 0, TimeSpan.Zero)
    };

    [Fact]
    public async Task List_ShouldPaginateAndOrderDeterministicallyByPriorityRankAndId()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion();
        var acc = CreateAccount(tenant.TenantId, "ACC-1");
        var sub = CreateSubscription(tenant.TenantId, acc.Id, "SUB-1");
        var run = CreatePredictionRun(tenant.TenantId, mv.Id);
        var pred = CreatePrediction(tenant.TenantId, run.Id, sub.Id, 0.90m, 1);

        var idTieLow = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var idTieHigh = Guid.Parse("00000000-0000-0000-0000-000000000002");

        var recRank3 = CreateRecommendation(tenant.TenantId, pred.Id, 3, InterventionRecommendationStatuses.Pending, "RULE_3");
        var recRank2High = CreateRecommendation(tenant.TenantId, pred.Id, 2, InterventionRecommendationStatuses.InProgress, "RULE_2B", owner.User.Id, idTieHigh);
        var recRank2Low = CreateRecommendation(tenant.TenantId, pred.Id, 2, InterventionRecommendationStatuses.Completed, "RULE_2A", null, idTieLow);
        var recRank1 = CreateRecommendation(tenant.TenantId, pred.Id, 1, InterventionRecommendationStatuses.Dismissed, "RULE_1");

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
            db.InterventionRecommendations.AddRange(recRank3, recRank2High, recRank2Low, recRank1);
            await db.SaveChangesAsync();
        }

        // Page 1, pageSize 2 -> recRank1, recRank2Low
        using var page1Req = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/recommendations?page=1&pageSize=2",
            owner.AccessToken,
            tenant.TenantId);
        var page1Res = await client.SendAsync(page1Req);
        Assert.Equal(HttpStatusCode.OK, page1Res.StatusCode);

        var page1 = await page1Res.Content.ReadFromJsonAsync<PagedResult<InterventionRecommendationDto>>();
        Assert.NotNull(page1);
        Assert.Equal(4, page1.TotalCount);
        Assert.Equal([recRank1.Id, recRank2Low.Id], page1.Items.Select(x => x.Id).ToArray());

        // Page 2, pageSize 2 -> recRank2High, recRank3
        using var page2Req = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/recommendations?page=2&pageSize=2",
            owner.AccessToken,
            tenant.TenantId);
        var page2Res = await client.SendAsync(page2Req);
        Assert.Equal(HttpStatusCode.OK, page2Res.StatusCode);

        var page2 = await page2Res.Content.ReadFromJsonAsync<PagedResult<InterventionRecommendationDto>>();
        Assert.NotNull(page2);
        Assert.Equal([recRank2High.Id, recRank3.Id], page2.Items.Select(x => x.Id).ToArray());

        // Large page overflow protection
        using var overflowReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/recommendations?page={int.MaxValue}&pageSize=20",
            owner.AccessToken,
            tenant.TenantId);
        var overflowRes = await client.SendAsync(overflowReq);
        Assert.Equal(HttpStatusCode.OK, overflowRes.StatusCode);

        var overflow = await overflowRes.Content.ReadFromJsonAsync<PagedResult<InterventionRecommendationDto>>();
        Assert.NotNull(overflow);
        Assert.Empty(overflow.Items);
        Assert.Equal(4, overflow.TotalCount);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("in_progress")]
    [InlineData("completed")]
    [InlineData("dismissed")]
    public async Task List_ShouldFilterByStatus(string status)
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion();
        var acc = CreateAccount(tenant.TenantId, "ACC-1");
        var sub = CreateSubscription(tenant.TenantId, acc.Id, "SUB-1");
        var run = CreatePredictionRun(tenant.TenantId, mv.Id);
        var pred = CreatePrediction(tenant.TenantId, run.Id, sub.Id, 0.90m, 1);

        var rPending = CreateRecommendation(tenant.TenantId, pred.Id, 1, InterventionRecommendationStatuses.Pending, "R1");
        var rInProgress = CreateRecommendation(tenant.TenantId, pred.Id, 2, InterventionRecommendationStatuses.InProgress, "R2");
        var rCompleted = CreateRecommendation(tenant.TenantId, pred.Id, 3, InterventionRecommendationStatuses.Completed, "R3");
        var rDismissed = CreateRecommendation(tenant.TenantId, pred.Id, 4, InterventionRecommendationStatuses.Dismissed, "R4");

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
            db.InterventionRecommendations.AddRange(rPending, rInProgress, rCompleted, rDismissed);
            await db.SaveChangesAsync();
        }

        using var req = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}/recommendations?status=%20{status}%20",
            owner.AccessToken,
            tenant.TenantId);
        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var paged = await res.Content.ReadFromJsonAsync<PagedResult<InterventionRecommendationDto>>();
        Assert.NotNull(paged);
        Assert.Single(paged.Items);
        Assert.Equal(status, paged.Items[0].Status);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page=-1")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("status=invalid_status")]
    [InlineData("status=unknown")]
    public async Task List_ShouldReturnBadRequest_ForInvalidPaginationOrStatus(string query)
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        using var req = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{Guid.CreateVersion7()}/recommendations?{query}",
            owner.AccessToken,
            tenant.TenantId);
        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task GetById_AndNotFoundScenarios_ShouldBehaveCorrectly()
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
        var pred1 = CreatePrediction(tenant.TenantId, run1.Id, sub.Id, 0.850000m, 1);
        var rec1 = CreateRecommendation(
            tenant.TenantId,
            pred1.Id,
            1,
            InterventionRecommendationStatuses.Pending,
            "HIGH_RISK",
            assignedToUserId: owner.User.Id);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);

            db.ModelVersions.Add(mv);
            db.Accounts.Add(acc);
            db.Subscriptions.Add(sub);
            db.PredictionRuns.AddRange(run1, run2);
            db.ChurnPredictions.Add(pred1);
            db.InterventionRecommendations.Add(rec1);
            await db.SaveChangesAsync();
        }

        // Valid detail request
        using var getReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run1.Id}/recommendations/{rec1.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var getRes = await client.SendAsync(getReq);
        Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);

        var rawJson = await getRes.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(rawJson))
        {
            var predictionEl = doc.RootElement.GetProperty("prediction");
            Assert.False(predictionEl.TryGetProperty("inputFeatures", out _));
            var subEl = predictionEl.GetProperty("subscription");
            Assert.False(subEl.TryGetProperty("metadata", out _));
            var accEl = subEl.GetProperty("account");
            Assert.False(accEl.TryGetProperty("metadata", out _));
        }

        var dto = JsonSerializer.Deserialize<InterventionRecommendationDto>(
            rawJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(dto);
        Assert.Equal(rec1.Id, dto.Id);
        Assert.Equal(tenant.TenantId, dto.TenantId);
        Assert.Equal(pred1.Id, dto.ChurnPredictionId);
        Assert.Equal(owner.User.Id, dto.AssignedToUserId);
        Assert.Equal("executive_outreach", dto.RecommendationType);
        Assert.Equal("HIGH_RISK", dto.RuleCode);
        Assert.Equal(1, dto.PriorityRank);
        Assert.Equal(10.00m, dto.TopKCutoffPct);
        Assert.Equal(InterventionRecommendationStatuses.Pending, dto.Status);
        Assert.Equal(rec1.RuleContext, dto.RuleContext);
        Assert.Equal(0.850000m, dto.Prediction.ChurnProbability);
        Assert.Equal("SUB-001", dto.Prediction.Subscription.ExternalSubscriptionId);
        Assert.Equal("ACC-001", dto.Prediction.Subscription.Account.ExternalAccountId);

        // Missing recommendation -> 404
        using var missingRecReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run1.Id}/recommendations/{Guid.CreateVersion7()}",
            owner.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(missingRecReq)).StatusCode);

        // Recommendation belongs to run1, requested under run2 -> 404
        using var wrongRunReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run2.Id}/recommendations/{rec1.Id}",
            owner.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(wrongRunReq)).StatusCode);

        // Missing run in list -> 404
        using var missingRunListReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{Guid.CreateVersion7()}/recommendations",
            owner.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(missingRunListReq)).StatusCode);

        // Existing run with no recommendations -> 200 empty
        using var emptyRunListReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run2.Id}/recommendations",
            owner.AccessToken,
            tenant.TenantId);
        var emptyRunListRes = await client.SendAsync(emptyRunListReq);
        Assert.Equal(HttpStatusCode.OK, emptyRunListRes.StatusCode);
        var emptyPaged = await emptyRunListRes.Content.ReadFromJsonAsync<PagedResult<InterventionRecommendationDto>>();
        Assert.NotNull(emptyPaged);
        Assert.Empty(emptyPaged.Items);
    }

    [Fact]
    public async Task TenantIsolation_AndAuthAndViewerRole_ShouldBeEnforced()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var ownerA = await RegisterAsync(client, "a@acme.io");
        var ownerB = await RegisterAsync(client, "b@beta.io");
        var viewerB = await RegisterAsync(client, "viewer-b@beta.io");
        var tenantA = await CreateTenantAsync(client, ownerA.AccessToken, "Acme", "acme");
        var tenantB = await CreateTenantAsync(client, ownerB.AccessToken, "Beta", "beta");

        var mv = CreateModelVersion();
        var accB = CreateAccount(tenantB.TenantId, "ACC-B");
        var subB = CreateSubscription(tenantB.TenantId, accB.Id, "SUB-B");
        var runB = CreatePredictionRun(tenantB.TenantId, mv.Id);
        var predB = CreatePrediction(tenantB.TenantId, runB.Id, subB.Id, 0.80m, 1);
        var recB = CreateRecommendation(tenantB.TenantId, predB.Id, 1, InterventionRecommendationStatuses.Pending, "RULE_B");

        using (var scopeB = factory.Services.CreateScope())
        {
            var db = scopeB.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scopeB.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenantB.TenantId, TenantRoles.Owner);

            db.TenantMembers.Add(new TenantMember
            {
                TenantId = tenantB.TenantId,
                UserId = viewerB.User.Id,
                Role = TenantRoles.Viewer,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            db.ModelVersions.Add(mv);
            db.Accounts.Add(accB);
            db.Subscriptions.Add(subB);
            db.PredictionRuns.Add(runB);
            db.ChurnPredictions.Add(predB);
            db.InterventionRecommendations.Add(recB);
            await db.SaveChangesAsync();
        }

        // Cross-tenant list & detail under Tenant A -> 404
        using var crossList = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}/recommendations",
            ownerA.AccessToken, tenantA.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossList)).StatusCode);

        using var crossDetail = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}/recommendations/{recB.Id}",
            ownerA.AccessToken, tenantA.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossDetail)).StatusCode);

        // Tenant header spoofing -> 404
        using var spoofList = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}/recommendations",
            ownerA.AccessToken, tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(spoofList)).StatusCode);

        using var spoofDetail = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}/recommendations/{recB.Id}",
            ownerA.AccessToken, tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(spoofDetail)).StatusCode);

        // Missing tenant header -> 400
        using var noHeaderList = new HttpRequestMessage(HttpMethod.Get, $"/api/prediction-runs/{runB.Id}/recommendations");
        noHeaderList.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerB.AccessToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(noHeaderList)).StatusCode);

        // Unauthenticated -> 401
        using var unauthList = new HttpRequestMessage(HttpMethod.Get, $"/api/prediction-runs/{runB.Id}/recommendations");
        unauthList.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenantB.TenantId.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(unauthList)).StatusCode);

        // Viewer role -> 200 on list and detail
        using var viewerList = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}/recommendations",
            viewerB.AccessToken, tenantB.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(viewerList)).StatusCode);

        using var viewerDetail = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}/recommendations/{recB.Id}",
            viewerB.AccessToken, tenantB.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(viewerDetail)).StatusCode);
    }
}
