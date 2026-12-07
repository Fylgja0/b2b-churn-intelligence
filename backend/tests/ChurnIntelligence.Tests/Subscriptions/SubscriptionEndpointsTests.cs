using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Accounts;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Subscriptions;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.Subscriptions;

public sealed class SubscriptionEndpointsTests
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

    private static async Task<AccountDto> CreateAccountAsync(
        HttpClient client,
        string token,
        Guid tenantId,
        string externalId)
    {
        using var req = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            token,
            tenantId,
            new CreateAccountRequest(externalId, "Acme", "SMB", "organic", null, new DateOnly(2024, 1, 1), null));
        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<AccountDto>())!;
    }

    [Fact]
    public async Task SubscriptionCrud_Pagination_AndAccountImmutabilityOnUpdate_ShouldWork()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        var account1 = await CreateAccountAsync(client, owner.AccessToken, tenant.TenantId, "ACC-1");
        var account2 = await CreateAccountAsync(client, owner.AccessToken, tenant.TenantId, "ACC-2");

        // Create with spoofed tenantId in JSON payload
        using var createReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            owner.AccessToken,
            tenant.TenantId,
            new
            {
                tenantId = Guid.CreateVersion7(),
                accountId = account1.Id,
                externalSubscriptionId = "  SUB-001  ",
                planName = "  Growth  ",
                status = "active",
                mrrAmount = 250.50m,
                seats = 10,
                subscriptionStartDate = new DateOnly(2024, 3, 1),
                subscriptionEndDate = (DateOnly?)null,
                metadata = "{\"billing\":\"annual\"}"
            });
        var createRes = await client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        Assert.NotNull(createRes.Headers.Location);

        var created = (await createRes.Content.ReadFromJsonAsync<SubscriptionDto>())!;
        Assert.Equal(tenant.TenantId, created.TenantId);
        Assert.Equal(account1.Id, created.AccountId);
        Assert.Equal("SUB-001", created.ExternalSubscriptionId);
        Assert.Equal("Growth", created.PlanName);

        // List with filter
        using var listReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/subscriptions?page=1&pageSize=20&accountId={account1.Id}&status=active",
            owner.AccessToken,
            tenant.TenantId);
        var paged = await (await client.SendAsync(listReq)).Content.ReadFromJsonAsync<PagedResult<SubscriptionDto>>();
        Assert.NotNull(paged);
        Assert.Single(paged.Items);
        Assert.Equal(1, paged.TotalCount);

        // GetById
        using var getReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/subscriptions/{created.Id}",
            owner.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(getReq)).StatusCode);

        // Update attempting to change AccountId in JSON body -> AccountId must remain account1.Id
        using var updateReq = CreateTenantRequestMessage(
            HttpMethod.Put,
            $"/api/subscriptions/{created.Id}",
            owner.AccessToken,
            tenant.TenantId,
            new
            {
                accountId = account2.Id,
                externalSubscriptionId = "SUB-001",
                planName = "Scale",
                status = "paused",
                mrrAmount = 499.00m,
                seats = 25,
                subscriptionStartDate = new DateOnly(2024, 3, 1),
                subscriptionEndDate = new DateOnly(2025, 3, 1),
                metadata = (string?)null
            });
        var updateRes = await client.SendAsync(updateReq);
        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
        var updated = (await updateRes.Content.ReadFromJsonAsync<SubscriptionDto>())!;
        Assert.Equal(account1.Id, updated.AccountId);
        Assert.Equal("Scale", updated.PlanName);
        Assert.Equal("paused", updated.Status);

        // Delete
        using var deleteReq = CreateTenantRequestMessage(
            HttpMethod.Delete,
            $"/api/subscriptions/{created.Id}",
            owner.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(deleteReq)).StatusCode);
    }

    [Fact]
    public async Task Subscription_ShouldRejectCrossTenantAccount_AndDuplicateExternalId()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var user = await RegisterAsync(client, "multi@acme.io");
        var tenantA = await CreateTenantAsync(client, user.AccessToken, "Tenant A", "tenant-a");
        var tenantB = await CreateTenantAsync(client, user.AccessToken, "Tenant B", "tenant-b");

        var accountA = await CreateAccountAsync(client, user.AccessToken, tenantA.TenantId, "ACC-A");
        var accountB = await CreateAccountAsync(client, user.AccessToken, tenantB.TenantId, "ACC-B");

        // Creating subscription in Tenant B with Tenant A's AccountId -> 404
        using var crossAccountReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenantB.TenantId,
            new CreateSubscriptionRequest(accountA.Id, "SUB-X", "Starter", "active", 50m, 1, new DateOnly(2024, 1, 1), null, null));
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossAccountReq)).StatusCode);

        // Create SUB-1 in Tenant B
        using var createB = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenantB.TenantId,
            new CreateSubscriptionRequest(accountB.Id, "SUB-1", "Starter", "active", 50m, 1, new DateOnly(2024, 1, 1), null, null));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(createB)).StatusCode);

        // Duplicate SUB-1 in Tenant B -> 409
        using var dupB = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenantB.TenantId,
            new CreateSubscriptionRequest(accountB.Id, "SUB-1", "Starter", "active", 50m, 1, new DateOnly(2024, 1, 1), null, null));
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(dupB)).StatusCode);
    }

    [Fact]
    public async Task Subscription_ShouldReturnBadRequest_ForInvalidStatusMrrSeatsOrDates()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var user = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, user.AccessToken, "Acme", "acme");
        var account = await CreateAccountAsync(client, user.AccessToken, tenant.TenantId, "ACC-1");

        var invalidRequests = new[]
        {
            new CreateSubscriptionRequest(account.Id, "S1", "Plan", "invalid_status", 10m, 1, new DateOnly(2024, 1, 1), null, null),
            new CreateSubscriptionRequest(account.Id, "S2", "Plan", "active", -1m, 1, new DateOnly(2024, 1, 1), null, null),
            new CreateSubscriptionRequest(account.Id, "S3", "Plan", "active", 10m, 0, new DateOnly(2024, 1, 1), null, null),
            new CreateSubscriptionRequest(account.Id, "S4", "Plan", "active", 10m, 1, new DateOnly(2024, 5, 1), new DateOnly(2024, 4, 1), null),
            new CreateSubscriptionRequest(account.Id, "S5", "Plan", "active", 10m, 1, new DateOnly(2024, 1, 1), null, "{bad-json")
        };

        foreach (var reqBody in invalidRequests)
        {
            using var req = CreateTenantRequestMessage(HttpMethod.Post, "/api/subscriptions", user.AccessToken, tenant.TenantId, reqBody);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(req)).StatusCode);
        }
    }

    [Fact]
    public async Task Subscription_Delete_ShouldReturnConflict_WhenReferencedByPredictionOrEvent()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var user = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, user.AccessToken, "Acme", "acme");
        var account = await CreateAccountAsync(client, user.AccessToken, tenant.TenantId, "ACC-1");

        using var subReq1 = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenant.TenantId,
            new CreateSubscriptionRequest(account.Id, "SUB-PRED", "Growth", "active", 100m, 2, new DateOnly(2024, 1, 1), null, null));
        var subWithPrediction = (await (await client.SendAsync(subReq1)).Content.ReadFromJsonAsync<SubscriptionDto>())!;

        using var subReq2 = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenant.TenantId,
            new CreateSubscriptionRequest(account.Id, "SUB-EVENT", "Growth", "active", 100m, 2, new DateOnly(2024, 1, 1), null, null));
        var subWithEvent = (await (await client.SendAsync(subReq2)).Content.ReadFromJsonAsync<SubscriptionDto>())!;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ChurnIntelligence.Application.Abstractions.Tenancy.ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);

            var now = DateTimeOffset.UtcNow;
            var modelVersion = new ModelVersion
            {
                Id = Guid.CreateVersion7(),
                Version = "1.0.0-prototype",
                ModelName = "gradient_boosting",
                ConfigurationKey = "balanced_gb_region_excluded",
                TargetName = "target_churn_365d",
                CalibrationMethod = "sigmoid",
                Scenario = "region_excluded",
                ArtifactLocation = "ml/artifacts/models/final/model.joblib",
                ArtifactSha256 = new string('a', 64),
                ObservationDate = new DateOnly(2024, 12, 31),
                DatasetCutoffDate = new DateOnly(2025, 12, 31),
                ValidationStatus = "prototype_historical_demo_candidate",
                IsActive = true,
                FeatureSchema = "{\"features\":[\"segment\",\"acquisition_channel\",\"account_age_days_at_t0\",\"subscription_tenure_days_at_t0\",\"subscription_start_month\",\"plan_name\"]}",
                ModelParameters = "{\"n_estimators\":100}",
                CreatedAt = now
            };

            var predictionRun = new PredictionRun
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenant.TenantId,
                ModelVersionId = modelVersion.Id,
                InitiatedByUserId = user.User.Id,
                RunType = "historical_simulation",
                ObservationDate = new DateOnly(2024, 12, 31),
                Status = "completed",
                TotalScored = 1,
                StartedAt = now,
                CompletedAt = now,
                CreatedAt = now
            };

            db.ModelVersions.Add(modelVersion);
            db.PredictionRuns.Add(predictionRun);

            db.ChurnPredictions.Add(new ChurnPrediction
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenant.TenantId,
                PredictionRunId = predictionRun.Id,
                SubscriptionId = subWithPrediction.Id,
                ChurnProbability = 0.5m,
                RankPosition = 1,
                InputFeatures = "{\"segment\":\"SMB\",\"acquisition_channel\":\"organic\",\"account_age_days_at_t0\":100,\"subscription_tenure_days_at_t0\":30,\"subscription_start_month\":1,\"plan_name\":\"Growth\"}",
                ScoredAt = now,
                CreatedAt = now
            });

            db.InterventionEvents.Add(new InterventionEvent
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenant.TenantId,
                RecommendationId = null,
                SubscriptionId = subWithEvent.Id,
                ActorUserId = user.User.Id,
                EventType = "created",
                Channel = "system",
                OccurredAt = now,
                CreatedAt = now
            });

            await db.SaveChangesAsync();
        }

        using var delPred = CreateTenantRequestMessage(
            HttpMethod.Delete,
            $"/api/subscriptions/{subWithPrediction.Id}",
            user.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(delPred)).StatusCode);

        using var delEvt = CreateTenantRequestMessage(
            HttpMethod.Delete,
            $"/api/subscriptions/{subWithEvent.Id}",
            user.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(delEvt)).StatusCode);
    }

    [Fact]
    public async Task Subscription_List_WithIntMaxValuePage_ShouldReturnEmptyPageWithoutOverflow()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var user = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, user.AccessToken, "Acme", "acme");
        var account = await CreateAccountAsync(client, user.AccessToken, tenant.TenantId, "ACC-1");

        using var subReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenant.TenantId,
            new CreateSubscriptionRequest(account.Id, "SUB-1", "Growth", "active", 100m, 2, new DateOnly(2024, 1, 1), null, null));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(subReq)).StatusCode);

        using var listReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/subscriptions?page={int.MaxValue}&pageSize=20",
            user.AccessToken,
            tenant.TenantId);
        var listRes = await client.SendAsync(listReq);

        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var paged = await listRes.Content.ReadFromJsonAsync<PagedResult<SubscriptionDto>>();
        Assert.NotNull(paged);
        Assert.Empty(paged.Items);
        Assert.Equal(int.MaxValue, paged.Page);
        Assert.Equal(20, paged.PageSize);
        Assert.Equal(1, paged.TotalCount);
    }

    [Fact]
    public async Task Subscription_List_ShouldValidateAccountIdAndStatusFilters()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var user = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, user.AccessToken, "Acme", "acme");
        var account = await CreateAccountAsync(client, user.AccessToken, tenant.TenantId, "ACC-1");

        using var subReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenant.TenantId,
            new CreateSubscriptionRequest(account.Id, "SUB-PAUSED", "Growth", "paused", 100m, 2, new DateOnly(2024, 1, 1), null, null));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(subReq)).StatusCode);

        using var emptyAccountIdReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/subscriptions?accountId={Guid.Empty}",
            user.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(emptyAccountIdReq)).StatusCode);

        using var unknownStatusReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/subscriptions?status=unknown",
            user.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(unknownStatusReq)).StatusCode);

        using var validStatusReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/subscriptions?status=%20paused%20",
            user.AccessToken,
            tenant.TenantId);
        var validRes = await client.SendAsync(validStatusReq);
        Assert.Equal(HttpStatusCode.OK, validRes.StatusCode);
        var paged = await validRes.Content.ReadFromJsonAsync<PagedResult<SubscriptionDto>>();
        Assert.NotNull(paged);
        Assert.Single(paged.Items);
        Assert.Equal("paused", paged.Items[0].Status);
    }

    [Fact]
    public async Task Subscription_ShouldRequireMrrAndStartDate_AndAllowExplicitZeroMrr()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var user = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, user.AccessToken, "Acme", "acme");
        var account = await CreateAccountAsync(client, user.AccessToken, tenant.TenantId, "ACC-1");

        // Missing SubscriptionStartDate on Create -> 400
        using var missingStart = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenant.TenantId,
            new
            {
                accountId = account.Id,
                externalSubscriptionId = "SUB-NO-START",
                planName = "Trial",
                status = "trial",
                mrrAmount = 0m
            });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(missingStart)).StatusCode);

        // Missing MrrAmount on Create -> 400
        using var missingMrr = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenant.TenantId,
            new
            {
                accountId = account.Id,
                externalSubscriptionId = "SUB-NO-MRR",
                planName = "Trial",
                status = "trial",
                subscriptionStartDate = new DateOnly(2024, 1, 1)
            });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(missingMrr)).StatusCode);

        // Explicit MrrAmount = 0 on Create -> 201
        using var zeroMrrCreate = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenant.TenantId,
            new CreateSubscriptionRequest(account.Id, "SUB-ZERO", "Trial", "trial", 0m, 1, new DateOnly(2024, 1, 1), null, null));
        var createRes = await client.SendAsync(zeroMrrCreate);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = (await createRes.Content.ReadFromJsonAsync<SubscriptionDto>())!;
        Assert.Equal(0m, created.MrrAmount);

        // Missing SubscriptionStartDate on Update -> 400
        using var updateMissingStart = CreateTenantRequestMessage(
            HttpMethod.Put,
            $"/api/subscriptions/{created.Id}",
            user.AccessToken,
            tenant.TenantId,
            new
            {
                externalSubscriptionId = "SUB-ZERO",
                planName = "Trial",
                status = "trial",
                mrrAmount = 0m
            });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(updateMissingStart)).StatusCode);

        // Missing MrrAmount on Update -> 400
        using var updateMissingMrr = CreateTenantRequestMessage(
            HttpMethod.Put,
            $"/api/subscriptions/{created.Id}",
            user.AccessToken,
            tenant.TenantId,
            new
            {
                externalSubscriptionId = "SUB-ZERO",
                planName = "Trial",
                status = "trial",
                subscriptionStartDate = new DateOnly(2024, 1, 1)
            });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(updateMissingMrr)).StatusCode);

        // Explicit MrrAmount = 0 on Update -> 200
        using var zeroMrrUpdate = CreateTenantRequestMessage(
            HttpMethod.Put,
            $"/api/subscriptions/{created.Id}",
            user.AccessToken,
            tenant.TenantId,
            new UpdateSubscriptionRequest("SUB-ZERO", "Trial", "active", 0m, 2, new DateOnly(2024, 1, 1), null, null));
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(zeroMrrUpdate)).StatusCode);
    }

    [Fact]
    public async Task Subscription_CrossTenantAccess_ShouldReturnNotFound_AndNotLeakInList()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var user = await RegisterAsync(client, "multi@acme.io");
        var tenantA = await CreateTenantAsync(client, user.AccessToken, "Tenant A", "tenant-a");
        var tenantB = await CreateTenantAsync(client, user.AccessToken, "Tenant B", "tenant-b");

        var accountA = await CreateAccountAsync(client, user.AccessToken, tenantA.TenantId, "ACC-A");

        using var createA = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenantA.TenantId,
            new CreateSubscriptionRequest(accountA.Id, "SUB-A", "Growth", "active", 100m, 5, new DateOnly(2024, 1, 1), null, null));
        var createRes = await client.SendAsync(createA);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var subA = (await createRes.Content.ReadFromJsonAsync<SubscriptionDto>())!;

        // Tenant B GET by id -> 404
        using var crossGet = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/subscriptions/{subA.Id}",
            user.AccessToken,
            tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossGet)).StatusCode);

        // Tenant B PUT -> 404
        using var crossPut = CreateTenantRequestMessage(
            HttpMethod.Put,
            $"/api/subscriptions/{subA.Id}",
            user.AccessToken,
            tenantB.TenantId,
            new UpdateSubscriptionRequest("SUB-A", "Hijack", "active", 1m, 1, new DateOnly(2024, 1, 1), null, null));
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossPut)).StatusCode);

        // Tenant B DELETE -> 404
        using var crossDelete = CreateTenantRequestMessage(
            HttpMethod.Delete,
            $"/api/subscriptions/{subA.Id}",
            user.AccessToken,
            tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossDelete)).StatusCode);

        // Tenant B list -> empty
        using var listB = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/subscriptions",
            user.AccessToken,
            tenantB.TenantId);
        var pagedB = await (await client.SendAsync(listB)).Content.ReadFromJsonAsync<PagedResult<SubscriptionDto>>();
        Assert.NotNull(pagedB);
        Assert.Empty(pagedB.Items);
        Assert.Equal(0, pagedB.TotalCount);
    }
}
