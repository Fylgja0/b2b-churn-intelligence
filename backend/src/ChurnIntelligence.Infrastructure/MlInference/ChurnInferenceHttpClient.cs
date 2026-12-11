using System.Net.Http.Json;
using System.Text.Json;
using ChurnIntelligence.Application.Abstractions.MlInference;
using ChurnIntelligence.Domain.Modeling;

namespace ChurnIntelligence.Infrastructure.MlInference;

public sealed class ChurnInferenceHttpClient(HttpClient httpClient) : IChurnInferenceClient
{
    public const int MaxBatchSize = 1000;
    private const string PredictEndpoint = "/v1/predict";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = false
    };

    public async Task<ChurnInferenceResponse> PredictAsync(
        IReadOnlyList<ChurnInferenceRecord> records,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);

        if (records.Count == 0)
        {
            throw new ArgumentException("Inference batch must contain at least 1 record.", nameof(records));
        }

        if (records.Count > MaxBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(records),
                records.Count,
                $"Inference batch size cannot exceed {MaxBatchSize} records.");
        }

        var requestPayload = new ChurnInferenceRequest(records);

        HttpResponseMessage response;
        try
        {
            using var content = JsonContent.Create(requestPayload, options: SerializerOptions);
            response = await httpClient.PostAsync(PredictEndpoint, content, cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ChurnInferenceException("ML inference request timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new ChurnInferenceException("ML inference request failed due to a transport error.", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new ChurnInferenceException(
                    $"ML inference service returned HTTP {(int)response.StatusCode}.",
                    response.StatusCode);
            }

            ChurnInferenceResponse? payload;
            try
            {
                payload = await response.Content.ReadFromJsonAsync<ChurnInferenceResponse>(
                    SerializerOptions,
                    cancellationToken);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ChurnInferenceException("ML inference response reading timed out.", ex);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                throw new ChurnInferenceException("ML inference service returned an invalid JSON payload.", ex);
            }

            if (payload is null)
            {
                throw new ChurnInferenceException("ML inference service returned an empty response.");
            }

            ValidateResponse(payload, records.Count);
            return payload;
        }
    }

    private static void ValidateResponse(ChurnInferenceResponse response, int expectedCount)
    {
        if (string.IsNullOrWhiteSpace(response.ModelVersion))
        {
            throw new ChurnInferenceException("ML inference response is missing a valid model_version.");
        }

        if (!ArtifactSha256Validator.IsValid(response.ArtifactSha256))
        {
            throw new ChurnInferenceException("ML inference response is missing a valid artifact_sha256.");
        }

        if (response.Predictions is null)
        {
            throw new ChurnInferenceException("ML inference response is missing predictions.");
        }

        if (response.Predictions.Count != expectedCount)
        {
            throw new ChurnInferenceException(
                $"ML inference prediction count mismatch: expected {expectedCount}, received {response.Predictions.Count}.");
        }

        foreach (var prediction in response.Predictions)
        {
            if (prediction is null)
            {
                throw new ChurnInferenceException("ML inference response contains a null prediction item.");
            }

            var prob = prediction.ChurnProbability;
            if (double.IsNaN(prob) || double.IsInfinity(prob) || prob < 0.0 || prob > 1.0)
            {
                throw new ChurnInferenceException(
                    "ML inference response contains an invalid churn_probability value.");
            }
        }
    }
}
