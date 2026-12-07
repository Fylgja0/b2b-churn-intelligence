using System.Security.Claims;
using System.Security.Cryptography;
using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ChurnIntelligence.Tests.Authorization;

public sealed class TenantAuthorizationTests
{
    private static WebApplicationFactory<Program> CreateFactory()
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
        });
    }

    [Theory]
    [InlineData(TenantRoles.Owner, true, true, true, true)]
    [InlineData(TenantRoles.Admin, true, true, true, false)]
    [InlineData(TenantRoles.Analyst, true, true, false, false)]
    [InlineData(TenantRoles.Viewer, true, false, false, false)]
    [InlineData("superadmin", false, false, false, false)]
    [InlineData("OWNER", false, false, false, false)]
    public async Task Policies_ShouldEnforceRoleMatrix_FromTenantContext(
        string role,
        bool expectedRead,
        bool expectedWrite,
        bool expectedManageMembers,
        bool expectedOwner)
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();

        var tenantContext = scope.ServiceProvider.GetRequiredService<TenantContext>();
        tenantContext.SetTenant(Guid.CreateVersion7(), role);

        var authService = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Guid.CreateVersion7().ToString())], "Bearer"));

        Assert.Equal(expectedRead, (await authService.AuthorizeAsync(user, null, TenantPolicies.TenantRead)).Succeeded);
        Assert.Equal(expectedWrite, (await authService.AuthorizeAsync(user, null, TenantPolicies.TenantWrite)).Succeeded);
        Assert.Equal(expectedManageMembers, (await authService.AuthorizeAsync(user, null, TenantPolicies.TenantManageMembers)).Succeeded);
        Assert.Equal(expectedOwner, (await authService.AuthorizeAsync(user, null, TenantPolicies.TenantOwner)).Succeeded);
    }

    [Fact]
    public async Task Policies_ShouldFail_WhenTenantContextIsUnset_EvenWithJwtRoleClaim()
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();

        var authService = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var userWithSpoofedRole = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", Guid.CreateVersion7().ToString()),
            new Claim(ClaimTypes.Role, TenantRoles.Owner),
            new Claim("role", TenantRoles.Owner)
        ], "Bearer"));

        Assert.False((await authService.AuthorizeAsync(userWithSpoofedRole, null, TenantPolicies.TenantRead)).Succeeded);
        Assert.False((await authService.AuthorizeAsync(userWithSpoofedRole, null, TenantPolicies.TenantWrite)).Succeeded);
        Assert.False((await authService.AuthorizeAsync(userWithSpoofedRole, null, TenantPolicies.TenantManageMembers)).Succeeded);
        Assert.False((await authService.AuthorizeAsync(userWithSpoofedRole, null, TenantPolicies.TenantOwner)).Succeeded);
    }

    [Fact]
    public async Task Policies_ShouldFail_WhenUserIsUnauthenticated_EvenIfTenantContextIsOwner()
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();

        var tenantContext = scope.ServiceProvider.GetRequiredService<TenantContext>();
        tenantContext.SetTenant(Guid.CreateVersion7(), TenantRoles.Owner);

        var authService = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var unauthenticatedUser = new ClaimsPrincipal(new ClaimsIdentity());

        Assert.False((await authService.AuthorizeAsync(unauthenticatedUser, null, TenantPolicies.TenantRead)).Succeeded);
        Assert.False((await authService.AuthorizeAsync(unauthenticatedUser, null, TenantPolicies.TenantWrite)).Succeeded);
        Assert.False((await authService.AuthorizeAsync(unauthenticatedUser, null, TenantPolicies.TenantManageMembers)).Succeeded);
        Assert.False((await authService.AuthorizeAsync(unauthenticatedUser, null, TenantPolicies.TenantOwner)).Succeeded);
    }
}
