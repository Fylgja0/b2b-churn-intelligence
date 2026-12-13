using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure.PredictionRuns;

public sealed class PredictionRunOptionsValidator : IValidateOptions<PredictionRunOptions>
{
    public ValidateOptionsResult Validate(string? name, PredictionRunOptions options)
    {
        return options is null
            ? ValidateOptionsResult.Fail("PredictionRuns options cannot be null.")
            : ValidateOptionsResult.Success;
    }
}
