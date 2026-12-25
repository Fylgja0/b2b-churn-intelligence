namespace ChurnIntelligence.Domain.Entities;

public sealed class UserSession
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public string RefreshTokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastActivityAt { get; set; }

    public DateTimeOffset AbsoluteExpiresAt { get; set; }

    public DateTimeOffset? RotatedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public string? RevocationReason { get; set; }

    public long ConcurrencyVersion { get; set; }

    public ICollection<UserSessionRefreshToken> RefreshTokens { get; set; } = [];
}

public static class SessionRevocationReasons
{
    public const string Logout = "logout";
    public const string LogoutAll = "logout_all";
    public const string IdleExpired = "idle_expired";
    public const string AbsoluteExpired = "absolute_expired";
    public const string TokenReuseDetected = "token_reuse_detected";
    public const string PasswordReset = "password_reset";
}
