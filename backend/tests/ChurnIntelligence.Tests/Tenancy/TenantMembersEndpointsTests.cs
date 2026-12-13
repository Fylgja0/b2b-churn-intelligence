using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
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

namespace ChurnIntelligence.Tests.Tenancy;

public sealed class TenantMembersEndpointsTests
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

    private static HttpRequestMessage CreateTenantRequest(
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
    public async Task Owner_ShouldListAddUpdateRoleRemove_AndReactivateMembers()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var candidate = await RegisterAsync(client, "Analyst.User@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // Add registered user by non-normalized email
        using var addReq = CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            owner.AccessToken,
            tenant.TenantId,
            new AddTenantMemberRequest("  analyst.user@acme.io ", TenantRoles.Admin));
        var addRes = await client.SendAsync(addReq);
        Assert.Equal(HttpStatusCode.Created, addRes.StatusCode);

        var added = await addRes.Content.ReadFromJsonAsync<TenantMemberDto>();
        Assert.NotNull(added);
        Assert.Equal(candidate.User.Id, added.UserId);
        Assert.Equal(TenantRoles.Admin, added.Role);
        Assert.Equal(TenantMemberStatuses.Active, added.Status);

        // Duplicate active membership -> 409
        using var dupReq = CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            owner.AccessToken,
            tenant.TenantId,
            new AddTenantMemberRequest("analyst.user@acme.io", TenantRoles.Viewer));
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(dupReq)).StatusCode);

        // Update role admin -> analyst
        using var patchReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/tenancy/members/{candidate.User.Id}/role",
            owner.AccessToken,
            tenant.TenantId,
            new UpdateTenantMemberRoleRequest(TenantRoles.Analyst));
        var patchRes = await client.SendAsync(patchReq);
        Assert.Equal(HttpStatusCode.OK, patchRes.StatusCode);
        var updated = await patchRes.Content.ReadFromJsonAsync<TenantMemberDto>();
        Assert.NotNull(updated);
        Assert.Equal(TenantRoles.Analyst, updated.Role);

        // Remove member -> soft disabled
        using var delReq = CreateTenantRequest(
            HttpMethod.Delete,
            $"/api/tenancy/members/{candidate.User.Id}",
            owner.AccessToken,
            tenant.TenantId);
        var delRes = await client.SendAsync(delReq);
        Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
        var removed = await delRes.Content.ReadFromJsonAsync<TenantMemberDto>();
        Assert.NotNull(removed);
        Assert.Equal(TenantMemberStatuses.Disabled, removed.Status);

        // Deterministic second removal -> 404
        using var delAgainReq = CreateTenantRequest(
            HttpMethod.Delete,
            $"/api/tenancy/members/{candidate.User.Id}",
            owner.AccessToken,
            tenant.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(delAgainReq)).StatusCode);

        // List still shows member history with disabled status
        using var listReq = CreateTenantRequest(
            HttpMethod.Get,
            "/api/tenancy/members",
            owner.AccessToken,
            tenant.TenantId);
        var listRes = await client.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var members = await listRes.Content.ReadFromJsonAsync<List<TenantMemberDto>>();
        Assert.NotNull(members);
        Assert.Equal(2, members.Count);
        Assert.Contains(members, m => m.UserId == candidate.User.Id && m.Status == TenantMemberStatuses.Disabled);

        // Re-adding disabled member reactivates cleanly
        using var reactivateReq = CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            owner.AccessToken,
            tenant.TenantId,
            new AddTenantMemberRequest("analyst.user@acme.io", TenantRoles.Viewer));
        var reactivateRes = await client.SendAsync(reactivateReq);
        Assert.Equal(HttpStatusCode.Created, reactivateRes.StatusCode);
        var reactivated = await reactivateRes.Content.ReadFromJsonAsync<TenantMemberDto>();
        Assert.NotNull(reactivated);
        Assert.Equal(TenantMemberStatuses.Active, reactivated.Status);
        Assert.Equal(TenantRoles.Viewer, reactivated.Role);
    }

    [Fact]
    public async Task Admin_ShouldManageAnalystAndViewer_ButBeBlockedFromAdminAndOwnerOperations()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var adminActor = await RegisterAsync(client, "admin1@acme.io");
        var otherAdmin = await RegisterAsync(client, "admin2@acme.io");
        var viewerTarget = await RegisterAsync(client, "viewer@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // Owner adds adminActor and otherAdmin
        await client.SendAsync(CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            owner.AccessToken,
            tenant.TenantId,
            new AddTenantMemberRequest("admin1@acme.io", TenantRoles.Admin)));

        await client.SendAsync(CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            owner.AccessToken,
            tenant.TenantId,
            new AddTenantMemberRequest("admin2@acme.io", TenantRoles.Admin)));

        // Admin can add viewer
        var addViewerRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            adminActor.AccessToken,
            tenant.TenantId,
            new AddTenantMemberRequest("viewer@acme.io", TenantRoles.Viewer)));
        Assert.Equal(HttpStatusCode.Created, addViewerRes.StatusCode);

        // Admin can promote viewer -> analyst
        var promoteToAnalystRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/tenancy/members/{viewerTarget.User.Id}/role",
            adminActor.AccessToken,
            tenant.TenantId,
            new UpdateTenantMemberRoleRequest(TenantRoles.Analyst)));
        Assert.Equal(HttpStatusCode.OK, promoteToAnalystRes.StatusCode);

        // Admin CANNOT add an admin -> 403
        var extraUser = await RegisterAsync(client, "extra@acme.io");
        var adminAddAdminRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            adminActor.AccessToken,
            tenant.TenantId,
            new AddTenantMemberRequest(extraUser.User.Email, TenantRoles.Admin)));
        Assert.Equal(HttpStatusCode.Forbidden, adminAddAdminRes.StatusCode);

        // Admin CANNOT promote analyst -> admin -> 403
        var adminPromoteToAdminRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/tenancy/members/{viewerTarget.User.Id}/role",
            adminActor.AccessToken,
            tenant.TenantId,
            new UpdateTenantMemberRoleRequest(TenantRoles.Admin)));
        Assert.Equal(HttpStatusCode.Forbidden, adminPromoteToAdminRes.StatusCode);

        // Admin CANNOT modify another admin -> 403
        var adminModifyAdminRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/tenancy/members/{otherAdmin.User.Id}/role",
            adminActor.AccessToken,
            tenant.TenantId,
            new UpdateTenantMemberRoleRequest(TenantRoles.Viewer)));
        Assert.Equal(HttpStatusCode.Forbidden, adminModifyAdminRes.StatusCode);

        // Admin CANNOT remove another admin -> 403
        var adminRemoveAdminRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Delete,
            $"/api/tenancy/members/{otherAdmin.User.Id}",
            adminActor.AccessToken,
            tenant.TenantId));
        Assert.Equal(HttpStatusCode.Forbidden, adminRemoveAdminRes.StatusCode);

        // Admin CAN remove analyst
        var adminRemoveAnalystRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Delete,
            $"/api/tenancy/members/{viewerTarget.User.Id}",
            adminActor.AccessToken,
            tenant.TenantId));
        Assert.Equal(HttpStatusCode.OK, adminRemoveAnalystRes.StatusCode);
    }

    [Fact]
    public async Task OwnerRole_ShouldNeverBeAssignedModifiedOrRemoved()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var candidate = await RegisterAsync(client, "cand@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // Assigning owner on add -> 400
        var addOwnerRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            owner.AccessToken,
            tenant.TenantId,
            new AddTenantMemberRequest("cand@acme.io", TenantRoles.Owner)));
        Assert.Equal(HttpStatusCode.BadRequest, addOwnerRes.StatusCode);

        // Add as viewer first, then try promoting to owner -> 400
        await client.SendAsync(CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            owner.AccessToken,
            tenant.TenantId,
            new AddTenantMemberRequest("cand@acme.io", TenantRoles.Viewer)));

        var promoteOwnerRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/tenancy/members/{candidate.User.Id}/role",
            owner.AccessToken,
            tenant.TenantId,
            new UpdateTenantMemberRoleRequest(TenantRoles.Owner)));
        Assert.Equal(HttpStatusCode.BadRequest, promoteOwnerRes.StatusCode);

        // Demoting existing owner -> 409
        var demoteOwnerRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/tenancy/members/{owner.User.Id}/role",
            owner.AccessToken,
            tenant.TenantId,
            new UpdateTenantMemberRoleRequest(TenantRoles.Admin)));
        Assert.Equal(HttpStatusCode.Conflict, demoteOwnerRes.StatusCode);

        // Removing existing owner -> 409
        var removeOwnerRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Delete,
            $"/api/tenancy/members/{owner.User.Id}",
            owner.AccessToken,
            tenant.TenantId));
        Assert.Equal(HttpStatusCode.Conflict, removeOwnerRes.StatusCode);
    }

    [Fact]
    public async Task AnalystAndViewer_ShouldBeDeniedOnAllMemberManagementEndpoints()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var analyst = await RegisterAsync(client, "analyst@acme.io");
        var viewer = await RegisterAsync(client, "viewer@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        await client.SendAsync(CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            owner.AccessToken,
            tenant.TenantId,
            new AddTenantMemberRequest("analyst@acme.io", TenantRoles.Analyst)));

        await client.SendAsync(CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            owner.AccessToken,
            tenant.TenantId,
            new AddTenantMemberRequest("viewer@acme.io", TenantRoles.Viewer)));

        foreach (var token in new[] { analyst.AccessToken, viewer.AccessToken })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(CreateTenantRequest(
                HttpMethod.Get, "/api/tenancy/members", token, tenant.TenantId))).StatusCode);

            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(CreateTenantRequest(
                HttpMethod.Post, "/api/tenancy/members", token, tenant.TenantId,
                new AddTenantMemberRequest("other@acme.io", TenantRoles.Viewer)))).StatusCode);

            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(CreateTenantRequest(
                HttpMethod.Patch, $"/api/tenancy/members/{viewer.User.Id}/role", token, tenant.TenantId,
                new UpdateTenantMemberRoleRequest(TenantRoles.Analyst)))).StatusCode);

            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(CreateTenantRequest(
                HttpMethod.Delete, $"/api/tenancy/members/{viewer.User.Id}", token, tenant.TenantId))).StatusCode);
        }
    }

    [Fact]
    public async Task UnknownEmail_AndCrossTenantAccess_ShouldBeRejectedSafely()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var ownerA = await RegisterAsync(client, "a@acme.io");
        var ownerB = await RegisterAsync(client, "b@beta.io");
        var tenantA = await CreateTenantAsync(client, ownerA.AccessToken, "Acme", "acme");
        var tenantB = await CreateTenantAsync(client, ownerB.AccessToken, "Beta", "beta");

        // Unknown email -> 404
        var unknownRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Post,
            "/api/tenancy/members",
            ownerA.AccessToken,
            tenantA.TenantId,
            new AddTenantMemberRequest("missing@acme.io", TenantRoles.Viewer)));
        Assert.Equal(HttpStatusCode.NotFound, unknownRes.StatusCode);

        // Cross-tenant target userId in Tenant A -> 404
        var crossPatchRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/tenancy/members/{ownerB.User.Id}/role",
            ownerA.AccessToken,
            tenantA.TenantId,
            new UpdateTenantMemberRoleRequest(TenantRoles.Viewer)));
        Assert.Equal(HttpStatusCode.NotFound, crossPatchRes.StatusCode);

        var crossDeleteRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Delete,
            $"/api/tenancy/members/{ownerB.User.Id}",
            ownerA.AccessToken,
            tenantA.TenantId));
        Assert.Equal(HttpStatusCode.NotFound, crossDeleteRes.StatusCode);

        // Owner A spoofing Tenant B header -> 404 from TenantResolutionMiddleware
        var spoofListRes = await client.SendAsync(CreateTenantRequest(
            HttpMethod.Get,
            "/api/tenancy/members",
            ownerA.AccessToken,
            tenantB.TenantId));
        Assert.Equal(HttpStatusCode.NotFound, spoofListRes.StatusCode);
    }
}
