using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ChurnIntelligence.Api.Configuration;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Application.Abstractions.Email;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Infrastructure.Email;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChurnIntelligence.Tests.Authentication;

public sealed class PasswordResetAndProxyRateLimitTests
{
    private const string TestIssuer = "https://auth.churn-intelligence.test";
    private const string TestAudience = "churn-intelligence-api";
    private const string TestFrontendUrl = "https://exhibition.churn-intelligence.test";

    private sealed class FakeEmailSender : IEmailSender
    {
        public List<EmailMessage> SentMessages { get; } = [];

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            SentMessages.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private static WebApplicationFactory<Program> CreateFactory(
        string databaseName,
        string environment = "Exhibition",
        IDictionary<string, string>? extraSettings = null,
        FakeEmailSender? fakeEmailSender = null,
        TimeSpan? tokenLifespanOverride = null)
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
            builder.UseSetting("AuthSecurity:EnableRateLimiting", "false");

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

                if (fakeEmailSender is not null)
                {
                    services.RemoveAll<IEmailSender>();
                    services.AddSingleton<IEmailSender>(fakeEmailSender);
                }

                if (tokenLifespanOverride.HasValue)
                {
                    services.PostConfigure<DataProtectionTokenProviderOptions>(o =>
                        o.TokenLifespan = tokenLifespanOverride.Value);
                }
            });
        });
    }

    [Fact]
    public async Task AuthConfig_ShouldReflectRegistrationAndEmailFlags()
    {
        await using var factory = CreateFactory(
            $"auth-config-{Guid.NewGuid():N}",
            environment: "Exhibition",
            extraSettings: new Dictionary<string, string>
            {
                ["AuthSecurity:AllowPublicRegistration"] = "true",
                ["Email:Enabled"] = "false",
                ["OpenApi:Enabled"] = "false"
            });

        using var client = factory.CreateClient();

        var configResponse = await client.GetAsync("/api/auth/config");
        Assert.Equal(HttpStatusCode.OK, configResponse.StatusCode);

        var config = await configResponse.Content.ReadFromJsonAsync<AuthConfigResponse>();
        Assert.NotNull(config);
        Assert.True(config.PublicRegistrationEnabled);
        Assert.False(config.PasswordResetEnabled);

        // OpenAPI must NOT be exposed anonymously in Exhibition when OpenApi:Enabled=false
        var openApiResponse = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.Unauthorized, openApiResponse.StatusCode);
    }

    [Fact]
    public async Task PublicRegistration_ThenAuthenticate_ThenCreateTenant_AndEnforceIsolation()
    {
        await using var factory = CreateFactory(
            $"auth-tenant-journey-{Guid.NewGuid():N}",
            environment: "Exhibition",
            extraSettings: new Dictionary<string, string>
            {
                ["AuthSecurity:AllowPublicRegistration"] = "true"
            });

        using var client = factory.CreateClient();

        // Stage 1: Register creates user account only (no tenant yet)
        var reg1 = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("visitor1@acme.io", "VeryStrongPass123!"));
        Assert.Equal(HttpStatusCode.Created, reg1.StatusCode);
        var auth1 = await reg1.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(auth1);

        // Stage 2: Authenticate with returned Bearer token
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth1.AccessToken);
        var meResponse = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);

        var initialTenantsJson = await client.GetFromJsonAsync<JsonElement>("/api/tenants");
        Assert.Equal(JsonValueKind.Array, initialTenantsJson.ValueKind);
        Assert.Equal(0, initialTenantsJson.GetArrayLength());

        // Stage 3: Create own tenant/workspace via POST /api/tenants
        var createTenant1 = await client.PostAsJsonAsync(
            "/api/tenants",
            new { name = "Visitor One Workspace", slug = $"visitor-one-{Guid.NewGuid():N}"[..24] });
        Assert.Equal(HttpStatusCode.Created, createTenant1.StatusCode);
        var tenant1Json = await createTenant1.Content.ReadFromJsonAsync<JsonElement>();
        var tenant1Id = tenant1Json.GetProperty("tenantId").GetGuid();

        // Stage 4: Second visitor creates separate tenant and cannot access first tenant
        using var client2 = factory.CreateClient();
        var reg2 = await client2.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("visitor2@acme.io", "VeryStrongPass456!"));
        Assert.Equal(HttpStatusCode.Created, reg2.StatusCode);
        var auth2 = await reg2.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(auth2);

        client2.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth2.AccessToken);
        var createTenant2 = await client2.PostAsJsonAsync(
            "/api/tenants",
            new { name = "Visitor Two Workspace", slug = $"visitor-two-{Guid.NewGuid():N}"[..24] });
        Assert.Equal(HttpStatusCode.Created, createTenant2.StatusCode);

        using var crossTenantReq = new HttpRequestMessage(HttpMethod.Get, "/api/tenancy/context");
        crossTenantReq.Headers.Add("X-Tenant-Id", tenant1Id.ToString());
        var crossTenantRes = await client2.SendAsync(crossTenantReq);
        Assert.Equal(HttpStatusCode.NotFound, crossTenantRes.StatusCode);
    }

    [Fact]
    public async Task ForgotAndResetPassword_ShouldReturn503_WhenEmailIsDisabled()
    {
        await using var factory = CreateFactory(
            $"reset-disabled-{Guid.NewGuid():N}",
            extraSettings: new Dictionary<string, string>
            {
                ["Email:Enabled"] = "false"
            });

        using var client = factory.CreateClient();

        var forgotRes = await client.PostAsJsonAsync(
            "/api/auth/forgot-password",
            new ForgotPasswordRequest("user@acme.io"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, forgotRes.StatusCode);

        var resetRes = await client.PostAsJsonAsync(
            "/api/auth/reset-password",
            new ResetPasswordRequest("user@acme.io", "abc", "NewStrongPassword123!"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, resetRes.StatusCode);
    }

    [Fact]
    public async Task PasswordReset_FullFlow_ShouldPreventEnumeration_BeSingleUse_AndResetPassword()
    {
        var fakeEmailSender = new FakeEmailSender();
        await using var factory = CreateFactory(
            $"reset-full-{Guid.NewGuid():N}",
            extraSettings: new Dictionary<string, string>
            {
                ["AuthSecurity:AllowPublicRegistration"] = "true",
                ["Email:Enabled"] = "true",
                ["Email:ResendApiKey"] = "re_test_fake_key_12345",
                ["Email:FromAddress"] = "noreply@churn-intelligence.test",
                ["PasswordReset:FrontendBaseUrl"] = TestFrontendUrl,
                ["PasswordReset:TokenLifespanMinutes"] = "60"
            },
            fakeEmailSender: fakeEmailSender);

        using var client = factory.CreateClient();

        var reg = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("alice@acme.io", "OriginalStrongPass123!"));
        Assert.Equal(HttpStatusCode.Created, reg.StatusCode);

        // Non-existent account returns identical 200 OK without sending email
        var unknownForgot = await client.PostAsJsonAsync(
            "/api/auth/forgot-password",
            new ForgotPasswordRequest("nobody@acme.io"));
        Assert.Equal(HttpStatusCode.OK, unknownForgot.StatusCode);
        var unknownBody = await unknownForgot.Content.ReadFromJsonAsync<ForgotPasswordResponse>();
        Assert.Empty(fakeEmailSender.SentMessages);

        // Existing account returns identical 200 OK and dispatches email with reset link
        var knownForgot = await client.PostAsJsonAsync(
            "/api/auth/forgot-password",
            new ForgotPasswordRequest("alice@acme.io"));
        Assert.Equal(HttpStatusCode.OK, knownForgot.StatusCode);
        var knownBody = await knownForgot.Content.ReadFromJsonAsync<ForgotPasswordResponse>();
        Assert.Equal(unknownBody!.Message, knownBody!.Message);

        var sent = Assert.Single(fakeEmailSender.SentMessages);
        Assert.Equal("alice@acme.io", sent.ToEmail);
        var token = ExtractTokenFromTextBody(sent.TextBody);
        Assert.False(string.IsNullOrWhiteSpace(token));

        // Reset with valid token succeeds
        var resetOk = await client.PostAsJsonAsync(
            "/api/auth/reset-password",
            new ResetPasswordRequest("alice@acme.io", token, "UpdatedStrongPass999!"));
        Assert.Equal(HttpStatusCode.OK, resetOk.StatusCode);

        // Old password fails
        var oldLogin = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("alice@acme.io", "OriginalStrongPass123!"));
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);

        // New password succeeds
        var newLogin = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("alice@acme.io", "UpdatedStrongPass999!"));
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);

        // Reusing the same token fails (single-use)
        var reuseRes = await client.PostAsJsonAsync(
            "/api/auth/reset-password",
            new ResetPasswordRequest("alice@acme.io", token, "AnotherStrongPass888!"));
        Assert.Equal(HttpStatusCode.BadRequest, reuseRes.StatusCode);
    }

    [Fact]
    public async Task PasswordReset_ShouldRejectExpiredToken()
    {
        var fakeEmailSender = new FakeEmailSender();
        await using var factory = CreateFactory(
            $"reset-expired-{Guid.NewGuid():N}",
            extraSettings: new Dictionary<string, string>
            {
                ["AuthSecurity:AllowPublicRegistration"] = "true",
                ["Email:Enabled"] = "true",
                ["Email:ResendApiKey"] = "re_test_fake_key_12345",
                ["Email:FromAddress"] = "noreply@churn-intelligence.test",
                ["PasswordReset:FrontendBaseUrl"] = TestFrontendUrl
            },
            fakeEmailSender: fakeEmailSender,
            tokenLifespanOverride: TimeSpan.FromMilliseconds(50));

        using var client = factory.CreateClient();

        var reg = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("bob@acme.io", "OriginalStrongPass123!"));
        Assert.Equal(HttpStatusCode.Created, reg.StatusCode);

        var forgot = await client.PostAsJsonAsync(
            "/api/auth/forgot-password",
            new ForgotPasswordRequest("bob@acme.io"));
        Assert.Equal(HttpStatusCode.OK, forgot.StatusCode);

        var sent = Assert.Single(fakeEmailSender.SentMessages);
        var token = ExtractTokenFromTextBody(sent.TextBody);

        await Task.Delay(150);

        var resetRes = await client.PostAsJsonAsync(
            "/api/auth/reset-password",
            new ResetPasswordRequest("bob@acme.io", token, "ExpiredTestPass999!"));
        Assert.Equal(HttpStatusCode.BadRequest, resetRes.StatusCode);
    }

    [Fact]
    public async Task ResendEmailSender_ShouldCallResendHttpsApiWithBearerAuth()
    {
        HttpRequestMessage? capturedRequest = null;
        string? capturedBody = null;

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            capturedRequest = req;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { id = "email_123" })
            };
        });

        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api.resend.com/")
        };

        var options = Options.Create(new EmailOptions
        {
            Enabled = true,
            ResendApiKey = "re_secret_test_key",
            FromAddress = "noreply@example.com",
            FromName = "Churn Test"
        });

        var sender = new ResendEmailSender(httpClient, options, NullLogger<ResendEmailSender>.Instance);
        await sender.SendAsync(new EmailMessage(
            "recipient@example.com",
            "Reset Subject",
            "<p>HTML</p>",
            "TEXT"));

        Assert.NotNull(capturedRequest);
        Assert.Equal(HttpMethod.Post, capturedRequest!.Method);
        Assert.Equal("https://api.resend.com/emails", capturedRequest.RequestUri!.ToString());
        Assert.Equal("Bearer", capturedRequest.Headers.Authorization!.Scheme);
        Assert.Equal("re_secret_test_key", capturedRequest.Headers.Authorization.Parameter);

        Assert.NotNull(capturedBody);
        using var json = JsonDocument.Parse(capturedBody!);
        Assert.Equal("Churn Test <noreply@example.com>", json.RootElement.GetProperty("from").GetString());
        Assert.Equal("recipient@example.com", json.RootElement.GetProperty("to")[0].GetString());
        Assert.Equal("Reset Subject", json.RootElement.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task RateLimiting_ShouldIgnoreSpoofedHeaders_AndIsolateVerifiedBffClients()
    {
        const string sharedSecret = "super-secret-bff-key-at-least-32-bytes-long";
        await using var factory = CreateFactory(
            $"ratelimit-bff-{Guid.NewGuid():N}",
            environment: "Exhibition",
            extraSettings: new Dictionary<string, string>
            {
                ["AuthSecurity:EnableRateLimiting"] = "true",
                ["AuthSecurity:PermitLimit"] = "2",
                ["AuthSecurity:WindowSeconds"] = "60",
                ["ReverseProxy:Enabled"] = "false",
                ["ReverseProxy:TrustedBffSharedSecret"] = sharedSecret
            });

        using var client = factory.CreateClient();

        // Spoofed X-Forwarded-For and unauthenticated X-Churn-Client-Ip must NOT bypass rate limit
        for (var i = 0; i < 2; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = JsonContent.Create(new LoginRequest("x@acme.io", "WrongPass12345!"))
            };
            req.Headers.Add("X-Forwarded-For", $"198.51.100.{i + 1}");
            req.Headers.Add(ReverseProxyOptions.DefaultTrustedBffClientIpHeader, $"198.51.100.{i + 10}");
            req.Headers.Add(ReverseProxyOptions.DefaultTrustedBffSecretHeader, "wrong-secret");

            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        using (var blockedReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest("x@acme.io", "WrongPass12345!"))
        })
        {
            blockedReq.Headers.Add("X-Forwarded-For", "203.0.113.99");
            var blockedRes = await client.SendAsync(blockedReq);
            Assert.Equal(HttpStatusCode.TooManyRequests, blockedRes.StatusCode);
        }

        // Verified BFF client IP for a different visitor gets its own independent quota
        for (var i = 0; i < 2; i++)
        {
            using var visitorReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = JsonContent.Create(new LoginRequest("x@acme.io", "WrongPass12345!"))
            };
            visitorReq.Headers.Add(ReverseProxyOptions.DefaultTrustedBffClientIpHeader, "203.0.113.42");
            visitorReq.Headers.Add(ReverseProxyOptions.DefaultTrustedBffSecretHeader, sharedSecret);

            var visitorRes = await client.SendAsync(visitorReq);
            Assert.Equal(HttpStatusCode.Unauthorized, visitorRes.StatusCode);
        }

        // 3rd request from that same verified visitor hits 429
        using (var visitorBlocked = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest("x@acme.io", "WrongPass12345!"))
        })
        {
            visitorBlocked.Headers.Add(ReverseProxyOptions.DefaultTrustedBffClientIpHeader, "203.0.113.42");
            visitorBlocked.Headers.Add(ReverseProxyOptions.DefaultTrustedBffSecretHeader, sharedSecret);

            var res = await client.SendAsync(visitorBlocked);
            Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode);
        }
    }

    private static string ExtractTokenFromTextBody(string textBody)
    {
        var line = textBody
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .First(l => l.StartsWith(TestFrontendUrl, StringComparison.Ordinal));
        var uri = new Uri(line.Trim());
        var query = QueryHelpers.ParseQuery(uri.Query);
        return query["token"].ToString();
    }
}
