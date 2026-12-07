using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace ChurnIntelligence.Tests.Authentication;

public sealed class AuthEndpointsTests
{
    private const string TestIssuer = "https://auth.churn-intelligence.test";
    private const string TestAudience = "churn-intelligence-api";

    private static WebApplicationFactory<Program> CreateFactory(
        string databaseName,
        string? signingKey = null)
    {
        signingKey ??= Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=localhost;Database=test;Username=test;Password=test");
            builder.UseSetting("Jwt:Issuer", TestIssuer);
            builder.UseSetting("Jwt:Audience", TestAudience);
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

    private static string CreateJwt(
        string issuer,
        string audience,
        string base64SigningKey,
        DateTime expiresUtc)
    {
        var signingKey = new SymmetricSecurityKey(Convert.FromBase64String(base64SigningKey));
        var credentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);

        var claims = new Claim[]
        {
            new(JwtRegisteredClaimNames.Sub, Guid.CreateVersion7().ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(JwtRegisteredClaimNames.Email, "user@acme.io")
        };

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            notBefore: expiresUtc.AddMinutes(-15),
            expires: expiresUtc,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    [Fact]
    public async Task Register_Login_And_Me_ShouldSucceed_WithValidCredentials()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var registerResponse = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("user@acme.io", "correct horse battery staple"));

        Assert.Equal(HttpStatusCode.Created, registerResponse.StatusCode);

        var registerPayload = await registerResponse.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(registerPayload);
        Assert.Equal("Bearer", registerPayload.TokenType);
        Assert.False(string.IsNullOrWhiteSpace(registerPayload.AccessToken));
        Assert.Equal("user@acme.io", registerPayload.User.Email);

        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("user@acme.io", "correct horse battery staple"));

        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        var loginPayload = await loginResponse.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(loginPayload);
        Assert.False(string.IsNullOrWhiteSpace(loginPayload.AccessToken));

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", loginPayload.AccessToken);

        var meResponse = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);

        var mePayload = await meResponse.Content.ReadFromJsonAsync<AuthUserResponse>();
        Assert.NotNull(mePayload);
        Assert.Equal(loginPayload.User.Id, mePayload.Id);
        Assert.Equal("user@acme.io", mePayload.Email);
        Assert.Equal("user@acme.io", mePayload.UserName);
    }

    [Fact]
    public async Task Register_ShouldReturnConflict_WhenEmailAlreadyExists()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var firstResponse = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("duplicate@acme.io", "correct horse battery staple"));
        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);

        var secondResponse = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("duplicate@acme.io", "another valid password 123"));
        Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);
    }

    [Fact]
    public async Task Register_ShouldReturnConflict_WhenEmailDiffersOnlyByCase()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var firstResponse = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("analyst@acme.io", "correct horse battery staple"));
        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);

        var secondResponse = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("Analyst@Acme.IO", "another valid password 123"));
        Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);
    }

    [Fact]
    public async Task Me_ShouldReturnUnauthorized_WhenTokenIsMissing()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_ShouldReturnUnauthorized_WhenTokenHasInvalidIssuer()
    {
        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        using var factory = CreateFactory(Guid.NewGuid().ToString(), signingKey);
        using var client = factory.CreateClient();

        var token = CreateJwt(
            "https://wrong-issuer.test",
            TestAudience,
            signingKey,
            DateTime.UtcNow.AddMinutes(10));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_ShouldReturnUnauthorized_WhenTokenHasInvalidAudience()
    {
        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        using var factory = CreateFactory(Guid.NewGuid().ToString(), signingKey);
        using var client = factory.CreateClient();

        var token = CreateJwt(
            TestIssuer,
            "wrong-audience",
            signingKey,
            DateTime.UtcNow.AddMinutes(10));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_ShouldReturnUnauthorized_WhenTokenIsExpired()
    {
        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        using var factory = CreateFactory(Guid.NewGuid().ToString(), signingKey);
        using var client = factory.CreateClient();

        var token = CreateJwt(
            TestIssuer,
            TestAudience,
            signingKey,
            DateTime.UtcNow.AddMinutes(-5));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_ShouldReturnUnauthorized_WhenTokenIsSignedWithDifferentKey()
    {
        var configuredKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var differentKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        using var factory = CreateFactory(Guid.NewGuid().ToString(), configuredKey);
        using var client = factory.CreateClient();

        var token = CreateJwt(
            TestIssuer,
            TestAudience,
            differentKey,
            DateTime.UtcNow.AddMinutes(10));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_ShouldReturnUnauthorized_AndLockOutAfterFiveFailedAttempts()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var registerResponse = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("lockout@acme.io", "valid-password-12345"));
        Assert.Equal(HttpStatusCode.Created, registerResponse.StatusCode);

        for (var i = 0; i < 5; i++)
        {
            var failedAttempt = await client.PostAsJsonAsync(
                "/api/auth/login",
                new LoginRequest("lockout@acme.io", "wrong-password-12345"));

            Assert.Equal(HttpStatusCode.Unauthorized, failedAttempt.StatusCode);
        }

        // Even with the correct password, the locked-out user must receive 401 Unauthorized.
        var lockedOutAttempt = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("lockout@acme.io", "valid-password-12345"));

        Assert.Equal(HttpStatusCode.Unauthorized, lockedOutAttempt.StatusCode);
    }

    [Fact]
    public async Task Login_ShouldReturnSameUnauthorized_ForNonExistentUser()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("missing@acme.io", "some-password-12345"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Register_ShouldReturnBadRequest_WhenPasswordIsTooShort()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("short@acme.io", "short123"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
