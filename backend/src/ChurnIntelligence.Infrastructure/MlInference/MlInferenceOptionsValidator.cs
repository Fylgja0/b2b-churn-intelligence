using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure.MlInference;

public sealed class MlInferenceOptionsValidator : IValidateOptions<MlInferenceOptions>
{
    public ValidateOptionsResult Validate(string? name, MlInferenceOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.BaseAddress))
        {
            failures.Add("MlInference:BaseAddress is required.");
        }
        else if (!Uri.TryCreate(options.BaseAddress, UriKind.Absolute, out var uri)
                 || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            failures.Add("MlInference:BaseAddress must be an absolute HTTP or HTTPS URI.");
        }

        if (options.TimeoutSeconds <= 0)
        {
            failures.Add("MlInference:TimeoutSeconds must be greater than zero.");
        }

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }
}
