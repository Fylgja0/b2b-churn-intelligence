using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure.Authentication;

public sealed class JwtOptionsValidator : IValidateOptions<JwtOptions>
{
    public ValidateOptionsResult Validate(string? name, JwtOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.Issuer))
        {
            failures.Add("Jwt:Issuer is required.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience))
        {
            failures.Add("Jwt:Audience is required.");
        }

        if (string.IsNullOrWhiteSpace(options.SigningKey))
        {
            failures.Add("Jwt:SigningKey is required.");
        }
        else
        {
            try
            {
                var keyBytes = Convert.FromBase64String(options.SigningKey);
                if (keyBytes.Length < 32)
                {
                    failures.Add("Jwt:SigningKey must decode to at least 32 bytes for HS256.");
                }
            }
            catch (FormatException)
            {
                failures.Add("Jwt:SigningKey must be a valid Base64 string.");
            }
        }

        if (options.AccessTokenMinutes <= 0)
        {
            failures.Add("Jwt:AccessTokenMinutes must be greater than zero.");
        }

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }
}
