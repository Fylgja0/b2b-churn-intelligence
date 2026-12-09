using System.Net;
using ChurnIntelligence.Infrastructure.MlInference;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure.Health;

public sealed class MlInferenceReadinessHealthCheck(
    IHttpClientFactory httpClientFactory,
    IOptions<MlInferenceOptions> optionsAccessor) : IHealthCheck
{
    public const string HttpClientName = "MlInferenceHealth";
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(3);
    private const string HealthEndpoint = "/health";

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        Uri healthUri;
        try
        {
            var baseAddress = optionsAccessor.Value.BaseAddress;
            if (string.IsNullOrWhiteSpace(baseAddress)
                || !Uri.TryCreate(baseAddress, UriKind.Absolute, out var baseUri)
                || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
            {
                return HealthCheckResult.Unhealthy("ML inference service unavailable.");
            }

            healthUri = new Uri(baseUri, HealthEndpoint);
        }
        catch (Exception)
        {
            return HealthCheckResult.Unhealthy("ML inference service unavailable.");
        }

        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linkedCts.CancelAfter(CheckTimeout);

            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(healthUri, linkedCts.Token);

            return response.StatusCode == HttpStatusCode.OK
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("ML inference service unavailable.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return HealthCheckResult.Unhealthy("ML inference service unavailable.");
        }
    }
}
