using System.Net;
using System.Text;
using System.Text.Json;
using ChurnIntelligence.Application.Abstractions.MlInference;
using ChurnIntelligence.Infrastructure;
using ChurnIntelligence.Infrastructure.MlInference;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChurnIntelligence.Tests.MlInference;

public sealed class ChurnInferenceHttpClientTests
{
    private static ChurnInferenceRecord CreateRecord(
        string segment = "enterprise",
        string acquisitionChannel = "referral",
        int accountAgeDays = 730,
        int subscriptionTenureDays = 450,
        int startMonth = 3,
        string planName = "Growth") =>
        new(segment, acquisitionChannel, accountAgeDays, subscriptionTenureDays, startMonth, planName);

    private static ChurnInferenceHttpClient CreateClient(
        FakeHttpMessageHandler handler,
        TimeSpan? timeout = null)
    {
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://127.0.0.1:8000", UriKind.Absolute),
            Timeout = timeout ?? TimeSpan.FromSeconds(30)
        };
        return new ChurnInferenceHttpClient(httpClient);
    }

    private sealed class FakeHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            if (request.Content is not null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            return await responder(request, cancellationToken);
        }
    }

    private static FakeHttpMessageHandler JsonResponder(
        HttpStatusCode statusCode,
        string json) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));

    private static readonly string ValidArtifactSha256 = new('a', 64);

    [Fact]
    public async Task PredictAsync_ShouldPostToPredictEndpoint_WithExactSnakeCaseJsonContract()
    {
        var handler = JsonResponder(
            HttpStatusCode.OK,
            $$"""{"model_version":"1.0.0-prototype","artifact_sha256":"{{ValidArtifactSha256}}","predictions":[{"churn_probability":0.234567}]}""");
        var client = CreateClient(handler);

        var response = await client.PredictAsync([CreateRecord()]);

        Assert.Equal(1, handler.CallCount);
        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, handler.LastRequest.Method);
        Assert.Equal("/v1/predict", handler.LastRequest.RequestUri?.AbsolutePath);

        Assert.NotNull(handler.LastRequestBody);
        using var doc = JsonDocument.Parse(handler.LastRequestBody);
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("records", out var recordsElement));
        Assert.Equal(1, recordsElement.GetArrayLength());

        var first = recordsElement[0];
        var propertyNames = first.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(
            [
                "segment",
                "acquisition_channel",
                "account_age_days_at_t0",
                "subscription_tenure_days_at_t0",
                "subscription_start_month",
                "plan_name"
            ],
            propertyNames);

        Assert.Equal("enterprise", first.GetProperty("segment").GetString());
        Assert.Equal("referral", first.GetProperty("acquisition_channel").GetString());
        Assert.Equal(730, first.GetProperty("account_age_days_at_t0").GetInt32());
        Assert.Equal(450, first.GetProperty("subscription_tenure_days_at_t0").GetInt32());
        Assert.Equal(3, first.GetProperty("subscription_start_month").GetInt32());
        Assert.Equal("Growth", first.GetProperty("plan_name").GetString());

        Assert.Equal("1.0.0-prototype", response.ModelVersion);
        Assert.Equal(ValidArtifactSha256, response.ArtifactSha256);
        Assert.Single(response.Predictions);
        Assert.Equal(0.234567, response.Predictions[0].ChurnProbability, precision: 6);
    }

    [Fact]
    public async Task PredictAsync_ShouldHandleMultipleRecords()
    {
        var handler = JsonResponder(
            HttpStatusCode.OK,
            $$"""{"model_version":"1.0.0-prototype","artifact_sha256":"{{ValidArtifactSha256}}","predictions":[{"churn_probability":0.15},{"churn_probability":0.85}]}""");
        var client = CreateClient(handler);

        var response = await client.PredictAsync([
            CreateRecord(segment: "SMB", acquisitionChannel: "organic"),
            CreateRecord(segment: "mid_market", acquisitionChannel: "paid_search", planName: "Scale")
        ]);

        Assert.Equal("1.0.0-prototype", response.ModelVersion);
        Assert.Equal(ValidArtifactSha256, response.ArtifactSha256);
        Assert.Equal(2, response.Predictions.Count);
        Assert.Equal(0.15, response.Predictions[0].ChurnProbability, precision: 6);
        Assert.Equal(0.85, response.Predictions[1].ChurnProbability, precision: 6);
    }

    [Fact]
    public async Task PredictAsync_ShouldAcceptExactly1000Records()
    {
        var records = Enumerable.Range(0, 1000).Select(_ => CreateRecord()).ToList();
        var predictionsJson = string.Join(",", Enumerable.Repeat("""{"churn_probability":0.5}""", 1000));
        var handler = JsonResponder(
            HttpStatusCode.OK,
            $$"""{"model_version":"1.0.0-prototype","artifact_sha256":"{{ValidArtifactSha256}}","predictions":[{{predictionsJson}}]}""");
        var client = CreateClient(handler);

        var response = await client.PredictAsync(records);

        Assert.Equal(1, handler.CallCount);
        Assert.Equal(ValidArtifactSha256, response.ArtifactSha256);
        Assert.Equal(1000, response.Predictions.Count);
    }

    [Fact]
    public async Task PredictAsync_ShouldRejectEmptyBatch_AndBatchOver1000_WithoutCallingHttp()
    {
        var handler = JsonResponder(HttpStatusCode.OK, "{}");
        var client = CreateClient(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => client.PredictAsync([]));

        var oversized = Enumerable.Range(0, 1001).Select(_ => CreateRecord()).ToList();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.PredictAsync(oversized));

        Assert.Equal(0, handler.CallCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task PredictAsync_ShouldThrowChurnInferenceException_OnHttp4xxAnd5xx_WithoutLeakingBody(
        HttpStatusCode statusCode)
    {
        var sensitiveBody = """{"detail":"internal secret stacktrace /var/app/model.joblib"}""";
        var handler = JsonResponder(statusCode, sensitiveBody);
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<ChurnInferenceException>(() => client.PredictAsync([CreateRecord()]));

        Assert.Equal(statusCode, ex.StatusCode);
        Assert.Contains(((int)statusCode).ToString(), ex.Message);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stacktrace", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("model.joblib", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PredictAsync_ShouldPropagateCancellation_WhenCallerTokenCancelled()
    {
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var client = CreateClient(handler);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.PredictAsync([CreateRecord()], cts.Token));
    }

    [Fact]
    public async Task PredictAsync_ShouldThrowChurnInferenceException_WhenRequestTimesOut()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            throw new TaskCanceledException("Simulated HttpClient timeout"));
        var client = CreateClient(handler, timeout: TimeSpan.FromMilliseconds(50));

        var ex = await Assert.ThrowsAsync<ChurnInferenceException>(
            () => client.PredictAsync([CreateRecord()], CancellationToken.None));

        Assert.Contains("timed out", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PredictAsync_ShouldPropagateCancellation_WhenCancelledInFlight()
    {
        var requestReachedHandler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            requestReachedHandler.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var client = CreateClient(handler);

        using var cts = new CancellationTokenSource();
        var predictTask = client.PredictAsync([CreateRecord()], cts.Token);

        await requestReachedHandler.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => predictTask);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task PredictAsync_ShouldThrowChurnInferenceException_WhenRealHttpClientTimeoutElapses()
    {
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var client = CreateClient(handler, timeout: TimeSpan.FromMilliseconds(50));

        using var callerCts = new CancellationTokenSource();
        var ex = await Assert.ThrowsAsync<ChurnInferenceException>(
            () => client.PredictAsync([CreateRecord()], callerCts.Token));

        Assert.Contains("timed out", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(callerCts.IsCancellationRequested);
        Assert.Equal(1, handler.CallCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    [InlineData("{not-valid-json")]
    public async Task PredictAsync_ShouldRejectEmptyOrMalformedResponse(string rawBody)
    {
        var handler = JsonResponder(HttpStatusCode.OK, rawBody);
        var client = CreateClient(handler);

        await Assert.ThrowsAsync<ChurnInferenceException>(() => client.PredictAsync([CreateRecord()]));
    }

    [Fact]
    public async Task PredictAsync_ShouldRejectPredictionCountMismatch()
    {
        var handler = JsonResponder(
            HttpStatusCode.OK,
            $$"""{"model_version":"1.0.0-prototype","artifact_sha256":"{{ValidArtifactSha256}}","predictions":[{"churn_probability":0.2}]}""");
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<ChurnInferenceException>(
            () => client.PredictAsync([CreateRecord(), CreateRecord()]));

        Assert.Contains("mismatch", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("1.01")]
    [InlineData("\"NaN\"")]
    [InlineData("\"Infinity\"")]
    public async Task PredictAsync_ShouldRejectInvalidOrNonFiniteProbability(string probabilityLiteral)
    {
        var handler = JsonResponder(
            HttpStatusCode.OK,
            $$"""{"model_version":"1.0.0-prototype","artifact_sha256":"{{ValidArtifactSha256}}","predictions":[{"churn_probability":{{probabilityLiteral}}}]}""");
        var client = CreateClient(handler);

        await Assert.ThrowsAsync<ChurnInferenceException>(() => client.PredictAsync([CreateRecord()]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task PredictAsync_ShouldRejectEmptyModelVersion(string modelVersion)
    {
        var handler = JsonResponder(
            HttpStatusCode.OK,
            $$"""{"model_version":"{{modelVersion}}","artifact_sha256":"{{ValidArtifactSha256}}","predictions":[{"churn_probability":0.4}]}""");
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<ChurnInferenceException>(() => client.PredictAsync([CreateRecord()]));
        Assert.Contains("model_version", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PredictAsync_ShouldRejectMissingArtifactSha256()
    {
        var handler = JsonResponder(
            HttpStatusCode.OK,
            """{"model_version":"1.0.0-prototype","predictions":[{"churn_probability":0.4}]}""");
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<ChurnInferenceException>(() => client.PredictAsync([CreateRecord()]));
        Assert.Contains("artifact_sha256", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PredictAsync_ShouldRejectNullArtifactSha256()
    {
        var handler = JsonResponder(
            HttpStatusCode.OK,
            """{"model_version":"1.0.0-prototype","artifact_sha256":null,"predictions":[{"churn_probability":0.4}]}""");
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<ChurnInferenceException>(() => client.PredictAsync([CreateRecord()]));
        Assert.Contains("artifact_sha256", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdeZ")]
    public async Task PredictAsync_ShouldRejectMalformedArtifactSha256(string badDigest)
    {
        var handler = JsonResponder(
            HttpStatusCode.OK,
            $$"""{"model_version":"1.0.0-prototype","artifact_sha256":"{{badDigest}}","predictions":[{"churn_probability":0.4}]}""");
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<ChurnInferenceException>(() => client.PredictAsync([CreateRecord()]));
        Assert.Contains("artifact_sha256", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData("", 30)]
    [InlineData("/relative/path", 30)]
    [InlineData("ftp://inference.internal:8000", 30)]
    [InlineData("http://127.0.0.1:8000", 0)]
    [InlineData("http://127.0.0.1:8000", -5)]
    public void OptionsValidator_ShouldRejectInvalidConfiguration(string? baseAddress, int timeoutSeconds)
    {
        var validator = new MlInferenceOptionsValidator();
        var result = validator.Validate(
            Options.DefaultName,
            new MlInferenceOptions
            {
                BaseAddress = baseAddress ?? string.Empty,
                TimeoutSeconds = timeoutSeconds
            });

        Assert.True(result.Failed);
    }

    [Fact]
    public void DependencyInjection_ShouldResolveTypedClient_WhenConfigurationIsValid()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=test;Username=test;Password=test",
                ["Jwt:Issuer"] = "https://auth.churn-intelligence.test",
                ["Jwt:Audience"] = "churn-intelligence-api",
                ["Jwt:SigningKey"] = Convert.ToBase64String(new byte[32]),
                ["Jwt:AccessTokenMinutes"] = "15",
                ["MlInference:BaseAddress"] = "http://127.0.0.1:8000",
                ["MlInference:TimeoutSeconds"] = "15"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddInfrastructure(config);

        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IChurnInferenceClient>();
        Assert.IsType<ChurnInferenceHttpClient>(client);
    }
}
