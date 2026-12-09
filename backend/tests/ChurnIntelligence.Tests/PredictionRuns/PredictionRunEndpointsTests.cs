using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.PredictionRuns;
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

namespace ChurnIntelligence.Tests.PredictionRuns;

public sealed class PredictionRunEndpointsTests
{
    private static readonly string[] ForbiddenRunFields =
    [
        "runConfig",
        "initiatedByUserId"
    ];

    private static readonly string[] ForbiddenModelVersionFields =
    [
        "id",
        "artifactLocation",
        "artifactSha256",
        "modelParameters",
        "featureSchema",
        "observationDate",
        "datasetCutoffDate",
        "createdAt"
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
        string modelName = "gradient_boosting",
        bool isActive = true) => new()
    {
        Id = Guid.CreateVersion7(),
        Version = version,
        ModelName = modelName,
        ConfigurationKey = "balanced_gb_region_excluded",
        TargetName = "target_churn_365d",
        CalibrationMethod = "sigmoid",
        Scenario = "region_excluded",
        ArtifactLocation = $"s3://models/{version}/model.joblib",
        ArtifactSha256 = new string('a', 64),
        ObservationDate = new DateOnly(2024, 12, 31),
        DatasetCutoffDate = new DateOnly(2025, 12, 31),
        ValidationStatus = "validated",
        IsActive = isActive,
        FeatureSchema = "{\"features\":[\"segment\",\"plan_name\"]}",
        ModelParameters = "{\"n_estimators\":100}",
        CreatedAt = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)
    };

    private static PredictionRun CreatePredictionRun(
        Guid tenantId,
        Guid modelVersionId,
        string status,
        string runType,
        DateTimeOffset createdAt,
        Guid? initiatedByUserId = null,
        Guid? id = null) => new()
    {
        Id = id ?? Guid.CreateVersion7(),
        TenantId = tenantId,
        ModelVersionId = modelVersionId,
        InitiatedByUserId = initiatedByUserId,
        RunType = runType,
        ObservationDate = new DateOnly(2024, 12, 31),
        Status = status,
        TotalScored = 42,
        RunConfig = "{\"batch_size\":500}",
        ErrorMessage = status == "failed" ? "Simulated internal stack trace" : null,
        StartedAt = createdAt.AddMinutes(-5),
        CompletedAt = status == "completed" ? createdAt : null,
        CreatedAt = createdAt
    };

    private static async Task SeedAsync(
        WebApplicationFactory<Program> factory,
        Guid tenantId,
        IEnumerable<ModelVersion> modelVersions,
        IEnumerable<PredictionRun> runs)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
        setter.SetTenant(tenantId, TenantRoles.Owner);

        db.ModelVersions.AddRange(modelVersions);
        db.PredictionRuns.AddRange(runs);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task List_ShouldPaginateDeterministically_AndPreventOffsetOverflow()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion("v1.0.0");
        var t0 = new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var idTieLow = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var idTieHigh = Guid.Parse("00000000-0000-0000-0000-000000000002");

        var oldest = CreatePredictionRun(tenant.TenantId, mv.Id, "completed", "batch_scoring", t0);
        var tieHigh = CreatePredictionRun(tenant.TenantId, mv.Id, "completed", "batch_scoring", t0.AddHours(1), id: idTieHigh);
        var tieLow = CreatePredictionRun(tenant.TenantId, mv.Id, "running", "ad_hoc", t0.AddHours(1), id: idTieLow);
        var newest = CreatePredictionRun(tenant.TenantId, mv.Id, "pending", "historical_simulation", t0.AddHours(2));

        await SeedAsync(factory, tenant.TenantId, [mv], [oldest, tieHigh, tieLow, newest]);

        // Page 1, pageSize 2 -> newest, then tieLow (CreatedAt DESC, Id ASC)
        using var page1Req = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/prediction-runs?page=1&pageSize=2",
            owner.AccessToken,
            tenant.TenantId);
        var page1Res = await client.SendAsync(page1Req);
        Assert.Equal(HttpStatusCode.OK, page1Res.StatusCode);

        var page1 = await page1Res.Content.ReadFromJsonAsync<PagedResult<PredictionRunDto>>();
        Assert.NotNull(page1);
        Assert.Equal(4, page1.TotalCount);
        Assert.Equal(1, page1.Page);
        Assert.Equal(2, page1.PageSize);
        Assert.Equal([newest.Id, tieLow.Id], page1.Items.Select(x => x.Id).ToArray());

        // Page 2, pageSize 2 -> tieHigh, oldest
        using var page2Req = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/prediction-runs?page=2&pageSize=2",
            owner.AccessToken,
            tenant.TenantId);
        var page2Res = await client.SendAsync(page2Req);
        Assert.Equal(HttpStatusCode.OK, page2Res.StatusCode);

        var page2 = await page2Res.Content.ReadFromJsonAsync<PagedResult<PredictionRunDto>>();
        Assert.NotNull(page2);
        Assert.Equal([tieHigh.Id, oldest.Id], page2.Items.Select(x => x.Id).ToArray());

        // Large page number should not overflow offset
        using var overflowReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs?page={int.MaxValue}&pageSize=20",
            owner.AccessToken,
            tenant.TenantId);
        var overflowRes = await client.SendAsync(overflowReq);
        Assert.Equal(HttpStatusCode.OK, overflowRes.StatusCode);

        var overflow = await overflowRes.Content.ReadFromJsonAsync<PagedResult<PredictionRunDto>>();
        Assert.NotNull(overflow);
        Assert.Empty(overflow.Items);
        Assert.Equal(4, overflow.TotalCount);
    }

    [Fact]
    public async Task List_ShouldFilterByStatus_RunType_ModelVersionId_AndCombined_WithTrimming()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv1 = CreateModelVersion("v1.0.0", "xgboost");
        var mv2 = CreateModelVersion("v2.0.0", "lightgbm", isActive: false);
        var t0 = new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero);

        var target = CreatePredictionRun(tenant.TenantId, mv1.Id, "completed", "batch_scoring", t0);
        var otherStatus = CreatePredictionRun(tenant.TenantId, mv1.Id, "failed", "batch_scoring", t0.AddMinutes(1));
        var otherType = CreatePredictionRun(tenant.TenantId, mv1.Id, "completed", "ad_hoc", t0.AddMinutes(2));
        var otherModel = CreatePredictionRun(tenant.TenantId, mv2.Id, "completed", "batch_scoring", t0.AddMinutes(3));

        await SeedAsync(factory, tenant.TenantId, [mv1, mv2], [target, otherStatus, otherType, otherModel]);

        // Status filter (with whitespace trimming)
        using var statusReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/prediction-runs?status=%20failed%20",
            owner.AccessToken,
            tenant.TenantId);
        var statusRes = await client.SendAsync(statusReq);
        Assert.Equal(HttpStatusCode.OK, statusRes.StatusCode);
        var statusPaged = await statusRes.Content.ReadFromJsonAsync<PagedResult<PredictionRunDto>>();
        Assert.NotNull(statusPaged);
        Assert.Single(statusPaged.Items);
        Assert.Equal(otherStatus.Id, statusPaged.Items[0].Id);

        // RunType filter (with whitespace trimming)
        using var typeReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/prediction-runs?runType=%20ad_hoc%20",
            owner.AccessToken,
            tenant.TenantId);
        var typeRes = await client.SendAsync(typeReq);
        Assert.Equal(HttpStatusCode.OK, typeRes.StatusCode);
        var typePaged = await typeRes.Content.ReadFromJsonAsync<PagedResult<PredictionRunDto>>();
        Assert.NotNull(typePaged);
        Assert.Single(typePaged.Items);
        Assert.Equal(otherType.Id, typePaged.Items[0].Id);

        // ModelVersionId filter
        using var mvReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs?modelVersionId={mv2.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var mvRes = await client.SendAsync(mvReq);
        Assert.Equal(HttpStatusCode.OK, mvRes.StatusCode);
        var mvPaged = await mvRes.Content.ReadFromJsonAsync<PagedResult<PredictionRunDto>>();
        Assert.NotNull(mvPaged);
        Assert.Single(mvPaged.Items);
        Assert.Equal(otherModel.Id, mvPaged.Items[0].Id);

        // Combined filters
        using var combinedReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs?status=completed&runType=batch_scoring&modelVersionId={mv1.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var combinedRes = await client.SendAsync(combinedReq);
        Assert.Equal(HttpStatusCode.OK, combinedRes.StatusCode);
        var combinedPaged = await combinedRes.Content.ReadFromJsonAsync<PagedResult<PredictionRunDto>>();
        Assert.NotNull(combinedPaged);
        Assert.Single(combinedPaged.Items);
        Assert.Equal(target.Id, combinedPaged.Items[0].Id);

        // Whitespace-only status/runType and Guid.Empty modelVersionId are ignored
        using var blankReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs?status=%20%20&runType=%20%20&modelVersionId={Guid.Empty}",
            owner.AccessToken,
            tenant.TenantId);
        var blankRes = await client.SendAsync(blankReq);
        Assert.Equal(HttpStatusCode.OK, blankRes.StatusCode);
        var blankPaged = await blankRes.Content.ReadFromJsonAsync<PagedResult<PredictionRunDto>>();
        Assert.NotNull(blankPaged);
        Assert.Equal(4, blankPaged.TotalCount);
    }

    [Fact]
    public async Task GetById_ShouldReturnSafeModelVersionSummary_AndNotFoundWhenMissing()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion("v1.2.3", "xgboost-churn", isActive: true);
        var run = CreatePredictionRun(
            tenant.TenantId,
            mv.Id,
            "completed",
            "batch_scoring",
            new DateTimeOffset(2025, 2, 1, 12, 0, 0, TimeSpan.Zero),
            initiatedByUserId: owner.User.Id);
        await SeedAsync(factory, tenant.TenantId, [mv], [run]);

        using var getReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var getRes = await client.SendAsync(getReq);
        Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);

        var dto = await getRes.Content.ReadFromJsonAsync<PredictionRunDto>();
        Assert.NotNull(dto);
        Assert.Equal(run.Id, dto.Id);
        Assert.Equal(tenant.TenantId, dto.TenantId);
        Assert.Equal(mv.Id, dto.ModelVersionId);
        Assert.Equal(run.RunType, dto.RunType);
        Assert.Equal(run.ObservationDate, dto.ObservationDate);
        Assert.Equal(run.Status, dto.Status);
        Assert.Equal(run.TotalScored, dto.TotalScored);
        Assert.Null(dto.ErrorMessage);
        Assert.Equal(run.StartedAt, dto.StartedAt);
        Assert.Equal(run.CompletedAt, dto.CompletedAt);
        Assert.Equal(run.CreatedAt, dto.CreatedAt);

        Assert.NotNull(dto.ModelVersion);
        Assert.Equal(mv.Version, dto.ModelVersion.Version);
        Assert.Equal(mv.ModelName, dto.ModelVersion.ModelName);
        Assert.Equal(mv.ConfigurationKey, dto.ModelVersion.ConfigurationKey);
        Assert.Equal(mv.TargetName, dto.ModelVersion.TargetName);
        Assert.Equal(mv.CalibrationMethod, dto.ModelVersion.CalibrationMethod);
        Assert.Equal(mv.Scenario, dto.ModelVersion.Scenario);
        Assert.Equal(mv.ValidationStatus, dto.ModelVersion.ValidationStatus);
        Assert.Equal(mv.IsActive, dto.ModelVersion.IsActive);

        using var missingReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{Guid.CreateVersion7()}",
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
            $"/api/prediction-runs?{query}",
            owner.AccessToken,
            tenant.TenantId);
        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task TenantIsolation_ShouldRestrictPredictionRunsToActiveTenant_AndReturn404ForInaccessibleTenant()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var ownerA = await RegisterAsync(client, "a@acme.io");
        var ownerB = await RegisterAsync(client, "b@beta.io");
        var tenantA = await CreateTenantAsync(client, ownerA.AccessToken, "Acme", "acme");
        var tenantB = await CreateTenantAsync(client, ownerB.AccessToken, "Beta", "beta");

        var mv = CreateModelVersion("v1.0.0");
        var runA = CreatePredictionRun(
            tenantA.TenantId,
            mv.Id,
            "completed",
            "batch_scoring",
            new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero));
        var runB = CreatePredictionRun(
            tenantB.TenantId,
            mv.Id,
            "completed",
            "batch_scoring",
            new DateTimeOffset(2025, 2, 1, 1, 0, 0, TimeSpan.Zero));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();

            db.ModelVersions.Add(mv);
            setter.SetTenant(tenantA.TenantId, TenantRoles.Owner);
            db.PredictionRuns.Add(runA);
            await db.SaveChangesAsync();
        }

        using (var scopeB = factory.Services.CreateScope())
        {
            var dbB = scopeB.ServiceProvider.GetRequiredService<AppDbContext>();
            var setterB = scopeB.ServiceProvider.GetRequiredService<ITenantContextSetter>();

            setterB.SetTenant(tenantB.TenantId, TenantRoles.Owner);
            dbB.PredictionRuns.Add(runB);
            await dbB.SaveChangesAsync();
        }

        // Tenant A sees only runA in list
        using var listAReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/prediction-runs",
            ownerA.AccessToken,
            tenantA.TenantId);
        var listARes = await client.SendAsync(listAReq);
        Assert.Equal(HttpStatusCode.OK, listARes.StatusCode);
        var pagedA = await listARes.Content.ReadFromJsonAsync<PagedResult<PredictionRunDto>>();
        Assert.NotNull(pagedA);
        Assert.Single(pagedA.Items);
        Assert.Equal(runA.Id, pagedA.Items[0].Id);

        // Tenant A cannot get runB by id within Tenant A context -> 404
        using var crossIdReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}",
            ownerA.AccessToken,
            tenantA.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossIdReq)).StatusCode);

        // Tenant A user requesting with Tenant B header (inaccessible tenant) -> 404
        using var crossTenantListReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/prediction-runs",
            ownerA.AccessToken,
            tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossTenantListReq)).StatusCode);

        using var crossTenantDetailReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{runB.Id}",
            ownerA.AccessToken,
            tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossTenantDetailReq)).StatusCode);
    }

    [Fact]
    public async Task Endpoints_ShouldReturnBadRequest_WhenTenantHeaderIsMissing()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        using var listReq = new HttpRequestMessage(HttpMethod.Get, "/api/prediction-runs");
        listReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.AccessToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(listReq)).StatusCode);

        using var detailReq = new HttpRequestMessage(HttpMethod.Get, $"/api/prediction-runs/{Guid.CreateVersion7()}");
        detailReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.AccessToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(detailReq)).StatusCode);
    }

    [Fact]
    public async Task ViewerRole_ShouldBeAllowedToReadListAndDetailWithTenantRead()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var viewer = await RegisterAsync(client, "viewer@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion("v1.0.0");
        var run = CreatePredictionRun(
            tenant.TenantId,
            mv.Id,
            "completed",
            "batch_scoring",
            new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero));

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
            db.PredictionRuns.Add(run);
            await db.SaveChangesAsync();
        }

        using var listReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/prediction-runs",
            viewer.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(listReq)).StatusCode);

        using var detailReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}",
            viewer.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(detailReq)).StatusCode);
    }

    [Fact]
    public async Task ApiResponses_ShouldNotExposeInternalRunOrModelVersionFields()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var mv = CreateModelVersion("v1.0.0");
        var run = CreatePredictionRun(
            tenant.TenantId,
            mv.Id,
            "failed",
            "batch_scoring",
            new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero),
            initiatedByUserId: owner.User.Id);
        await SeedAsync(factory, tenant.TenantId, [mv], [run]);

        using var listReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/prediction-runs",
            owner.AccessToken,
            tenant.TenantId);
        var listRes = await client.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);

        using (var listJson = JsonDocument.Parse(await listRes.Content.ReadAsStringAsync()))
        {
            var items = listJson.RootElement.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            AssertNoForbiddenFields(items[0]);
            Assert.Equal(run.ErrorMessage, items[0].GetProperty("errorMessage").GetString());
        }

        using var detailReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/prediction-runs/{run.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var detailRes = await client.SendAsync(detailReq);
        Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);

        using (var detailJson = JsonDocument.Parse(await detailRes.Content.ReadAsStringAsync()))
        {
            AssertNoForbiddenFields(detailJson.RootElement);
            Assert.Equal(run.ErrorMessage, detailJson.RootElement.GetProperty("errorMessage").GetString());
        }
    }

    private static void AssertNoForbiddenFields(JsonElement runElement)
    {
        foreach (var field in ForbiddenRunFields)
        {
            Assert.False(runElement.TryGetProperty(field, out _), $"Run field '{field}' must not be exposed.");
        }

        var modelVersion = runElement.GetProperty("modelVersion");
        foreach (var field in ForbiddenModelVersionFields)
        {
            Assert.False(modelVersion.TryGetProperty(field, out _), $"ModelVersion field '{field}' must not be exposed.");
        }
    }
}
