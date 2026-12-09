using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChurnIntelligence.Infrastructure.Health;
using ChurnIntelligence.Infrastructure.MlInference;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChurnIntelligence.Tests.Health;

public sealed class HealthEndpointsTests
{
    private sealed class StubHealthCheck(Func<HealthCheckResult> factory) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(factory());
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler)
        {
            Timeout = MlInferenceReadinessHealthCheck.CheckTimeout
        };
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(responder(request));
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(
        Func<HealthCheckResult> postgresCheck,
        Func<HealthCheckResult> mlCheck)
    {
        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=secret-neon-host.example.com;Database=prod;Username=admin;Password=super-secret-password");
            builder.UseSetting("Jwt:Issuer", "https://auth.churn-intelligence.test");
            builder.UseSetting("Jwt:Audience", "churn-intelligence-api");
            builder.UseSetting("Jwt:SigningKey", signingKey);
            builder.UseSetting("Jwt:AccessTokenMinutes", "15");
            builder.UseSetting("MlInference:BaseAddress", "http://ml-inference:8000");

            builder.ConfigureServices(services =>
            {
                services.Configure<HealthCheckServiceOptions>(options =>
                {
                    options.Registrations.Clear();
                    options.Registrations.Add(new HealthCheckRegistration(
                        "postgresql",
                        _ => new StubHealthCheck(postgresCheck),
                        HealthStatus.Unhealthy,
                        ["ready"]));
                    options.Registrations.Add(new HealthCheckRegistration(
                        "ml_inference",
                        _ => new StubHealthCheck(mlCheck),
                        HealthStatus.Unhealthy,
                        ["ready"]));
                });
            });
        });
    }

    [Fact]
    public async Task LiveEndpoint_ShouldReturn200Anonymously_EvenWhenDependenciesAreUnhealthy()
    {
        using var factory = CreateFactory(
            postgresCheck: () => HealthCheckResult.Unhealthy("Host=secret-neon-host;Password=super-secret-password"),
            mlCheck: () => HealthCheckResult.Unhealthy("http://ml-inference:8000 internal stack trace"));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var rawBody = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(rawBody);
        Assert.Equal("Healthy", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("checks").GetArrayLength());
    }

    [Fact]
    public async Task ReadyEndpoint_ShouldReturn200Anonymously_WhenAllDependenciesAreHealthy()
    {
        using var factory = CreateFactory(
            postgresCheck: () => HealthCheckResult.Healthy(),
            mlCheck: () => HealthCheckResult.Healthy());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var rawBody = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(rawBody);
        Assert.Equal("Healthy", doc.RootElement.GetProperty("status").GetString());

        var checks = doc.RootElement.GetProperty("checks").EnumerateArray().ToList();
        Assert.Equal(2, checks.Count);
        Assert.Contains(checks, c => c.GetProperty("name").GetString() == "postgresql" && c.GetProperty("status").GetString() == "Healthy");
        Assert.Contains(checks, c => c.GetProperty("name").GetString() == "ml_inference" && c.GetProperty("status").GetString() == "Healthy");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ReadyEndpoint_ShouldReturn503_AndNeverLeakSensitiveDetails_WhenAnyDependencyFails(
        bool postgresHealthy,
        bool mlHealthy)
    {
        var sensitiveDbException = new InvalidOperationException(
            "FATAL: password authentication failed for Host=secret-neon-host.example.com Password=super-secret-password");
        var sensitiveMlException = new HttpRequestException(
            "Connection refused to http://internal-secret-ml:8000/health with token=abc123");

        using var factory = CreateFactory(
            postgresCheck: () => postgresHealthy
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("Host=secret-neon-host.example.com Password=super-secret-password", sensitiveDbException),
            mlCheck: () => mlHealthy
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("http://internal-secret-ml:8000/health stack trace", sensitiveMlException));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);

        var rawBody = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret-neon-host", rawBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("super-secret-password", rawBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("internal-secret-ml", rawBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stack trace", rawBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("FATAL", rawBody, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(rawBody);
        Assert.Equal("Unhealthy", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task FallbackAuthorizationPolicy_ShouldStillProtectNonHealthEndpoints()
    {
        using var factory = CreateFactory(
            postgresCheck: () => HealthCheckResult.Healthy(),
            mlCheck: () => HealthCheckResult.Healthy());
        using var client = factory.CreateClient();

        var liveResponse = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, liveResponse.StatusCode);

        var protectedResponse = await client.GetAsync("/api/tenants");
        Assert.Equal(HttpStatusCode.Unauthorized, protectedResponse.StatusCode);
    }

    [Fact]
    public async Task MlInferenceReadinessHealthCheck_ShouldReturnHealthyOn200_AndUnhealthyOn503OrError()
    {
        var options = Options.Create(new MlInferenceOptions
        {
            BaseAddress = "http://ml-inference:8000",
            TimeoutSeconds = 30
        });

        // 200 OK -> Healthy
        var okHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"status":"ok","model_loaded":true}""", Encoding.UTF8, "application/json")
        });
        var okCheck = new MlInferenceReadinessHealthCheck(new StubHttpClientFactory(okHandler), options);
        var okResult = await okCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, okResult.Status);
        Assert.Equal("http://ml-inference:8000/health", okHandler.LastRequest?.RequestUri?.ToString());

        // 204 No Content -> Unhealthy (only exact 200 OK is Healthy)
        var noContentHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var noContentCheck = new MlInferenceReadinessHealthCheck(new StubHttpClientFactory(noContentHandler), options);
        var noContentResult = await noContentCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, noContentResult.Status);
        Assert.Null(noContentResult.Exception);

        // 503 ServiceUnavailable -> Unhealthy (without leaking body)
        var degradedHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("""{"status":"degraded","error":"/app/secret/model.joblib"}""", Encoding.UTF8, "application/json")
        });
        var degradedCheck = new MlInferenceReadinessHealthCheck(new StubHttpClientFactory(degradedHandler), options);
        var degradedResult = await degradedCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, degradedResult.Status);
        Assert.Null(degradedResult.Exception);
        Assert.DoesNotContain("model.joblib", degradedResult.Description ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // HttpRequestException -> Unhealthy (without leaking transport exception details)
        var transportErrorHandler = new StubHttpMessageHandler(_ =>
            throw new HttpRequestException("Connection refused to http://secret-internal-ml:8000/health token=top-secret"));
        var transportErrorCheck = new MlInferenceReadinessHealthCheck(new StubHttpClientFactory(transportErrorHandler), options);
        var transportErrorResult = await transportErrorCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, transportErrorResult.Status);
        Assert.Null(transportErrorResult.Exception);
        Assert.DoesNotContain("secret-internal-ml", transportErrorResult.Description ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("top-secret", transportErrorResult.Description ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // Missing/invalid BaseAddress -> Unhealthy
        var badOptions = Options.Create(new MlInferenceOptions { BaseAddress = "" });
        var badConfigCheck = new MlInferenceReadinessHealthCheck(new StubHttpClientFactory(okHandler), badOptions);
        var badConfigResult = await badConfigCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, badConfigResult.Status);

        // Readiness timeout must be strictly shorter than the 30s inference client timeout
        Assert.True(MlInferenceReadinessHealthCheck.CheckTimeout < TimeSpan.FromSeconds(MlInferenceOptions.DefaultTimeoutSeconds));
    }
}
