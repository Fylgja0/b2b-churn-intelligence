using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure.Authentication;

public sealed class DataProtectionOptionsValidator : IValidateOptions<DataProtectionOptions>
{
    public ValidateOptionsResult Validate(string? name, DataProtectionOptions options)
    {
        var errors = new List<string>();

        if (!string.IsNullOrWhiteSpace(options.CertificateBase64))
        {
            if (!TryLoadCertificate(options.CertificateBase64, options.CertificatePassword))
            {
                errors.Add("DataProtection:CertificateBase64 must be a valid Base64-encoded PKCS#12 (.pfx) certificate matching DataProtection:CertificatePassword.");
            }
        }

        if (!string.IsNullOrWhiteSpace(options.PreviousCertificateBase64))
        {
            if (string.IsNullOrWhiteSpace(options.CertificateBase64))
            {
                errors.Add("DataProtection:CertificateBase64 must be set when DataProtection:PreviousCertificateBase64 is configured.");
            }
            else if (!TryLoadCertificate(options.PreviousCertificateBase64, options.PreviousCertificatePassword))
            {
                errors.Add("DataProtection:PreviousCertificateBase64 must be a valid Base64-encoded PKCS#12 (.pfx) certificate matching DataProtection:PreviousCertificatePassword.");
            }
        }

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }

    internal static X509Certificate2 LoadPkcs12FromBase64(string base64, string? password)
    {
        var rawBytes = Convert.FromBase64String(base64.Trim());
        return X509CertificateLoader.LoadPkcs12(
            rawBytes,
            password,
            X509KeyStorageFlags.EphemeralKeySet);
    }

    private static bool TryLoadCertificate(string base64, string? password)
    {
        try
        {
            using var cert = LoadPkcs12FromBase64(base64, password);
            return cert.HasPrivateKey;
        }
        catch
        {
            return false;
        }
    }
}
