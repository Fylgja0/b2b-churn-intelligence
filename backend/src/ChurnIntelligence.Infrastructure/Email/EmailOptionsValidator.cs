using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure.Email;

public sealed class EmailOptionsValidator : IValidateOptions<EmailOptions>
{
    public ValidateOptionsResult Validate(string? name, EmailOptions options)
    {
        var errors = new List<string>();

        if (options.TimeoutSeconds is < 1 or > 60)
        {
            errors.Add("Email:TimeoutSeconds must be between 1 and 60.");
        }

        if (!Uri.TryCreate(options.ResendBaseAddress, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
        {
            errors.Add("Email:ResendBaseAddress must be a valid absolute http/https URI.");
        }

        if (options.Enabled)
        {
            if (string.IsNullOrWhiteSpace(options.ResendApiKey))
            {
                errors.Add("Email:ResendApiKey is required when Email:Enabled is true.");
            }

            if (string.IsNullOrWhiteSpace(options.FromAddress) || !IsValidEmail(options.FromAddress))
            {
                errors.Add("Email:FromAddress must be a valid email address when Email:Enabled is true.");
            }

            if (baseUri is not null && baseUri.Scheme != Uri.UriSchemeHttps)
            {
                errors.Add("Email:ResendBaseAddress must use HTTPS when Email:Enabled is true.");
            }
        }

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }

    private static bool IsValidEmail(string address)
    {
        try
        {
            var parsed = new MailAddress(address.Trim());
            return string.Equals(parsed.Address, address.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
