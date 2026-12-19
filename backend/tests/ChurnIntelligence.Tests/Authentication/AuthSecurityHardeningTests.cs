using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.Authentication;

public sealed class AuthSecurityHardeningTests
{
    private const string TestIssuer = "https://auth.churn-intelligence.test";
    private const string TestAudience = "churn-intelligence-api";

    private static WebApplicationFactory<Program> CreateFactory(
        string databaseName,
        string environment = "Development",
        IDictionary<string, string>? extraSettings = null)
    {
        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=localhost;Database=test;Username=test;Password=test");
            builder.UseSetting("Jwt:Issuer", TestIssuer);
            builder.UseSetting("Jwt:Audience", TestAudience);
            builder.UseSetting("Jwt:SigningKey", signingKey);
            builder.UseSetting("Jwt:AccessTokenMinutes", "15");

            if (extraSettings is not null)
            {
                foreach (var kv in extraSettings)
                {
                    builder.UseSetting(kv.Key, kv.Value);
                }
            }

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();

                services.AddDbContext<AppDbContext>(options =>
                    options.UseInMemoryDatabase(databaseName));
            });
        });
    }

    [Fact]
    public async Task Register_ShouldFailClosedWith403_InProductionWhenUnconfigured()
    {
        await using var factory = CreateFactory(
            $"auth-prod-default-{Guid.NewGuid():N}",
            environment: "Production");

        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("blocked-prod@acme.io", "VeryStrongPass123!"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(403, problem.Status);
        Assert.Equal("Registration disabled.", problem.Title);
    }

    [Fact]
    public async Task Register_ShouldSucceed_InProductionWhenExplicitlyEnabled()
    {
        await using var factory = CreateFactory(
            $"auth-prod-enabled-{Guid.NewGuid():N}",
            environment: "Production",
            extraSettings: new Dictionary<string, string>
            {
                ["AuthSecurity:AllowPublicRegistration"] = "true"
            });

        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("allowed-prod@acme.io", "VeryStrongPass123!"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Register_ShouldReturn403Forbidden_WhenPublicRegistrationIsDisabledInDevelopment()
    {
        await using var factory = CreateFactory(
            $"auth-reg-disabled-{Guid.NewGuid():N}",
            environment: "Development",
            extraSettings: new Dictionary<string, string>
            {
                ["AuthSecurity:AllowPublicRegistration"] = "false"
            });

        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("blocked@acme.io", "VeryStrongPass123!"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(403, problem.Status);
        Assert.Equal("Registration disabled.", problem.Title);
    }

    [Fact]
    public async Task Login_ShouldReturn429TooManyRequests_WhenRateLimitExceeded()
    {
        await using var factory = CreateFactory(
            $"auth-rate-limit-{Guid.NewGuid():N}",
            environment: "Development",
            extraSettings: new Dictionary<string, string>
            {
                ["AuthSecurity:EnableRateLimiting"] = "true",
                ["AuthSecurity:PermitLimit"] = "2",
                ["AuthSecurity:WindowSeconds"] = "60"
            });

        using var client = factory.CreateClient();

        var payload = new LoginRequest("nobody@acme.io", "SomePassword123!");

        var first = await client.PostAsJsonAsync("/api/auth/login", payload);
        var second = await client.PostAsJsonAsync("/api/auth/login", payload);
        var third = await client.PostAsJsonAsync("/api/auth/login", payload);

        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);

        var problem = await third.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(429, problem.Status);
        Assert.Equal("Too many requests.", problem.Title);
    }
}
