using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.ModelVersions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.ModelVersions;

public sealed class ModelVersionEndpointsTests
{
    private static readonly string[] ForbiddenInternalFields =
    [
        "artifactLocation",
        "artifactSha256",
        "modelParameters",
        "featureSchema"
    ];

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

    private static ModelVersion CreateModelVersion(
        string version,
        string modelName,
        string configurationKey,
        bool isActive,
        DateTimeOffset createdAt,
        Guid? id = null) => new()
    {
        Id = id ?? Guid.CreateVersion7(),
        Version = version,
        ModelName = modelName,
        ConfigurationKey = configurationKey,
        TargetName = "churn_90d",
        CalibrationMethod = "isotonic",
        Scenario = "standard",
        ArtifactLocation = $"s3://models/{version}/model.bin",
        ArtifactSha256 = new string('a', 64),
        ObservationDate = new DateOnly(2025, 1, 1),
        DatasetCutoffDate = new DateOnly(2025, 3, 31),
        ValidationStatus = "passed",
        IsActive = isActive,
        FeatureSchema = "{\"features\":[\"mrr\",\"seats\"]}",
        ModelParameters = "{\"max_depth\":6}",
        CreatedAt = createdAt
    };

    private static async Task SeedModelVersionsAsync(
        WebApplicationFactory<Program> factory,
        params ModelVersion[] versions)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.ModelVersions.AddRange(versions);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task List_ShouldPaginateAndOrderDeterministically()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var idTieLow = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var idTieHigh = Guid.Parse("00000000-0000-0000-0000-000000000002");

        var mvOldest = CreateModelVersion("v1.0.0", "xgboost", "cfg-a", false, t0);
        var mvTieHigh = CreateModelVersion("v1.1.0", "xgboost", "cfg-a", false, t0.AddDays(1), idTieHigh);
        var mvTieLow = CreateModelVersion("v1.2.0", "xgboost", "cfg-a", true, t0.AddDays(1), idTieLow);
        var mvNewest = CreateModelVersion("v2.0.0", "lightgbm", "cfg-b", true, t0.AddDays(2));

        await SeedModelVersionsAsync(factory, mvOldest, mvTieHigh, mvTieLow, mvNewest);

        // Page 1, pageSize 2 -> mvNewest, then mvTieLow (CreatedAt desc, Id asc)
        using var page1Req = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/model-versions?page=1&pageSize=2",
            owner.AccessToken,
            tenant.TenantId);
        var page1Res = await client.SendAsync(page1Req);
        Assert.Equal(HttpStatusCode.OK, page1Res.StatusCode);

        var page1 = await page1Res.Content.ReadFromJsonAsync<PagedResult<ModelVersionDto>>();
        Assert.NotNull(page1);
        Assert.Equal(4, page1.TotalCount);
        Assert.Equal(1, page1.Page);
        Assert.Equal(2, page1.PageSize);
        Assert.Equal([mvNewest.Id, mvTieLow.Id], page1.Items.Select(x => x.Id).ToArray());

        // Page 2, pageSize 2 -> mvTieHigh, mvOldest
        using var page2Req = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/model-versions?page=2&pageSize=2",
            owner.AccessToken,
            tenant.TenantId);
        var page2Res = await client.SendAsync(page2Req);
        Assert.Equal(HttpStatusCode.OK, page2Res.StatusCode);

        var page2 = await page2Res.Content.ReadFromJsonAsync<PagedResult<ModelVersionDto>>();
        Assert.NotNull(page2);
        Assert.Equal(4, page2.TotalCount);
        Assert.Equal([mvTieHigh.Id, mvOldest.Id], page2.Items.Select(x => x.Id).ToArray());

        // Large page number should not overflow offset
        using var overflowReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/model-versions?page={int.MaxValue}&pageSize=20",
            owner.AccessToken,
            tenant.TenantId);
        var overflowRes = await client.SendAsync(overflowReq);
        Assert.Equal(HttpStatusCode.OK, overflowRes.StatusCode);

        var overflow = await overflowRes.Content.ReadFromJsonAsync<PagedResult<ModelVersionDto>>();
        Assert.NotNull(overflow);
        Assert.Empty(overflow.Items);
        Assert.Equal(4, overflow.TotalCount);
    }

    [Fact]
    public async Task List_ShouldFilterByModelName_TrimmingAndIgnoringWhitespace()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var mv1 = CreateModelVersion("v1.0.0", "xgboost-churn", "cfg-a", true, t0);
        var mv2 = CreateModelVersion("v1.1.0", "lightgbm-churn", "cfg-a", false, t0.AddHours(1));
        await SeedModelVersionsAsync(factory, mv1, mv2);

        using var filteredReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/model-versions?modelName=%20xgboost-churn%20",
            owner.AccessToken,
            tenant.TenantId);
        var filteredRes = await client.SendAsync(filteredReq);
        Assert.Equal(HttpStatusCode.OK, filteredRes.StatusCode);

        var filtered = await filteredRes.Content.ReadFromJsonAsync<PagedResult<ModelVersionDto>>();
        Assert.NotNull(filtered);
        Assert.Single(filtered.Items);
        Assert.Equal(mv1.Id, filtered.Items[0].Id);

        // Whitespace-only filter is ignored
        using var blankReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/model-versions?modelName=%20%20%20",
            owner.AccessToken,
            tenant.TenantId);
        var blankRes = await client.SendAsync(blankReq);
        Assert.Equal(HttpStatusCode.OK, blankRes.StatusCode);

        var blank = await blankRes.Content.ReadFromJsonAsync<PagedResult<ModelVersionDto>>();
        Assert.NotNull(blank);
        Assert.Equal(2, blank.TotalCount);
    }

    [Fact]
    public async Task List_ShouldFilterByConfigurationKey()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var mv1 = CreateModelVersion("v1.0.0", "xgboost", "baseline-90d", true, t0);
        var mv2 = CreateModelVersion("v1.1.0", "xgboost", "enterprise-180d", false, t0.AddHours(1));
        await SeedModelVersionsAsync(factory, mv1, mv2);

        using var req = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/model-versions?configurationKey=%20enterprise-180d%20",
            owner.AccessToken,
            tenant.TenantId);
        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var paged = await res.Content.ReadFromJsonAsync<PagedResult<ModelVersionDto>>();
        Assert.NotNull(paged);
        Assert.Single(paged.Items);
        Assert.Equal(mv2.Id, paged.Items[0].Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task List_ShouldFilterByIsActive(bool isActive)
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var active = CreateModelVersion("v1.0.0", "xgboost", "cfg-a", true, t0);
        var inactive = CreateModelVersion("v1.1.0", "xgboost", "cfg-a", false, t0.AddHours(1));
        await SeedModelVersionsAsync(factory, active, inactive);

        using var req = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/model-versions?isActive={isActive.ToString().ToLowerInvariant()}",
            owner.AccessToken,
            tenant.TenantId);
        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var paged = await res.Content.ReadFromJsonAsync<PagedResult<ModelVersionDto>>();
        Assert.NotNull(paged);
        Assert.Single(paged.Items);
        Assert.Equal(isActive ? active.Id : inactive.Id, paged.Items[0].Id);
    }

    [Fact]
    public async Task List_ShouldCombineMultipleFilters()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var target = CreateModelVersion("v1.0.0", "xgboost", "cfg-a", true, t0);
        var wrongActive = CreateModelVersion("v1.1.0", "xgboost", "cfg-a", false, t0.AddHours(1));
        var wrongConfig = CreateModelVersion("v1.2.0", "xgboost", "cfg-b", true, t0.AddHours(2));
        var wrongModel = CreateModelVersion("v1.3.0", "lightgbm", "cfg-a", true, t0.AddHours(3));
        await SeedModelVersionsAsync(factory, target, wrongActive, wrongConfig, wrongModel);

        using var req = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/model-versions?modelName=xgboost&configurationKey=cfg-a&isActive=true",
            owner.AccessToken,
            tenant.TenantId);
        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var paged = await res.Content.ReadFromJsonAsync<PagedResult<ModelVersionDto>>();
        Assert.NotNull(paged);
        Assert.Single(paged.Items);
        Assert.Equal(target.Id, paged.Items[0].Id);
    }

    [Fact]
    public async Task GetById_ShouldReturnModelVersion_AndNotFoundWhenMissing()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion(
            "v1.0.0",
            "xgboost-churn",
            "baseline-90d",
            true,
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await SeedModelVersionsAsync(factory, mv);

        using var foundReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/model-versions/{mv.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var foundRes = await client.SendAsync(foundReq);
        Assert.Equal(HttpStatusCode.OK, foundRes.StatusCode);

        var dto = await foundRes.Content.ReadFromJsonAsync<ModelVersionDto>();
        Assert.NotNull(dto);
        Assert.Equal(mv.Id, dto.Id);
        Assert.Equal(mv.Version, dto.Version);
        Assert.Equal(mv.ModelName, dto.ModelName);
        Assert.Equal(mv.ConfigurationKey, dto.ConfigurationKey);
        Assert.Equal(mv.TargetName, dto.TargetName);
        Assert.Equal(mv.CalibrationMethod, dto.CalibrationMethod);
        Assert.Equal(mv.Scenario, dto.Scenario);
        Assert.Equal(mv.ObservationDate, dto.ObservationDate);
        Assert.Equal(mv.DatasetCutoffDate, dto.DatasetCutoffDate);
        Assert.Equal(mv.ValidationStatus, dto.ValidationStatus);
        Assert.Equal(mv.IsActive, dto.IsActive);
        Assert.Equal(mv.CreatedAt, dto.CreatedAt);

        using var missingReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/model-versions/{Guid.CreateVersion7()}",
            owner.AccessToken,
            tenant.TenantId);
        var missingRes = await client.SendAsync(missingReq);
        Assert.Equal(HttpStatusCode.NotFound, missingRes.StatusCode);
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
            $"/api/model-versions?{query}",
            owner.AccessToken,
            tenant.TenantId);
        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task GlobalCatalog_ShouldBeVisibleToBothTenantAAndTenantB()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var userA = await RegisterAsync(client, "a@acme.io");
        var userB = await RegisterAsync(client, "b@beta.io");
        var tenantA = await CreateTenantAsync(client, userA.AccessToken, "Acme", "acme");
        var tenantB = await CreateTenantAsync(client, userB.AccessToken, "Beta", "beta");

        var mv = CreateModelVersion(
            "v1.0.0",
            "xgboost-churn",
            "baseline-90d",
            true,
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await SeedModelVersionsAsync(factory, mv);

        using var reqA = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/model-versions",
            userA.AccessToken,
            tenantA.TenantId);
        var resA = await client.SendAsync(reqA);
        Assert.Equal(HttpStatusCode.OK, resA.StatusCode);
        var pagedA = await resA.Content.ReadFromJsonAsync<PagedResult<ModelVersionDto>>();
        Assert.NotNull(pagedA);
        Assert.Single(pagedA.Items);
        Assert.Equal(mv.Id, pagedA.Items[0].Id);

        using var reqB = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/model-versions",
            userB.AccessToken,
            tenantB.TenantId);
        var resB = await client.SendAsync(reqB);
        Assert.Equal(HttpStatusCode.OK, resB.StatusCode);
        var pagedB = await resB.Content.ReadFromJsonAsync<PagedResult<ModelVersionDto>>();
        Assert.NotNull(pagedB);
        Assert.Single(pagedB.Items);
        Assert.Equal(mv.Id, pagedB.Items[0].Id);

        using var getB = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/model-versions/{mv.Id}",
            userB.AccessToken,
            tenantB.TenantId);
        var getBRes = await client.SendAsync(getB);
        Assert.Equal(HttpStatusCode.OK, getBRes.StatusCode);
    }

    [Fact]
    public async Task Endpoints_ShouldReturnBadRequest_WhenTenantHeaderIsMissing()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        using var listReq = new HttpRequestMessage(HttpMethod.Get, "/api/model-versions");
        listReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.AccessToken);
        var listRes = await client.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.BadRequest, listRes.StatusCode);

        using var detailReq = new HttpRequestMessage(HttpMethod.Get, $"/api/model-versions/{Guid.CreateVersion7()}");
        detailReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.AccessToken);
        var detailRes = await client.SendAsync(detailReq);
        Assert.Equal(HttpStatusCode.BadRequest, detailRes.StatusCode);
    }

    [Fact]
    public async Task Endpoints_ShouldReturnNotFound_WhenTenantIsInaccessible()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var ownerA = await RegisterAsync(client, "a@acme.io");
        var ownerB = await RegisterAsync(client, "b@beta.io");
        await CreateTenantAsync(client, ownerA.AccessToken, "Acme", "acme");
        var tenantB = await CreateTenantAsync(client, ownerB.AccessToken, "Beta", "beta");

        var mv = CreateModelVersion(
            "v1.0.0",
            "xgboost-churn",
            "baseline-90d",
            true,
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await SeedModelVersionsAsync(factory, mv);

        using var listReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/model-versions",
            ownerA.AccessToken,
            tenantB.TenantId);
        var listRes = await client.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.NotFound, listRes.StatusCode);

        using var detailReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/model-versions/{mv.Id}",
            ownerA.AccessToken,
            tenantB.TenantId);
        var detailRes = await client.SendAsync(detailReq);
        Assert.Equal(HttpStatusCode.NotFound, detailRes.StatusCode);
    }

    [Fact]
    public async Task ViewerRole_ShouldBeAllowedToReadCatalogWithTenantReadPolicy()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var viewer = await RegisterAsync(client, "viewer@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion(
            "v1.0.0",
            "xgboost-churn",
            "baseline-90d",
            true,
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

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
            await db.SaveChangesAsync();
        }

        using var listReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/model-versions",
            viewer.AccessToken,
            tenant.TenantId);
        var listRes = await client.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);

        using var detailReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/model-versions/{mv.Id}",
            viewer.AccessToken,
            tenant.TenantId);
        var detailRes = await client.SendAsync(detailReq);
        Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);
    }

    [Fact]
    public async Task ApiResponses_ShouldNotExposeInternalModelAndArtifactFields()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion(
            "v1.0.0",
            "xgboost-churn",
            "baseline-90d",
            true,
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await SeedModelVersionsAsync(factory, mv);

        using var listReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/model-versions",
            owner.AccessToken,
            tenant.TenantId);
        var listRes = await client.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);

        using (var listJson = JsonDocument.Parse(await listRes.Content.ReadAsStringAsync()))
        {
            var items = listJson.RootElement.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            var item = items[0];
            foreach (var forbiddenField in ForbiddenInternalFields)
            {
                Assert.False(item.TryGetProperty(forbiddenField, out _), $"Field '{forbiddenField}' must not be exposed in list response.");
            }
        }

        using var detailReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/model-versions/{mv.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var detailRes = await client.SendAsync(detailReq);
        Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);

        using (var detailJson = JsonDocument.Parse(await detailRes.Content.ReadAsStringAsync()))
        {
            foreach (var forbiddenField in ForbiddenInternalFields)
            {
                Assert.False(detailJson.RootElement.TryGetProperty(forbiddenField, out _), $"Field '{forbiddenField}' must not be exposed in detail response.");
            }
        }
    }
}
