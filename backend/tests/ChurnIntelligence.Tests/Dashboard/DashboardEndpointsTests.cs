using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Dashboard;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Dashboard;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.Dashboard;

public sealed class DashboardEndpointsTests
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

    private static async Task AddMemberAsync(
        HttpClient client,
        string ownerToken,
        Guid tenantId,
        string email,
        string role)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/tenancy/members")
        {
            Content = JsonContent.Create(new AddTenantMemberRequest(email, role))
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
        req.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenantId.ToString());

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    private static HttpRequestMessage CreateTenantGet(string uri, string? token, Guid? tenantId)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(token))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (tenantId.HasValue)
        {
            req.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenantId.Value.ToString());
        }

        return req;
    }

    [Fact]
    public async Task Summary_ShouldEnforceAuthTenantAndReadPolicy()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        // Unauthenticated -> 401
        using (var unauthReq = CreateTenantGet("/api/dashboard/summary", token: null, tenantId: Guid.CreateVersion7()))
        {
            var res = await client.SendAsync(unauthReq);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        var owner = await RegisterAsync(client, "owner@acme.io");
        var outsider = await RegisterAsync(client, "outsider@other.io");
        var viewer = await RegisterAsync(client, "viewer@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        await AddMemberAsync(client, owner.AccessToken, tenant.TenantId, "viewer@acme.io", TenantRoles.Viewer);

        // Missing tenant header -> 400
        using (var noTenantReq = CreateTenantGet("/api/dashboard/summary", owner.AccessToken, tenantId: null))
        {
            var res = await client.SendAsync(noTenantReq);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Inaccessible tenant -> 404
        using (var outsiderReq = CreateTenantGet("/api/dashboard/summary", outsider.AccessToken, tenant.TenantId))
        {
            var res = await client.SendAsync(outsiderReq);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        // Viewer role allowed (TenantRead) -> 200 with empty-state summary
        using (var viewerReq = CreateTenantGet("/api/dashboard/summary", viewer.AccessToken, tenant.TenantId))
        {
            var res = await client.SendAsync(viewerReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);

            var summary = await res.Content.ReadFromJsonAsync<DashboardSummaryDto>();
            Assert.NotNull(summary);
            Assert.Equal(tenant.TenantId, summary.TenantId);
            Assert.Equal(0, summary.TotalAccounts);
            Assert.Equal(0, summary.ActiveSubscriptions);
            Assert.Equal(0, summary.TotalPredictionRuns);
            Assert.Equal(0, summary.CompletedPredictionRuns);
            Assert.Equal(0, summary.OpenInterventions);
            Assert.Empty(summary.RecentPredictionRuns);
            Assert.Empty(summary.RecentOpenInterventions);
        }
    }

    [Fact]
    public async Task Summary_ShouldAggregateTenantScopedMetrics_AndPreventCrossTenantLeakage()
    {
        var dbName = Guid.NewGuid().ToString();
        using var factory = CreateFactory(dbName);
        using var client = factory.CreateClient();

        var ownerA = await RegisterAsync(client, "owner-a@acme.io");
        var ownerB = await RegisterAsync(client, "owner-b@beta.io");
        var tenantA = await CreateTenantAsync(client, ownerA.AccessToken, "Tenant A", "tenant-a");
        var tenantB = await CreateTenantAsync(client, ownerB.AccessToken, "Tenant B", "tenant-b");

        var now = DateTimeOffset.UtcNow;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantContextSetter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();

            var model = new ModelVersion
            {
                Id = Guid.CreateVersion7(),
                Version = "v1.0.0",
                ModelName = "churn_gb",
                ConfigurationKey = "default",
                TargetName = "churn_365d",
                CalibrationMethod = "sigmoid",
                Scenario = "baseline",
                ArtifactLocation = "artifacts/model.joblib",
                ArtifactSha256 = new string('a', 64),
                ObservationDate = new DateOnly(2025, 1, 1),
                DatasetCutoffDate = new DateOnly(2025, 1, 1),
                ValidationStatus = "validated",
                IsActive = true,
                FeatureSchema = "[]",
                ModelParameters = "{}",
                CreatedAt = now
            };
            db.ModelVersions.Add(model);
            await db.SaveChangesAsync();

            // Seed Tenant A
            tenantContextSetter.SetTenant(tenantA.TenantId, TenantRoles.Owner);

            var accA1 = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA.TenantId,
                ExternalAccountId = "A1",
                AccountName = "Acme Alpha",
                Segment = "Enterprise",
                AcquisitionChannel = "organic",
                AccountCreatedDate = new DateOnly(2024, 1, 1),
                CreatedAt = now,
                UpdatedAt = now
            };
            var accA2 = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA.TenantId,
                ExternalAccountId = "A2",
                AccountName = null,
                Segment = "SMB",
                AcquisitionChannel = "outbound",
                AccountCreatedDate = new DateOnly(2024, 2, 1),
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Accounts.AddRange(accA1, accA2);

            var subA1 = new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA.TenantId,
                AccountId = accA1.Id,
                ExternalSubscriptionId = "S1",
                PlanName = "Enterprise",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 500m,
                SubscriptionStartDate = new DateOnly(2024, 1, 1),
                CreatedAt = now,
                UpdatedAt = now
            };
            var subA2 = new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA.TenantId,
                AccountId = accA2.Id,
                ExternalSubscriptionId = "S2",
                PlanName = "Starter",
                Status = SubscriptionStatuses.Cancelled,
                MrrAmount = 50m,
                SubscriptionStartDate = new DateOnly(2024, 2, 1),
                SubscriptionEndDate = new DateOnly(2024, 6, 1),
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Subscriptions.AddRange(subA1, subA2);

            var runA1 = new PredictionRun
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA.TenantId,
                ModelVersionId = model.Id,
                RunType = "historical_simulation",
                ObservationDate = new DateOnly(2025, 1, 1),
                Status = "completed",
                TotalScored = 2,
                CreatedAt = now.AddHours(-2),
                CompletedAt = now.AddHours(-1)
            };
            var runA2 = new PredictionRun
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA.TenantId,
                ModelVersionId = model.Id,
                RunType = "historical_simulation",
                ObservationDate = new DateOnly(2025, 2, 1),
                Status = "failed",
                TotalScored = 0,
                CreatedAt = now.AddMinutes(-10)
            };
            db.PredictionRuns.AddRange(runA1, runA2);

            var predA1 = new ChurnPrediction
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA.TenantId,
                PredictionRunId = runA1.Id,
                SubscriptionId = subA1.Id,
                ChurnProbability = 0.72m,
                RankPosition = 1,
                InputFeatures = "{}",
                ScoredAt = now
            };
            var predA2 = new ChurnPrediction
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA.TenantId,
                PredictionRunId = runA1.Id,
                SubscriptionId = subA2.Id,
                ChurnProbability = 0.45m,
                RankPosition = 2,
                InputFeatures = "{}",
                ScoredAt = now
            };
            db.ChurnPredictions.AddRange(predA1, predA2);

            db.InterventionRecommendations.AddRange(
                new InterventionRecommendation
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantA.TenantId,
                    ChurnPredictionId = predA1.Id,
                    RecommendationType = "executive_outreach",
                    RuleCode = "TOP_K_PRIORITY",
                    PriorityRank = 1,
                    Status = InterventionRecommendationStatuses.Pending,
                    RecommendedAt = now,
                    UpdatedAt = now
                },
                new InterventionRecommendation
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantA.TenantId,
                    ChurnPredictionId = predA2.Id,
                    RecommendationType = "csm_check_in",
                    RuleCode = "TOP_K_PRIORITY",
                    PriorityRank = 2,
                    Status = InterventionRecommendationStatuses.Completed,
                    RecommendedAt = now,
                    UpdatedAt = now
                });

            await db.SaveChangesAsync();
        }

        using (var scopeB = factory.Services.CreateScope())
        {
            var db = scopeB.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantContextSetter = scopeB.ServiceProvider.GetRequiredService<ITenantContextSetter>();

            // Seed Tenant B (must not appear in Tenant A summary)
            tenantContextSetter.SetTenant(tenantB.TenantId, TenantRoles.Owner);
            var accB = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantB.TenantId,
                ExternalAccountId = "B1",
                AccountName = "Beta Corp",
                Segment = "Enterprise",
                AcquisitionChannel = "organic",
                AccountCreatedDate = new DateOnly(2024, 3, 1),
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Accounts.Add(accB);
            db.Subscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantB.TenantId,
                AccountId = accB.Id,
                ExternalSubscriptionId = "SB1",
                PlanName = "Pro",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 200m,
                SubscriptionStartDate = new DateOnly(2024, 3, 1),
                CreatedAt = now,
                UpdatedAt = now
            });
            await db.SaveChangesAsync();
        }

        using var reqA = CreateTenantGet("/api/dashboard/summary", ownerA.AccessToken, tenantA.TenantId);
        var resA = await client.SendAsync(reqA);
        Assert.Equal(HttpStatusCode.OK, resA.StatusCode);

        var summaryA = await resA.Content.ReadFromJsonAsync<DashboardSummaryDto>();
        Assert.NotNull(summaryA);
        Assert.Equal(tenantA.TenantId, summaryA.TenantId);
        Assert.Equal(2, summaryA.TotalAccounts);
        Assert.Equal(1, summaryA.ActiveSubscriptions);
        Assert.Equal(2, summaryA.TotalPredictionRuns);
        Assert.Equal(1, summaryA.CompletedPredictionRuns);
        Assert.Equal(1, summaryA.OpenInterventions);

        Assert.Equal(2, summaryA.RecentPredictionRuns.Count);
        Assert.Equal("failed", summaryA.RecentPredictionRuns[0].Status);
        Assert.Equal("v1.0.0", summaryA.RecentPredictionRuns[0].ModelVersion);

        Assert.Single(summaryA.RecentOpenInterventions);
        Assert.Equal("Acme Alpha", summaryA.RecentOpenInterventions[0].AccountDisplayName);
        Assert.Equal(InterventionRecommendationStatuses.Pending, summaryA.RecentOpenInterventions[0].Status);
    }

    [Fact]
    public async Task DashboardService_ShouldRejectEmptyTenantContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var emptyContext = new TenantContext();
        await using var db = new AppDbContext(options, emptyContext);
        var service = new DashboardService(db, emptyContext);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetSummaryAsync());
    }
}
