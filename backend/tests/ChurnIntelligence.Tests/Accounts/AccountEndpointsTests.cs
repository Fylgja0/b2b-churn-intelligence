using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Accounts;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.Accounts;

public sealed class AccountEndpointsTests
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

    [Fact]
    public async Task AccountCrud_AndPagination_ShouldWorkWithinActiveTenant()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // Create (including extra spoofed tenantId in JSON payload which must be ignored)
        using var createReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            owner.AccessToken,
            tenant.TenantId,
            new
            {
                tenantId = Guid.CreateVersion7(),
                externalAccountId = "  ACC-001  ",
                accountName = "  Acme Corp  ",
                segment = " Enterprise ",
                acquisitionChannel = " organic ",
                region = " EU ",
                accountCreatedDate = new DateOnly(2024, 1, 15),
                metadata = "{\"tier\":\"gold\"}"
            });

        var createRes = await client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        Assert.NotNull(createRes.Headers.Location);

        var created = await createRes.Content.ReadFromJsonAsync<AccountDto>();
        Assert.NotNull(created);
        Assert.Equal(tenant.TenantId, created.TenantId);
        Assert.Equal("ACC-001", created.ExternalAccountId);
        Assert.Equal("Acme Corp", created.AccountName);
        Assert.Equal("Enterprise", created.Segment);
        Assert.Equal("organic", created.AcquisitionChannel);
        Assert.Equal("EU", created.Region);

        // Create second account for pagination
        using var createReq2 = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            owner.AccessToken,
            tenant.TenantId,
            new CreateAccountRequest("ACC-002", "Beta", "SMB", "paid", null, new DateOnly(2024, 2, 1), null));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(createReq2)).StatusCode);

        // List with pagination & filter
        using var listReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/accounts?page=1&pageSize=1&segment=Enterprise",
            owner.AccessToken,
            tenant.TenantId);
        var listRes = await client.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var paged = await listRes.Content.ReadFromJsonAsync<PagedResult<AccountDto>>();
        Assert.NotNull(paged);
        Assert.Single(paged.Items);
        Assert.Equal(1, paged.TotalCount);
        Assert.Equal(created.Id, paged.Items[0].Id);

        // GetById
        using var getReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/accounts/{created.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var getRes = await client.SendAsync(getReq);
        Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);

        // Update
        using var updateReq = CreateTenantRequestMessage(
            HttpMethod.Put,
            $"/api/accounts/{created.Id}",
            owner.AccessToken,
            tenant.TenantId,
            new UpdateAccountRequest("ACC-001", "Acme Updated", "Mid-Market", "partner", "US", new DateOnly(2024, 1, 15), null));
        var updateRes = await client.SendAsync(updateReq);
        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
        var updated = await updateRes.Content.ReadFromJsonAsync<AccountDto>();
        Assert.NotNull(updated);
        Assert.Equal("Acme Updated", updated.AccountName);
        Assert.Equal("Mid-Market", updated.Segment);
        Assert.Equal(tenant.TenantId, updated.TenantId);

        // Delete
        using var deleteReq = CreateTenantRequestMessage(
            HttpMethod.Delete,
            $"/api/accounts/{created.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var deleteRes = await client.SendAsync(deleteReq);
        Assert.Equal(HttpStatusCode.NoContent, deleteRes.StatusCode);

        // Confirm 404 after delete
        using var getDeletedReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/accounts/{created.Id}",
            owner.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(getDeletedReq)).StatusCode);
    }

    [Fact]
    public async Task Account_ShouldEnforceTenantIsolation_AndDuplicateExternalIdPerTenant()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var user = await RegisterAsync(client, "multi@acme.io");
        var tenantA = await CreateTenantAsync(client, user.AccessToken, "Tenant A", "tenant-a");
        var tenantB = await CreateTenantAsync(client, user.AccessToken, "Tenant B", "tenant-b");

        // Create ACC-1 in Tenant A
        using var createA = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            user.AccessToken,
            tenantA.TenantId,
            new CreateAccountRequest("ACC-1", "A", "SMB", "organic", null, new DateOnly(2024, 1, 1), null));
        var resA = await client.SendAsync(createA);
        Assert.Equal(HttpStatusCode.Created, resA.StatusCode);
        var dtoA = (await resA.Content.ReadFromJsonAsync<AccountDto>())!;

        // Duplicate ACC-1 in Tenant A -> 409
        using var dupA = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            user.AccessToken,
            tenantA.TenantId,
            new CreateAccountRequest("ACC-1", "Dup", "SMB", "organic", null, new DateOnly(2024, 1, 1), null));
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(dupA)).StatusCode);

        // Same ACC-1 in Tenant B -> 201 (isolated per tenant)
        using var createB = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            user.AccessToken,
            tenantB.TenantId,
            new CreateAccountRequest("ACC-1", "B", "SMB", "organic", null, new DateOnly(2024, 1, 1), null));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(createB)).StatusCode);

        // Accessing Tenant A's account from Tenant B context -> 404
        using var crossGet = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/accounts/{dtoA.Id}",
            user.AccessToken,
            tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossGet)).StatusCode);

        // Updating Tenant A's account from Tenant B context -> 404
        using var crossPut = CreateTenantRequestMessage(
            HttpMethod.Put,
            $"/api/accounts/{dtoA.Id}",
            user.AccessToken,
            tenantB.TenantId,
            new UpdateAccountRequest("ACC-1", "Hijack", "SMB", "organic", null, new DateOnly(2024, 1, 1), null));
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossPut)).StatusCode);
    }

    [Fact]
    public async Task Account_Delete_ShouldReturnConflict_WhenSubscriptionsExist()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var user = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, user.AccessToken, "Acme", "acme");

        using var accReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            user.AccessToken,
            tenant.TenantId,
            new CreateAccountRequest("ACC-1", "Acme", "SMB", "organic", null, new DateOnly(2024, 1, 1), null));
        var account = (await (await client.SendAsync(accReq)).Content.ReadFromJsonAsync<AccountDto>())!;

        using var subReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/subscriptions",
            user.AccessToken,
            tenant.TenantId,
            new CreateSubscriptionRequest(account.Id, "SUB-1", "Growth", "active", 199.00m, 5, new DateOnly(2024, 2, 1), null, null));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(subReq)).StatusCode);

        using var delReq = CreateTenantRequestMessage(
            HttpMethod.Delete,
            $"/api/accounts/{account.Id}",
            user.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(delReq)).StatusCode);
    }

    [Fact]
    public async Task Account_ShouldReturnBadRequest_ForInvalidInputsOrPageSize()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var user = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, user.AccessToken, "Acme", "acme");

        using var badMetadata = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            user.AccessToken,
            tenant.TenantId,
            new CreateAccountRequest("ACC-1", "Acme", "SMB", "organic", null, new DateOnly(2024, 1, 1), "{not-valid-json"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badMetadata)).StatusCode);

        using var badEmptySegment = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            user.AccessToken,
            tenant.TenantId,
            new CreateAccountRequest("ACC-1", "Acme", "   ", "organic", null, new DateOnly(2024, 1, 1), null));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badEmptySegment)).StatusCode);

        using var badPageSize = CreateTenantRequestMessage(
            HttpMethod.Get,
            "/api/accounts?pageSize=101",
            user.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badPageSize)).StatusCode);
    }

    [Theory]
    [InlineData(TenantRoles.Owner, true)]
    [InlineData(TenantRoles.Admin, true)]
    [InlineData(TenantRoles.Analyst, true)]
    [InlineData(TenantRoles.Viewer, false)]
    public async Task Account_ShouldEnforceRolePolicies(string role, bool canWrite)
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var member = await RegisterAsync(client, "member@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.TenantId, TenantRoles.Owner);
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = tenant.TenantId,
                UserId = member.User.Id,
                Role = role,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using var getReq = CreateTenantRequestMessage(HttpMethod.Get, "/api/accounts", member.AccessToken, tenant.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(getReq)).StatusCode);

        using var postReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            member.AccessToken,
            tenant.TenantId,
            new CreateAccountRequest("ACC-ROLE", "Role", "SMB", "organic", null, new DateOnly(2024, 1, 1), null));
        var postRes = await client.SendAsync(postReq);
        Assert.Equal(canWrite ? HttpStatusCode.Created : HttpStatusCode.Forbidden, postRes.StatusCode);
    }

    [Fact]
    public async Task Account_List_WithIntMaxValuePage_ShouldReturnEmptyPageWithoutOverflow()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        using var createReq = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            owner.AccessToken,
            tenant.TenantId,
            new CreateAccountRequest("ACC-1", "Acme", "SMB", "organic", null, new DateOnly(2024, 1, 1), null));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(createReq)).StatusCode);

        using var listReq = CreateTenantRequestMessage(
            HttpMethod.Get,
            $"/api/accounts?page={int.MaxValue}&pageSize=20",
            owner.AccessToken,
            tenant.TenantId);
        var listRes = await client.SendAsync(listReq);

        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var paged = await listRes.Content.ReadFromJsonAsync<PagedResult<AccountDto>>();
        Assert.NotNull(paged);
        Assert.Empty(paged.Items);
        Assert.Equal(int.MaxValue, paged.Page);
        Assert.Equal(20, paged.PageSize);
        Assert.Equal(1, paged.TotalCount);
    }

    [Fact]
    public async Task Account_ShouldReturnBadRequest_WhenAccountCreatedDateMissingOrMinValue()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // Missing AccountCreatedDate on Create
        using var createMissing = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            owner.AccessToken,
            tenant.TenantId,
            new
            {
                externalAccountId = "ACC-MISSING",
                segment = "SMB",
                acquisitionChannel = "organic"
            });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(createMissing)).StatusCode);

        // DateOnly.MinValue on Create
        using var createMin = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            owner.AccessToken,
            tenant.TenantId,
            new CreateAccountRequest("ACC-MIN", "Min", "SMB", "organic", null, DateOnly.MinValue, null));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(createMin)).StatusCode);

        // Create a valid account for Update checks
        using var createValid = CreateTenantRequestMessage(
            HttpMethod.Post,
            "/api/accounts",
            owner.AccessToken,
            tenant.TenantId,
            new CreateAccountRequest("ACC-VALID", "Valid", "SMB", "organic", null, new DateOnly(2024, 1, 1), null));
        var validRes = await client.SendAsync(createValid);
        Assert.Equal(HttpStatusCode.Created, validRes.StatusCode);
        var created = (await validRes.Content.ReadFromJsonAsync<AccountDto>())!;

        // Missing AccountCreatedDate on Update
        using var updateMissing = CreateTenantRequestMessage(
            HttpMethod.Put,
            $"/api/accounts/{created.Id}",
            owner.AccessToken,
            tenant.TenantId,
            new
            {
                externalAccountId = "ACC-VALID",
                segment = "SMB",
                acquisitionChannel = "organic"
            });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(updateMissing)).StatusCode);

        // DateOnly.MinValue on Update
        using var updateMin = CreateTenantRequestMessage(
            HttpMethod.Put,
            $"/api/accounts/{created.Id}",
            owner.AccessToken,
            tenant.TenantId,
            new UpdateAccountRequest("ACC-VALID", "Valid", "SMB", "organic", null, DateOnly.MinValue, null));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(updateMin)).StatusCode);
    }
}
