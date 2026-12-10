using System.Net;
using System.Text.Json.Serialization;

namespace ChurnIntelligence.Application.Abstractions.MlInference;

public sealed record ChurnInferenceRecord(
    [property: JsonPropertyName("segment")] string Segment,
    [property: JsonPropertyName("acquisition_channel")] string AcquisitionChannel,
    [property: JsonPropertyName("account_age_days_at_t0")] int AccountAgeDaysAtT0,
    [property: JsonPropertyName("subscription_tenure_days_at_t0")] int SubscriptionTenureDaysAtT0,
    [property: JsonPropertyName("subscription_start_month")] int SubscriptionStartMonth,
    [property: JsonPropertyName("plan_name")] string PlanName);

public sealed record ChurnInferenceRequest(
    [property: JsonPropertyName("records")] IReadOnlyList<ChurnInferenceRecord> Records);

public sealed record ChurnInferencePrediction(
    [property: JsonPropertyName("churn_probability")] double ChurnProbability);

public sealed record ChurnInferenceResponse(
    [property: JsonPropertyName("model_version")] string ModelVersion,
    [property: JsonPropertyName("artifact_sha256")] string ArtifactSha256,
    [property: JsonPropertyName("predictions")] IReadOnlyList<ChurnInferencePrediction> Predictions);

public sealed class ChurnInferenceException : Exception
{
    public ChurnInferenceException(string message, HttpStatusCode? statusCode = null)
        : base(message)
    {
        StatusCode = statusCode;
    }

    public ChurnInferenceException(string message, Exception innerException, HttpStatusCode? statusCode = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }

    public HttpStatusCode? StatusCode { get; }
}

public interface IChurnInferenceClient
{
    Task<ChurnInferenceResponse> PredictAsync(
        IReadOnlyList<ChurnInferenceRecord> records,
        CancellationToken cancellationToken = default);
}
