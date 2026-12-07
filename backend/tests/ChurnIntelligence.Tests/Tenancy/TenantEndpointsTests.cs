using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.Tenancy;

public sealed class TenantEndpointsTests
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

    private static async Task<AuthResponse> RegisterUserAsync(HttpClient client, string email)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest(email, "correct horse battery staple"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(payload);
        return payload;
    }

    [Fact]
    public async Task CreateTenant_ShouldProvisionTenantAndAssignOwnerRole()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var auth = await RegisterUserAsync(client, "owner@acme.io");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        var response = await client.PostAsJsonAsync(
            "/api/tenants",
            new CreateTenantRequest("Acme Corp", "  Acme-Corp  "));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<CreateTenantResponse>();
        Assert.NotNull(payload);
        Assert.NotEqual(Guid.Empty, payload.TenantId);
        Assert.Equal("Acme Corp", payload.Name);
        Assert.Equal("acme-corp", payload.Slug);
        Assert.Equal("owner", payload.Role);
    }

    [Fact]
    public async Task CreateTenant_ShouldReturnConflict_WhenSlugAlreadyExists()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var auth = await RegisterUserAsync(client, "owner@acme.io");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        var first = await client.PostAsJsonAsync("/api/tenants", new CreateTenantRequest("Acme", "acme-slug"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var duplicate = await client.PostAsJsonAsync("/api/tenants", new CreateTenantRequest("Acme 2", "ACME-SLUG"));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task CreateTenant_ShouldReturnUnauthorized_WhenAnonymous()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/tenants", new CreateTenantRequest("Acme", "acme"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetTenants_ShouldReturnOnlyActiveMembershipsInActiveTenants_ForCurrentUser()
    {
        var dbName = Guid.NewGuid().ToString();
        using var factory = CreateFactory(dbName);
        using var client = factory.CreateClient();

        var user1 = await RegisterUserAsync(client, "user1@acme.io");
        var user2 = await RegisterUserAsync(client, "user2@acme.io");

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user1.AccessToken);
        var activeTenant = await (await client.PostAsJsonAsync(
            "/api/tenants",
            new CreateTenantRequest("Active Tenant", "active-tenant")))
            .Content.ReadFromJsonAsync<CreateTenantResponse>();
        Assert.NotNull(activeTenant);

        // Seed additional edge-case tenants/memberships using provisioning and tenant-scoped write isolation.
        using (var scope = factory.Services.CreateScope())
        {
            var provisioning = scope.ServiceProvider.GetRequiredService<ChurnIntelligence.Application.Abstractions.Tenancy.ITenantProvisioningService>();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantContext = scope.ServiceProvider.GetRequiredService<ChurnIntelligence.Infrastructure.Tenancy.TenantContext>();
            var now = DateTimeOffset.UtcNow;

            var disabledMembershipTenant = await provisioning.CreateTenantAsync(
                new(user2.User.Id, "Disabled Membership Tenant", "disabled-membership-tenant"));
            var suspendedTenant = await provisioning.CreateTenantAsync(
                new(user1.User.Id, "Suspended Tenant", "suspended-tenant"));
            await provisioning.CreateTenantAsync(
                new(user2.User.Id, "Other User Tenant", "other-user-tenant"));

            // Add disabled membership for user1 inside disabledMembershipTenant's scope.
            tenantContext.SetTenant(disabledMembershipTenant.Tenant!.TenantId, ChurnIntelligence.Domain.Tenancy.TenantRoles.Owner);
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = disabledMembershipTenant.Tenant.TenantId,
                UserId = user1.User.Id,
                Role = "analyst",
                Status = "disabled",
                JoinedAt = now,
                UpdatedAt = now
            });
            await db.SaveChangesAsync();
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantContext = scope.ServiceProvider.GetRequiredService<ChurnIntelligence.Infrastructure.Tenancy.TenantContext>();
            var suspended = await db.Tenants.IgnoreQueryFilters().SingleAsync(t => t.Slug == "suspended-tenant");
            tenantContext.SetTenant(suspended.Id, ChurnIntelligence.Domain.Tenancy.TenantRoles.Owner);
            suspended.Status = "suspended";
            await db.SaveChangesAsync();
        }

        var discoveryResponse = await client.GetAsync("/api/tenants");
        Assert.Equal(HttpStatusCode.OK, discoveryResponse.StatusCode);

        var tenants = await discoveryResponse.Content.ReadFromJsonAsync<List<TenantSummaryResponse>>();
        Assert.NotNull(tenants);
        Assert.Single(tenants);
        Assert.Equal(activeTenant.TenantId, tenants[0].TenantId);
        Assert.Equal("owner", tenants[0].Role);
    }

    [Fact]
    public async Task TenancyContext_ShouldResolveValidMembership_AndSwitchBetweenAuthorizedTenantsAcrossRequests()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var auth = await RegisterUserAsync(client, "multi@acme.io");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        var tenant1 = await (await client.PostAsJsonAsync(
            "/api/tenants",
            new CreateTenantRequest("Tenant One", "tenant-one")))
            .Content.ReadFromJsonAsync<CreateTenantResponse>();

        var tenant2 = await (await client.PostAsJsonAsync(
            "/api/tenants",
            new CreateTenantRequest("Tenant Two", "tenant-two")))
            .Content.ReadFromJsonAsync<CreateTenantResponse>();

        Assert.NotNull(tenant1);
        Assert.NotNull(tenant2);

        using var req1 = new HttpRequestMessage(HttpMethod.Get, "/api/tenancy/context");
        req1.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenant1.TenantId.ToString());
        var res1 = await client.SendAsync(req1);
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);
        var ctx1 = await res1.Content.ReadFromJsonAsync<TenantContextResponse>();
        Assert.NotNull(ctx1);
        Assert.Equal(tenant1.TenantId, ctx1.TenantId);
        Assert.Equal("owner", ctx1.Role);

        using var req2 = new HttpRequestMessage(HttpMethod.Get, "/api/tenancy/context");
        req2.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenant2.TenantId.ToString());
        var res2 = await client.SendAsync(req2);
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        var ctx2 = await res2.Content.ReadFromJsonAsync<TenantContextResponse>();
        Assert.NotNull(ctx2);
        Assert.Equal(tenant2.TenantId, ctx2.TenantId);
        Assert.Equal("owner", ctx2.Role);
    }

    [Fact]
    public async Task TenancyContext_ShouldReturn404_WhenMembershipMissingDisabledOrTenantSuspended()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var user1 = await RegisterUserAsync(client, "user1@acme.io");
        var user2 = await RegisterUserAsync(client, "user2@acme.io");

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user2.AccessToken);
        var user2Tenant = await (await client.PostAsJsonAsync(
            "/api/tenants",
            new CreateTenantRequest("User2 Tenant", "user2-tenant")))
            .Content.ReadFromJsonAsync<CreateTenantResponse>();
        Assert.NotNull(user2Tenant);

        Guid disabledTenantId;
        Guid suspendedTenantId;
        using (var scope = factory.Services.CreateScope())
        {
            var provisioning = scope.ServiceProvider.GetRequiredService<ChurnIntelligence.Application.Abstractions.Tenancy.ITenantProvisioningService>();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantContext = scope.ServiceProvider.GetRequiredService<ChurnIntelligence.Infrastructure.Tenancy.TenantContext>();
            var now = DateTimeOffset.UtcNow;

            var disabledTenant = await provisioning.CreateTenantAsync(
                new(user2.User.Id, "Disabled Membership", "disabled-membership"));
            var suspendedTenant = await provisioning.CreateTenantAsync(
                new(user1.User.Id, "Suspended", "suspended"));

            disabledTenantId = disabledTenant.Tenant!.TenantId;
            suspendedTenantId = suspendedTenant.Tenant!.TenantId;

            tenantContext.SetTenant(disabledTenantId, ChurnIntelligence.Domain.Tenancy.TenantRoles.Owner);
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = disabledTenantId,
                UserId = user1.User.Id,
                Role = "viewer",
                Status = "disabled",
                JoinedAt = now,
                UpdatedAt = now
            });
            await db.SaveChangesAsync();
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantContext = scope.ServiceProvider.GetRequiredService<ChurnIntelligence.Infrastructure.Tenancy.TenantContext>();
            var suspended = await db.Tenants.IgnoreQueryFilters().SingleAsync(t => t.Id == suspendedTenantId);
            tenantContext.SetTenant(suspendedTenantId, ChurnIntelligence.Domain.Tenancy.TenantRoles.Owner);
            suspended.Status = "suspended";
            await db.SaveChangesAsync();
        }

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user1.AccessToken);

        foreach (var targetTenantId in new[] { user2Tenant.TenantId, disabledTenantId, suspendedTenantId, Guid.CreateVersion7() })
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "/api/tenancy/context");
            req.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, targetTenantId.ToString());
            var res = await client.SendAsync(req);

            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }
    }

    [Fact]
    public async Task TenancyContext_ShouldReturn400_ForMissingInvalidEmptyOrDuplicateHeader()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var auth = await RegisterUserAsync(client, "header@acme.io");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        // Missing header
        var missingRes = await client.GetAsync("/api/tenancy/context");
        Assert.Equal(HttpStatusCode.BadRequest, missingRes.StatusCode);

        // Invalid GUID
        using var invalidReq = new HttpRequestMessage(HttpMethod.Get, "/api/tenancy/context");
        invalidReq.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, "not-a-guid");
        var invalidRes = await client.SendAsync(invalidReq);
        Assert.Equal(HttpStatusCode.BadRequest, invalidRes.StatusCode);

        // Guid.Empty
        using var emptyReq = new HttpRequestMessage(HttpMethod.Get, "/api/tenancy/context");
        emptyReq.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, Guid.Empty.ToString());
        var emptyRes = await client.SendAsync(emptyReq);
        Assert.Equal(HttpStatusCode.BadRequest, emptyRes.StatusCode);

        // Multiple header values
        using var multiReq = new HttpRequestMessage(HttpMethod.Get, "/api/tenancy/context");
        multiReq.Headers.Add(
            TenantResolutionMiddleware.TenantHeaderName,
            new[] { Guid.CreateVersion7().ToString(), Guid.CreateVersion7().ToString() });
        var multiRes = await client.SendAsync(multiReq);
        Assert.Equal(HttpStatusCode.BadRequest, multiRes.StatusCode);
    }

    [Fact]
    public async Task TenancyContext_ShouldReturn401_WhenUnauthenticated()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var res = await client.GetAsync("/api/tenancy/context");

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }
}
