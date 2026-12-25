namespace ChurnIntelligence.Infrastructure.Authentication;

public sealed class AuthSecurityOptions
{
    public const string SectionName = "AuthSecurity";

    /// <summary>
    /// Controls whether anonymous users can self-register via POST /api/auth/register.
    /// When null (not explicitly configured), defaults to false in Production (fail-closed)
    /// and true in non-Production environments (Development/Test).
    /// </summary>
    public bool? AllowPublicRegistration { get; set; }

    /// <summary>
    /// Enables fixed-window rate limiting on authentication endpoints (/api/auth/login, /api/auth/register).
    /// </summary>
    public bool EnableRateLimiting { get; set; } = true;

    /// <summary>
    /// Maximum authentication requests permitted per client IP within WindowSeconds.
    /// </summary>
    public int PermitLimit { get; set; } = 60;

    /// <summary>
    /// Fixed window duration in seconds for authentication rate limiting.
    /// </summary>
    public int WindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum session refresh/activity/logout requests permitted per client IP within RefreshWindowSeconds.
    /// </summary>
    public int RefreshPermitLimit { get; set; } = 60;

    /// <summary>
    /// Fixed window duration in seconds for the auth-refresh rate limiting policy.
    /// </summary>
    public int RefreshWindowSeconds { get; set; } = 60;

    public bool IsPublicRegistrationAllowed(bool isProduction) =>
        AllowPublicRegistration ?? !isProduction;
}
