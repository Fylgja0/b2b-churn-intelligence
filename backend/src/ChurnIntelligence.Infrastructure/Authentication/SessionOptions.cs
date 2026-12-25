using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure.Authentication;

public sealed class SessionOptions
{
    public const string SectionName = "Session";

    /// <summary>
    /// Maximum idle inactivity duration before automatic session expiration (default: 120 minutes / 2 hours).
    /// </summary>
    public int IdleTimeoutMinutes { get; set; } = 120;

    /// <summary>
    /// Absolute maximum session lifetime from initial sign-in, never extended by activity (default: 720 minutes / 12 hours).
    /// </summary>
    public int AbsoluteLifetimeMinutes { get; set; } = 720;

    /// <summary>
    /// Number of cryptographically random bytes generated for opaque refresh tokens (default: 32 bytes / 256 bits).
    /// </summary>
    public int RefreshTokenBytes { get; set; } = 32;

    /// <summary>
    /// Tight window (seconds) in which an identical idempotency key for the same rotation operation
    /// may safely receive the already-rotated successor token (default: 15s, max: 60s).
    /// Never acts as a general reuse grace period: missing or mismatched idempotency keys always trigger reuse detection.
    /// </summary>
    public int RotationIdempotencyWindowSeconds { get; set; } = 15;

    /// <summary>
    /// Transition compatibility flag for rolling deploys: when true, legacy short-lived JWTs that do not
    /// contain a 'sid' claim are still accepted until they expire (max 15m). Tokens WITH a 'sid' claim are
    /// always strictly validated against user_sessions. Set to false once rollout is complete.
    /// </summary>
    public bool AllowLegacyTokensWithoutSid { get; set; } = true;
}

public sealed class SessionOptionsValidator : IValidateOptions<SessionOptions>
{
    public ValidateOptionsResult Validate(string? name, SessionOptions options)
    {
        if (options.IdleTimeoutMinutes <= 0)
        {
            return ValidateOptionsResult.Fail("Session:IdleTimeoutMinutes must be greater than 0.");
        }

        if (options.AbsoluteLifetimeMinutes <= 0)
        {
            return ValidateOptionsResult.Fail("Session:AbsoluteLifetimeMinutes must be greater than 0.");
        }

        if (options.AbsoluteLifetimeMinutes < options.IdleTimeoutMinutes)
        {
            return ValidateOptionsResult.Fail(
                "Session:AbsoluteLifetimeMinutes must be greater than or equal to Session:IdleTimeoutMinutes.");
        }

        if (options.RefreshTokenBytes < 32)
        {
            return ValidateOptionsResult.Fail("Session:RefreshTokenBytes must be at least 32 bytes (256 bits).");
        }

        if (options.RotationIdempotencyWindowSeconds is < 1 or > 60)
        {
            return ValidateOptionsResult.Fail(
                "Session:RotationIdempotencyWindowSeconds must be between 1 and 60 seconds.");
        }

        return ValidateOptionsResult.Success;
    }
}
