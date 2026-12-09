using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.PredictionRuns;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.PredictionRuns;

public sealed class HistoricalCohortEndpointAndValidationTests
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

    private static ModelVersion CreateModelVersion(string version, bool isActive) => new()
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

    [Fact]
    public async Task PreviewEndpoint_ShouldReturnSummaryOnly_WithoutCustomerRecords()
    {
        using var factory = CreateFactory($"cohort-preview-ok-{Guid.NewGuid():N}");
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "preview-owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Preview Tenant", "preview-tenant");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantSetter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            tenantSetter.SetTenant(tenant.TenantId, TenantRoles.Owner);

            db.ModelVersions.Add(CreateModelVersion("1.0.0-prototype", isActive: true));

            var now = DateTimeOffset.UtcNow;
            var account = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenant.TenantId,
                ExternalAccountId = "A-001",
                Segment = "enterprise",
                AcquisitionChannel = "referral",
                AccountCreatedDate = new DateOnly(2023, 1, 1),
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Accounts.Add(account);

            db.Subscriptions.AddRange(
                new Subscription
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenant.TenantId,
                    AccountId = account.Id,
                    ExternalSubscriptionId = "S-ELIGIBLE",
                    PlanName = "Growth",
                    Status = SubscriptionStatuses.Active,
                    MrrAmount = 199m,
                    SubscriptionStartDate = new DateOnly(2024, 6, 1),
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new Subscription
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenant.TenantId,
                    AccountId = account.Id,
                    ExternalSubscriptionId = "S-AFTER",
                    PlanName = "Growth",
                    Status = SubscriptionStatuses.Active,
                    MrrAmount = 199m,
                    SubscriptionStartDate = new DateOnly(2025, 2, 1),
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new Subscription
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenant.TenantId,
                    AccountId = account.Id,
                    ExternalSubscriptionId = "S-ENDED",
                    PlanName = "Growth",
                    Status = SubscriptionStatuses.Cancelled,
                    MrrAmount = 199m,
                    SubscriptionStartDate = new DateOnly(2024, 1, 1),
                    SubscriptionEndDate = new DateOnly(2024, 12, 31),
                    CreatedAt = now,
                    UpdatedAt = now
                });

            await db.SaveChangesAsync();
        }

        using var req = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/prediction-runs/historical-cohort/preview",
            owner.AccessToken,
            tenant.TenantId);
        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var rawJson = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;

        Assert.Equal("1.0.0-prototype", root.GetProperty("modelVersion").GetString());
        Assert.Equal("2024-12-31", root.GetProperty("observationDate").GetString());
        Assert.Equal("2025-12-31", root.GetProperty("datasetCutoffDate").GetString());
        Assert.Equal(3, root.GetProperty("totalSubscriptions").GetInt32());
        Assert.Equal(1, root.GetProperty("eligibleSubscriptions").GetInt32());
        Assert.Equal(1, root.GetProperty("excludedStartedAfterObservationDate").GetInt32());
        Assert.Equal(1, root.GetProperty("excludedEndedOnOrBeforeObservationDate").GetInt32());
        Assert.Equal(1, root.GetProperty("preparedRecordCount").GetInt32());

        // Must NOT expose customer-level records, subscriptionId, or internal modelVersionId
        Assert.False(root.TryGetProperty("records", out _));
        Assert.False(root.TryGetProperty("subscriptionId", out _));
        Assert.False(root.TryGetProperty("modelVersionId", out _));
    }

    [Fact]
    public async Task PreviewEndpoint_ShouldReturn404_WhenNoActiveModel_And409_WhenMultipleActiveModels()
    {
        using var factory = CreateFactory($"cohort-preview-model-err-{Guid.NewGuid():N}");
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "preview-err@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Preview Err Tenant", "preview-err-tenant");

        using (var req404 = CreateTenantRequestMessage(
                   HttpMethod.Get,
                   "/api/prediction-runs/historical-cohort/preview",
                   owner.AccessToken,
                   tenant.TenantId))
        {
            var res404 = await client.SendAsync(req404);
            Assert.Equal(HttpStatusCode.NotFound, res404.StatusCode);
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.ModelVersions.AddRange(
                CreateModelVersion("1.0.0-a", isActive: true),
                CreateModelVersion("1.0.1-b", isActive: true));
            await db.SaveChangesAsync();
        }

        using var req409 = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/prediction-runs/historical-cohort/preview",
            owner.AccessToken,
            tenant.TenantId);
        var res409 = await client.SendAsync(req409);
        Assert.Equal(HttpStatusCode.Conflict, res409.StatusCode);
    }

    [Fact]
    public async Task PreviewEndpoint_ShouldRequireAuthAndTenantHeader()
    {
        using var factory = CreateFactory($"cohort-preview-auth-{Guid.NewGuid():N}");
        using var client = factory.CreateClient();

        var unauthRes = await client.GetAsync("/api/prediction-runs/historical-cohort/preview");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthRes.StatusCode);

        var owner = await RegisterAsync(client, "preview-auth@acme.io");
        using var noTenantReq = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/prediction-runs/historical-cohort/preview");
        noTenantReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.AccessToken);
        var noTenantRes = await client.SendAsync(noTenantReq);
        Assert.Equal(HttpStatusCode.BadRequest, noTenantRes.StatusCode);
    }

    [Fact]
    public async Task PrepareHistoricalCohortAsync_ShouldThrowDataIntegrityError_WhenAccountJoinLosesRecord()
    {
        var tenantId = Guid.CreateVersion7();
        var tenantContext = new TenantContext();
        tenantContext.SetTenant(tenantId, TenantRoles.Owner);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"cohort-join-loss-{Guid.NewGuid():N}")
            .Options;

        await using var db = new AppDbContext(options, tenantContext);
        db.ModelVersions.Add(CreateModelVersion("1.0.0-prototype", isActive: true));

        var now = DateTimeOffset.UtcNow;
        db.Subscriptions.Add(new Subscription
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            AccountId = Guid.CreateVersion7(), // Missing account triggers join loss
            ExternalSubscriptionId = "S-ORPHAN",
            PlanName = "Growth",
            Status = SubscriptionStatuses.Active,
            MrrAmount = 199m,
            SubscriptionStartDate = new DateOnly(2024, 6, 1),
            CreatedAt = now,
            UpdatedAt = now
        });

        await db.SaveChangesAsync();

        var service = new HistoricalCohortService(db, tenantContext);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.PrepareHistoricalCohortAsync());
        Assert.Contains("Account join record loss", ex.Message);
    }

    [Theory]
    [InlineData("segment", "")]
    [InlineData("segment", "   ")]
    [InlineData("acquisition_channel", "")]
    [InlineData("acquisition_channel", "   ")]
    [InlineData("plan_name", "")]
    [InlineData("plan_name", "   ")]
    public Task PrepareHistoricalCohortAsync_ShouldThrowInvalidOperation_WhenCategoricalFeatureIsEmptyOrWhitespace(
        string featureName,
        string invalidValue)
    {
        return AssertCategoricalValidationFailsAsync(featureName, invalidValue);
    }

    [Theory]
    [InlineData("segment")]
    [InlineData("acquisition_channel")]
    [InlineData("plan_name")]
    public Task PrepareHistoricalCohortAsync_ShouldThrowInvalidOperation_WhenCategoricalFeatureExceedsMaxLength(
        string featureName)
    {
        return AssertCategoricalValidationFailsAsync(featureName, new string('a', 65));
    }

    private static async Task AssertCategoricalValidationFailsAsync(
        string featureName,
        string invalidValue)
    {
        var tenantId = Guid.CreateVersion7();
        var tenantContext = new TenantContext();
        tenantContext.SetTenant(tenantId, TenantRoles.Owner);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"cohort-cat-validation-{Guid.NewGuid():N}")
            .Options;

        await using var db = new AppDbContext(options, tenantContext);
        db.ModelVersions.Add(CreateModelVersion("1.0.0-prototype", isActive: true));

        var now = DateTimeOffset.UtcNow;
        var account = new Account
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ExternalAccountId = "A-CAT",
            Segment = featureName == "segment" ? invalidValue : "enterprise",
            AcquisitionChannel = featureName == "acquisition_channel" ? invalidValue : "referral",
            AccountCreatedDate = new DateOnly(2023, 1, 1),
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Accounts.Add(account);

        db.Subscriptions.Add(new Subscription
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            AccountId = account.Id,
            ExternalSubscriptionId = "S-CAT",
            PlanName = featureName == "plan_name" ? invalidValue : "Growth",
            Status = SubscriptionStatuses.Active,
            MrrAmount = 199m,
            SubscriptionStartDate = new DateOnly(2024, 6, 1),
            CreatedAt = now,
            UpdatedAt = now
        });

        await db.SaveChangesAsync();

        var service = new HistoricalCohortService(db, tenantContext);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.PrepareHistoricalCohortAsync());
        Assert.Contains(featureName, ex.Message);
    }
}
