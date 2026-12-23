using ChurnIntelligence.Infrastructure.Email;
using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure.Authentication;

public sealed class PasswordResetOptionsValidator(
    IOptions<EmailOptions> emailOptions) : IValidateOptions<PasswordResetOptions>
{
    public ValidateOptionsResult Validate(string? name, PasswordResetOptions options)
    {
        var errors = new List<string>();

        if (options.TokenLifespanMinutes is < 5 or > 1440)
        {
            errors.Add("PasswordReset:TokenLifespanMinutes must be between 5 and 1440.");
        }

        if (string.IsNullOrWhiteSpace(options.ResetPath) || !options.ResetPath.StartsWith('/'))
        {
            errors.Add("PasswordReset:ResetPath must start with '/'.");
        }

        var emailEnabled = emailOptions.Value.Enabled;
        if (!string.IsNullOrWhiteSpace(options.FrontendBaseUrl))
        {
            if (!Uri.TryCreate(options.FrontendBaseUrl.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
                !string.IsNullOrEmpty(uri.Query) ||
                !string.IsNullOrEmpty(uri.Fragment))
            {
                errors.Add("PasswordReset:FrontendBaseUrl must be a valid absolute http/https base URL without query or fragment.");
            }
        }
        else if (emailEnabled)
        {
            errors.Add("PasswordReset:FrontendBaseUrl is required when Email:Enabled is true.");
        }

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }
}
