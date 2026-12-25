namespace ChurnIntelligence.Application.Abstractions.Authentication;

public sealed record CreatedSessionResult(
    Guid SessionId,
    string RefreshToken,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActivityAt,
    DateTimeOffset IdleExpiresAt,
    DateTimeOffset AbsoluteExpiresAt);

public enum SessionRefreshFailureReason
{
    None = 0,
    InvalidToken = 1,
    SessionRevoked = 2,
    IdleExpired = 3,
    AbsoluteExpired = 4,
    TokenReuseDetected = 5,
    ConcurrentRotationConflict = 6
}

public sealed record SessionRefreshResult(
    bool Succeeded,
    SessionRefreshFailureReason FailureReason,
    Guid? SessionId,
    Guid? UserId,
    string? RefreshToken,
    DateTimeOffset? LastActivityAt,
    DateTimeOffset? IdleExpiresAt,
    DateTimeOffset? AbsoluteExpiresAt);

public sealed record SessionActivityTouchResult(
    bool Succeeded,
    DateTimeOffset? LastActivityAt,
    DateTimeOffset? IdleExpiresAt,
    DateTimeOffset? AbsoluteExpiresAt);

public interface ISessionService
{
    Task<CreatedSessionResult> CreateSessionAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    Task<SessionRefreshResult> RefreshSessionAsync(
        string refreshToken,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default);

    Task<bool> ValidateActiveSessionAsync(
        Guid sessionId,
        Guid userId,
        CancellationToken cancellationToken = default);

    Task<SessionActivityTouchResult> TouchActivityAsync(
        Guid sessionId,
        Guid userId,
        CancellationToken cancellationToken = default);

    Task RevokeByRefreshTokenAsync(
        string refreshToken,
        string reason,
        CancellationToken cancellationToken = default);

    Task RevokeSessionAsync(
        Guid sessionId,
        Guid userId,
        string reason,
        CancellationToken cancellationToken = default);

    Task<int> RevokeAllUserSessionsAsync(
        Guid userId,
        string reason,
        CancellationToken cancellationToken = default);
}
