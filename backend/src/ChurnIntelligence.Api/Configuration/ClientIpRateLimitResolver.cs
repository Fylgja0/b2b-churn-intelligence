using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace ChurnIntelligence.Api.Configuration;

public static class ClientIpRateLimitResolver
{
    public static string ResolvePartitionKey(
        HttpContext httpContext,
        ReverseProxyOptions options)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(options);

        if (TryResolveTrustedBffClientIp(httpContext, options, out var bffClientIp))
        {
            return bffClientIp;
        }

        return httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    private static bool TryResolveTrustedBffClientIp(
        HttpContext httpContext,
        ReverseProxyOptions options,
        out string clientIp)
    {
        clientIp = string.Empty;

        if (string.IsNullOrWhiteSpace(options.TrustedBffSharedSecret) ||
            string.IsNullOrWhiteSpace(options.TrustedBffSecretHeader) ||
            string.IsNullOrWhiteSpace(options.TrustedBffClientIpHeader))
        {
            return false;
        }

        if (!httpContext.Request.Headers.TryGetValue(options.TrustedBffSecretHeader, out var providedSecretValues) ||
            providedSecretValues.Count != 1)
        {
            return false;
        }

        var providedSecret = providedSecretValues[0];
        if (string.IsNullOrEmpty(providedSecret))
        {
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(options.TrustedBffSharedSecret);
        var providedBytes = Encoding.UTF8.GetBytes(providedSecret);
        if (expectedBytes.Length != providedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes))
        {
            return false;
        }

        if (!httpContext.Request.Headers.TryGetValue(options.TrustedBffClientIpHeader, out var ipHeaderValues) ||
            ipHeaderValues.Count != 1)
        {
            return false;
        }

        var rawIp = ipHeaderValues[0]?.Trim();
        if (string.IsNullOrWhiteSpace(rawIp) || !IPAddress.TryParse(rawIp, out var parsedIp))
        {
            return false;
        }

        clientIp = parsedIp.ToString();
        return true;
    }
}
