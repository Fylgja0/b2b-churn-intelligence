using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.PredictionOutcomes;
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

namespace ChurnIntelligence.Tests.PredictionOutcomes;

public sealed class PredictionOutcomeEndpointsTests
{
    private static readonly DateTimeOffset FixedUtcNow =
        new(DateTimeOffset.UtcNow.UtcTicks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);

    private static readonly DateOnly TodayUtc = DateOnly.FromDateTime(FixedUtcNow.UtcDateTime);

    private sealed class DeterministicTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;
    }

    private static WebApplicationFactory<Program> CreateFactory(
        string databaseName,
        TimeProvider? timeProvider = null)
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

                if (timeProvider is not null)
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton(timeProvider);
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

    private static HttpRequestMessage CreateTenantRequestMessage(
        HttpMethod method,
        string uri,
        string token,
        Guid tenantId,
        object? body = null)
    {
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenantId.ToString());
        if (body is not null)
        {
            req.Content = JsonContent.Create(body);
        }
        return req;
    }

    private static async Task<(Guid RunId, Guid PredictionId)> SeedPredictionAsync(
        WebApplicationFactory<Program> factory,
        Guid tenantId,
        DateOnly observationDate,
        string targetName = "target_churn_365d")
    {
        var mv = new ModelVersion
        {
            Id = Guid.CreateVersion7(),
            Version = $"v-{Guid.NewGuid():N}",
            ModelName = "gradient_boosting",
            ConfigurationKey = "balanced_gb_region_excluded",
            TargetName = targetName,
            CalibrationMethod = "sigmoid",
            Scenario = "region_excluded",
            ArtifactLocation = "s3://models/v1/model.joblib",
            ArtifactSha256 = new string('a', 64),
            ObservationDate = observationDate,
            DatasetCutoffDate = observationDate.DayNumber <= DateOnly.MaxValue.DayNumber - 365
                ? observationDate.AddDays(365)
                : DateOnly.MaxValue,
            ValidationStatus = "validated",
            IsActive = true,
            FeatureSchema = "{\"features\":[\"segment\"]}",
            ModelParameters = "{\"n_estimators\":100}",
            CreatedAt = FixedUtcNow
        };

        var acc = new Account
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ExternalAccountId = $"ACC-{Guid.NewGuid():N}",
            AccountName = "Acme",
            Segment = "Enterprise",
            AcquisitionChannel = "organic",
            AccountCreatedDate = new DateOnly(2024, 1, 1),
            CreatedAt = FixedUtcNow,
            UpdatedAt = FixedUtcNow
        };

        var sub = new Subscription
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            AccountId = acc.Id,
            ExternalSubscriptionId = $"SUB-{Guid.NewGuid():N}",
            PlanName = "Scale",
            Status = SubscriptionStatuses.Active,
            MrrAmount = 499.00m,
            Seats = 10,
            SubscriptionStartDate = new DateOnly(2024, 2, 1),
            CreatedAt = FixedUtcNow,
            UpdatedAt = FixedUtcNow
        };

        var run = new PredictionRun
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ModelVersionId = mv.Id,
            RunType = "batch_scoring",
            ObservationDate = observationDate,
            Status = "completed",
            TotalScored = 1,
            StartedAt = FixedUtcNow.AddMinutes(-2),
            CompletedAt = FixedUtcNow,
            CreatedAt = FixedUtcNow
        };

        var prediction = new ChurnPrediction
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            PredictionRunId = run.Id,
            SubscriptionId = sub.Id,
            ChurnProbability = 0.750000m,
            RankPosition = 1,
            InputFeatures = "{\"segment\":\"Enterprise\",\"acquisition_channel\":\"organic\",\"account_age_days_at_t0\":120,\"subscription_tenure_days_at_t0\":90,\"subscription_start_month\":2,\"plan_name\":\"Scale\"}",
            ScoredAt = FixedUtcNow,
            CreatedAt = FixedUtcNow
        };

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
        setter.SetTenant(tenantId, TenantRoles.Owner);

        db.ModelVersions.Add(mv);
        db.Accounts.Add(acc);
        db.Subscriptions.Add(sub);
        db.PredictionRuns.Add(run);
        db.ChurnPredictions.Add(prediction);
        await db.SaveChangesAsync();

        return (run.Id, prediction.Id);
    }

    [Fact]
    public async Task CreatePositiveOutcome_AndGet_ShouldSucceed_WithServerTimestamps()
    {
        var timeProvider = new DeterministicTimeProvider(FixedUtcNow);
        using var factory = CreateFactory(Guid.NewGuid().ToString(), timeProvider);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        var (runId, predictionId) = await SeedPredictionAsync(factory, tenant.TenantId, TodayUtc.AddDays(-120));

        // GET before creation -> 404
        using var getBeforeReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId}/predictions/{predictionId}/outcome",
            owner.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(getBeforeReq)).StatusCode);

        // POST positive outcome (include spoofed observedAt & createdAt which must be ignored)
        var outcomeDate = TodayUtc.AddDays(-60);
        using var postReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/predictions/{predictionId}/outcome",
            owner.AccessToken,
            tenant.TenantId,
            new
            {
                observedChurn = true,
                outcomeDate,
                outcomeSource = "  crm_sync  ",
                observedAt = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
                createdAt = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)
            });
        var postRes = await client.SendAsync(postReq);
        Assert.Equal(HttpStatusCode.Created, postRes.StatusCode);
        Assert.NotNull(postRes.Headers.Location);

        var created = await postRes.Content.ReadFromJsonAsync<PredictionOutcomeDto>();
        Assert.NotNull(created);
        Assert.Equal(tenant.TenantId, created.TenantId);
        Assert.Equal(predictionId, created.ChurnPredictionId);
        Assert.True(created.ObservedChurn);
        Assert.Equal(outcomeDate, created.OutcomeDate);
        Assert.Equal("crm_sync", created.OutcomeSource);
        Assert.Equal(FixedUtcNow, created.ObservedAt);
        Assert.Equal(FixedUtcNow, created.CreatedAt);

        // GET after creation -> 200
        using var getAfterReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId}/predictions/{predictionId}/outcome",
            owner.AccessToken,
            tenant.TenantId);
        var getAfterRes = await client.SendAsync(getAfterReq);
        Assert.Equal(HttpStatusCode.OK, getAfterRes.StatusCode);

        var fetched = await getAfterRes.Content.ReadFromJsonAsync<PredictionOutcomeDto>();
        Assert.NotNull(fetched);
        Assert.Equal(created.Id, fetched.Id);
        Assert.Equal(FixedUtcNow, fetched.ObservedAt);
    }

    [Theory]
    [InlineData("target_churn_90d", 90)]
    [InlineData("target_churn_180d", 180)]
    [InlineData("target_churn_365d", 365)]
    public async Task CreateNegativeOutcome_ShouldRespectInclusiveObservationWindow_ForAllSupportedHorizons(
        string targetName,
        int horizonDays)
    {
        var timeProvider = new DeterministicTimeProvider(FixedUtcNow); // 2026-12-08 UTC
        using var factory = CreateFactory(Guid.NewGuid().ToString(), timeProvider);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // Case 1: 1 day before inclusive window end (windowEnd = TodayUtc + 1) -> 409 Conflict
        var obsOneDayBefore = TodayUtc.AddDays(-(horizonDays - 1));
        var (runBefore, predBefore) = await SeedPredictionAsync(factory, tenant.TenantId, obsOneDayBefore, targetName);
        using var beforeReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runBefore}/predictions/{predBefore}/outcome",
            owner.AccessToken,
            tenant.TenantId,
            new CreatePredictionOutcomeRequest(false, null, "historical_dataset"));
        var beforeRes = await client.SendAsync(beforeReq);
        Assert.Equal(HttpStatusCode.Conflict, beforeRes.StatusCode);
        var beforeBody = await beforeRes.Content.ReadAsStringAsync();
        Assert.Contains($"{horizonDays}-day", beforeBody);

        // Case 2: On the inclusive window end date itself (windowEnd == TodayUtc) -> 409 Conflict
        var obsOnWindowEnd = TodayUtc.AddDays(-horizonDays);
        var (runOnEnd, predOnEnd) = await SeedPredictionAsync(factory, tenant.TenantId, obsOnWindowEnd, targetName);
        using var onEndReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runOnEnd}/predictions/{predOnEnd}/outcome",
            owner.AccessToken,
            tenant.TenantId,
            new CreatePredictionOutcomeRequest(false, null, "historical_dataset"));
        var onEndRes = await client.SendAsync(onEndReq);
        Assert.Equal(HttpStatusCode.Conflict, onEndRes.StatusCode);
        var onEndBody = await onEndRes.Content.ReadAsStringAsync();
        Assert.Contains($"{horizonDays}-day", onEndBody);
        Assert.Contains(TodayUtc.ToString("yyyy-MM-dd"), onEndBody);
        Assert.Contains(TodayUtc.AddDays(1).ToString("yyyy-MM-dd"), onEndBody);

        // Case 3: First UTC calendar day after inclusive window completion (windowEnd == TodayUtc - 1) -> 201 Created
        var obsCompleted = TodayUtc.AddDays(-(horizonDays + 1));
        var (runCompleted, predCompleted) = await SeedPredictionAsync(factory, tenant.TenantId, obsCompleted, targetName);
        using var completedReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runCompleted}/predictions/{predCompleted}/outcome",
            owner.AccessToken,
            tenant.TenantId,
            new CreatePredictionOutcomeRequest(false, null, "manual_review"));
        var completedRes = await client.SendAsync(completedReq);
        Assert.Equal(HttpStatusCode.Created, completedRes.StatusCode);
        var completedDto = await completedRes.Content.ReadFromJsonAsync<PredictionOutcomeDto>();
        Assert.NotNull(completedDto);
        Assert.False(completedDto.ObservedChurn);
        Assert.Null(completedDto.OutcomeDate);
    }

    [Theory]
    [InlineData("target_churn_90d", 90)]
    [InlineData("target_churn_180d", 180)]
    [InlineData("target_churn_365d", 365)]
    public async Task CreatePositiveOutcome_ShouldValidateDateBoundariesAndFutureDates_ForAllSupportedHorizons(
        string targetName,
        int horizonDays)
    {
        var timeProvider = new DeterministicTimeProvider(FixedUtcNow); // 2026-12-08 UTC
        using var factory = CreateFactory(Guid.NewGuid().ToString(), timeProvider);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // Observation date far enough in the past that windowEnd <= TodayUtc regardless of run date
        var obsDate = TodayUtc.AddDays(-(horizonDays + 10));
        var windowEnd = obsDate.AddDays(horizonDays);

        // 1. OutcomeDate before T0 -> 400 (OutcomeDate)
        var (runBeforeT0, predBeforeT0) = await SeedPredictionAsync(factory, tenant.TenantId, obsDate, targetName);
        using var reqBeforeT0 = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runBeforeT0}/predictions/{predBeforeT0}/outcome",
            owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, obsDate.AddDays(-1), "crm_sync"));
        var resBeforeT0 = await client.SendAsync(reqBeforeT0);
        Assert.Equal(HttpStatusCode.BadRequest, resBeforeT0.StatusCode);
        Assert.Contains("OutcomeDate", await resBeforeT0.Content.ReadAsStringAsync());

        // 2. OutcomeDate equal to T0 -> 400 (OutcomeDate)
        using var reqEqualT0 = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runBeforeT0}/predictions/{predBeforeT0}/outcome",
            owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, obsDate, "crm_sync"));
        var resEqualT0 = await client.SendAsync(reqEqualT0);
        Assert.Equal(HttpStatusCode.BadRequest, resEqualT0.StatusCode);
        Assert.Contains("OutcomeDate", await resEqualT0.Content.ReadAsStringAsync());

        // 3. OutcomeDate one day after window end -> 400 (OutcomeDate)
        using var reqAfterWindow = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runBeforeT0}/predictions/{predBeforeT0}/outcome",
            owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, windowEnd.AddDays(1), "crm_sync"));
        var resAfterWindow = await client.SendAsync(reqAfterWindow);
        Assert.Equal(HttpStatusCode.BadRequest, resAfterWindow.StatusCode);
        Assert.Contains("OutcomeDate", await resAfterWindow.Content.ReadAsStringAsync());

        // 4. OutcomeDate one day after T0 -> 201 Created
        using var reqDayAfterT0 = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runBeforeT0}/predictions/{predBeforeT0}/outcome",
            owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, obsDate.AddDays(1), "crm_sync"));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(reqDayAfterT0)).StatusCode);

        // 5. OutcomeDate exactly at inclusive window end -> 201 Created
        var (runExactEnd, predExactEnd) = await SeedPredictionAsync(factory, tenant.TenantId, obsDate, targetName);
        using var reqExactEnd = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runExactEnd}/predictions/{predExactEnd}/outcome",
            owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, windowEnd, "crm_sync"));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(reqExactEnd)).StatusCode);

        // 6. Future OutcomeDate (within observation window, but > TodayUtc) -> 400 (OutcomeDate)
        var recentObs = TodayUtc.AddDays(-10);
        var (runFuture, predFuture) = await SeedPredictionAsync(factory, tenant.TenantId, recentObs, targetName);
        using var reqFuture = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runFuture}/predictions/{predFuture}/outcome",
            owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, TodayUtc.AddDays(1), "crm_sync"));
        var resFuture = await client.SendAsync(reqFuture);
        Assert.Equal(HttpStatusCode.BadRequest, resFuture.StatusCode);
        Assert.Contains("OutcomeDate", await resFuture.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateOutcome_ShouldReturnBadRequest_WhenModelTargetIsUnsupported()
    {
        var timeProvider = new DeterministicTimeProvider(FixedUtcNow);
        using var factory = CreateFactory(Guid.NewGuid().ToString(), timeProvider);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        var (runId, predId) = await SeedPredictionAsync(
            factory,
            tenant.TenantId,
            new DateOnly(2025, 1, 1),
            targetName: "target_churn_730d");

        var url = $"/api/prediction-runs/{runId}/predictions/{predId}/outcome";

        using var posReq = CreateTenantRequestMessage(
            HttpMethod.Post, url, owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 1), "crm_sync"));
        var posRes = await client.SendAsync(posReq);
        Assert.Equal(HttpStatusCode.BadRequest, posRes.StatusCode);
        Assert.Contains("Unsupported model target", await posRes.Content.ReadAsStringAsync());

        using var negReq = CreateTenantRequestMessage(
            HttpMethod.Post, url, owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(false, null, "crm_sync"));
        var negRes = await client.SendAsync(negReq);
        Assert.Equal(HttpStatusCode.BadRequest, negRes.StatusCode);
        Assert.Contains("Unsupported model target", await negRes.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("target_churn_90d", 90)]
    [InlineData("target_churn_180d", 180)]
    [InlineData("target_churn_365d", 365)]
    public async Task CreateOutcome_ShouldReturnBadRequest_WhenWindowEndOverflowsDateOnlyMaxValue(
        string targetName,
        int horizonDays)
    {
        var timeProvider = new DeterministicTimeProvider(FixedUtcNow);
        using var factory = CreateFactory(Guid.NewGuid().ToString(), timeProvider);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // ObservationDate such that observationDate + horizonDays > DateOnly.MaxValue
        var overflowObs = DateOnly.MaxValue.AddDays(-horizonDays + 1);
        var (runId, predId) = await SeedPredictionAsync(factory, tenant.TenantId, overflowObs, targetName);
        var url = $"/api/prediction-runs/{runId}/predictions/{predId}/outcome";

        timeProvider.SetUtcNow(new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero));
        var futureLoginRes = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("owner@acme.io", "correct horse battery staple"));
        Assert.Equal(HttpStatusCode.OK, futureLoginRes.StatusCode);
        var futureOwner = (await futureLoginRes.Content.ReadFromJsonAsync<AuthResponse>())!;

        using var negReq = CreateTenantRequestMessage(
            HttpMethod.Post, url, futureOwner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(false, null, "historical_dataset"));
        var negRes = await client.SendAsync(negReq);
        Assert.Equal(HttpStatusCode.BadRequest, negRes.StatusCode);
        var negBody = await negRes.Content.ReadAsStringAsync();
        Assert.Contains("ObservationDate", negBody);
        Assert.Contains("representable", negBody);

        using var posReq = CreateTenantRequestMessage(
            HttpMethod.Post, url, futureOwner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, DateOnly.MaxValue, "crm_sync"));
        var posRes = await client.SendAsync(posReq);
        Assert.Equal(HttpStatusCode.BadRequest, posRes.StatusCode);
        var posBody = await posRes.Content.ReadAsStringAsync();
        Assert.Contains("ObservationDate", posBody);
        Assert.Contains("representable", posBody);
    }

    [Theory]
    [InlineData("target_churn_90d", 90)]
    [InlineData("target_churn_180d", 180)]
    [InlineData("target_churn_365d", 365)]
    public async Task CreateOutcome_ShouldHandleExactDateOnlyMaxValueWindowEnd_AcrossPositiveAndNegativeOutcomes(
        string targetName,
        int horizonDays)
    {
        var timeProvider = new DeterministicTimeProvider(FixedUtcNow);
        using var factory = CreateFactory(Guid.NewGuid().ToString(), timeProvider);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // ObservationDate such that observationDate + horizonDays == DateOnly.MaxValue (so windowEndDate + 1 overflows)
        var maxBoundaryObs = DateOnly.MaxValue.AddDays(-horizonDays);
        var (runId, predId) = await SeedPredictionAsync(factory, tenant.TenantId, maxBoundaryObs, targetName);
        var url = $"/api/prediction-runs/{runId}/predictions/{predId}/outcome";

        timeProvider.SetUtcNow(new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero));
        var futureLoginRes = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("owner@acme.io", "correct horse battery staple"));
        Assert.Equal(HttpStatusCode.OK, futureLoginRes.StatusCode);
        var futureOwner = (await futureLoginRes.Content.ReadFromJsonAsync<AuthResponse>())!;

        using var negReq = CreateTenantRequestMessage(
            HttpMethod.Post, url, futureOwner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(false, null, "historical_dataset"));
        var negRes = await client.SendAsync(negReq);
        Assert.Equal(HttpStatusCode.BadRequest, negRes.StatusCode);
        var negBody = await negRes.Content.ReadAsStringAsync();
        Assert.Contains("ObservationDate", negBody);
        Assert.Contains("representable", negBody);

        using var posReq = CreateTenantRequestMessage(
            HttpMethod.Post, url, futureOwner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, DateOnly.MaxValue, "crm_sync"));
        var posRes = await client.SendAsync(posReq);
        Assert.Equal(HttpStatusCode.Created, posRes.StatusCode);
    }

    [Fact]
    public async Task CreateOutcome_ShouldReturnBadRequest_ForInvalidInputs()
    {
        var timeProvider = new DeterministicTimeProvider(FixedUtcNow);
        using var factory = CreateFactory(Guid.NewGuid().ToString(), timeProvider);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        var (runId, predictionId) = await SeedPredictionAsync(factory, tenant.TenantId, new DateOnly(2025, 1, 1));

        var url = $"/api/prediction-runs/{runId}/predictions/{predictionId}/outcome";

        // Missing ObservedChurn
        using var missingObserved = CreateTenantRequestMessage(
            HttpMethod.Post, url, owner.AccessToken, tenant.TenantId,
            new { outcomeSource = "crm_sync" });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(missingObserved)).StatusCode);

        // ObservedChurn = true without OutcomeDate
        using var trueWithoutDate = CreateTenantRequestMessage(
            HttpMethod.Post, url, owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, null, "crm_sync"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(trueWithoutDate)).StatusCode);

        // ObservedChurn = false with OutcomeDate
        using var falseWithDate = CreateTenantRequestMessage(
            HttpMethod.Post, url, owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(false, new DateOnly(2026, 5, 1), "crm_sync"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(falseWithDate)).StatusCode);

        // Empty/whitespace OutcomeSource
        using var emptySource = CreateTenantRequestMessage(
            HttpMethod.Post, url, owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2026, 5, 1), "   "));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(emptySource)).StatusCode);

        // OutcomeSource > 64 chars
        using var longSource = CreateTenantRequestMessage(
            HttpMethod.Post, url, owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2026, 5, 1), new string('x', 65)));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(longSource)).StatusCode);
    }

    [Fact]
    public async Task CreateOutcome_ShouldReturnConflict_WhenDuplicate()
    {
        var timeProvider = new DeterministicTimeProvider(FixedUtcNow);
        using var factory = CreateFactory(Guid.NewGuid().ToString(), timeProvider);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        var (runId, predictionId) = await SeedPredictionAsync(factory, tenant.TenantId, new DateOnly(2025, 1, 1));

        var url = $"/api/prediction-runs/{runId}/predictions/{predictionId}/outcome";

        using var firstReq = CreateTenantRequestMessage(
            HttpMethod.Post, url, owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 1), "crm_sync"));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(firstReq)).StatusCode);

        using var dupReq = CreateTenantRequestMessage(
            HttpMethod.Post, url, owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 2), "manual_review"));
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(dupReq)).StatusCode);
    }

    [Fact]
    public async Task Endpoints_ShouldReturn404_WhenPredictionMissingOrWrongRun()
    {
        var timeProvider = new DeterministicTimeProvider(FixedUtcNow);
        using var factory = CreateFactory(Guid.NewGuid().ToString(), timeProvider);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        var (runId1, predId1) = await SeedPredictionAsync(factory, tenant.TenantId, new DateOnly(2025, 1, 1));
        var (runId2, _) = await SeedPredictionAsync(factory, tenant.TenantId, new DateOnly(2025, 1, 1));

        // Missing prediction -> 404 on GET and POST
        var missingPredId = Guid.CreateVersion7();
        using var getMissing = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId1}/predictions/{missingPredId}/outcome",
            owner.AccessToken, tenant.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(getMissing)).StatusCode);

        using var postMissing = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId1}/predictions/{missingPredId}/outcome",
            owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 1), "crm_sync"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(postMissing)).StatusCode);

        // Wrong runId/predictionId combination -> 404 on POST and GET
        using var postWrongRun = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId2}/predictions/{predId1}/outcome",
            owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 1), "crm_sync"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(postWrongRun)).StatusCode);

        using var getWrongRun = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId2}/predictions/{predId1}/outcome",
            owner.AccessToken, tenant.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(getWrongRun)).StatusCode);
    }

    [Fact]
    public async Task TenantIsolation_AndHeaderAndAuth_ShouldBeEnforced()
    {
        var timeProvider = new DeterministicTimeProvider(FixedUtcNow);
        using var factory = CreateFactory(Guid.NewGuid().ToString(), timeProvider);
        using var client = factory.CreateClient();

        var ownerA = await RegisterAsync(client, "a@acme.io");
        var ownerB = await RegisterAsync(client, "b@beta.io");
        var tenantA = await CreateTenantAsync(client, ownerA.AccessToken, "Acme", "acme");
        var tenantB = await CreateTenantAsync(client, ownerB.AccessToken, "Beta", "beta");

        var (runB, predB) = await SeedPredictionAsync(factory, tenantB.TenantId, new DateOnly(2025, 1, 1));

        using var createB = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runB}/predictions/{predB}/outcome",
            ownerB.AccessToken, tenantB.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 1), "crm_sync"));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(createB)).StatusCode);

        // Cross-tenant GET & POST under Tenant A -> 404
        using var crossGet = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB}/predictions/{predB}/outcome",
            ownerA.AccessToken, tenantA.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossGet)).StatusCode);

        using var crossPost = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runB}/predictions/{predB}/outcome",
            ownerA.AccessToken, tenantA.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 1), "crm_sync"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossPost)).StatusCode);

        // Tenant header spoofing (ownerA using tenantB header) -> 404
        using var spoofGet = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB}/predictions/{predB}/outcome",
            ownerA.AccessToken, tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(spoofGet)).StatusCode);

        using var spoofPost = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runB}/predictions/{predB}/outcome",
            ownerA.AccessToken, tenantB.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 1), "crm_sync"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(spoofPost)).StatusCode);

        // Missing tenant header -> 400
        using var noHeaderGet = new HttpRequestMessage(HttpMethod.Get, $"/api/prediction-runs/{runB}/predictions/{predB}/outcome");
        noHeaderGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerB.AccessToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(noHeaderGet)).StatusCode);

        using var noHeaderPost = new HttpRequestMessage(HttpMethod.Post, $"/api/prediction-runs/{runB}/predictions/{predB}/outcome")
        {
            Content = JsonContent.Create(new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 1), "crm_sync"))
        };
        noHeaderPost.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerB.AccessToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(noHeaderPost)).StatusCode);

        // Missing authentication -> 401
        using var unauthGet = new HttpRequestMessage(HttpMethod.Get, $"/api/prediction-runs/{runB}/predictions/{predB}/outcome");
        unauthGet.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenantB.TenantId.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(unauthGet)).StatusCode);

        using var unauthPost = new HttpRequestMessage(HttpMethod.Post, $"/api/prediction-runs/{runB}/predictions/{predB}/outcome")
        {
            Content = JsonContent.Create(new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 1), "crm_sync"))
        };
        unauthPost.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenantB.TenantId.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(unauthPost)).StatusCode);
    }

    [Fact]
    public async Task ViewerRole_CanGetOutcome_CannotCreateOutcome()
    {
        var timeProvider = new DeterministicTimeProvider(FixedUtcNow);
        using var factory = CreateFactory(Guid.NewGuid().ToString(), timeProvider);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var viewer = await RegisterAsync(client, "viewer@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        var (runId, predId) = await SeedPredictionAsync(factory, tenant.TenantId, new DateOnly(2025, 1, 1));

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

        // Viewer POST -> 403 Forbidden
        using var viewerPost = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/predictions/{predId}/outcome",
            viewer.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 1), "crm_sync"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(viewerPost)).StatusCode);

        // Owner creates outcome -> 201
        using var ownerPost = CreateTenantRequestMessage(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/predictions/{predId}/outcome",
            owner.AccessToken, tenant.TenantId,
            new CreatePredictionOutcomeRequest(true, new DateOnly(2025, 6, 1), "crm_sync"));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(ownerPost)).StatusCode);

        // Viewer GET -> 200 OK
        using var viewerGet = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId}/predictions/{predId}/outcome",
            viewer.AccessToken, tenant.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(viewerGet)).StatusCode);
    }
}
