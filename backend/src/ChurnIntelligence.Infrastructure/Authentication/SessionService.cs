using System.Data;
using System.Security.Cryptography;
using System.Text;
using ChurnIntelligence.Application.Abstractions.Authentication;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure.Authentication;

public sealed class SessionService(
    AppDbContext dbContext,
    IOptions<SessionOptions> sessionOptions,
    IDataProtectionProvider dataProtectionProvider,
    TimeProvider timeProvider,
    ILogger<SessionService> logger) : ISessionService
{
    private const string RotationProtectorPurpose = "ChurnIntelligence.SessionRotation.v1";

    private readonly SessionOptions _options = sessionOptions.Value;
    private readonly IDataProtector _rotationProtector =
        dataProtectionProvider.CreateProtector(RotationProtectorPurpose);

    public async Task<CreatedSessionResult> CreateSessionAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("UserId cannot be Guid.Empty.", nameof(userId));
        }

        var now = timeProvider.GetUtcNow();
        var idleTimeout = TimeSpan.FromMinutes(_options.IdleTimeoutMinutes);
        var absoluteExpiresAt = now.AddMinutes(_options.AbsoluteLifetimeMinutes);

        var rawToken = GenerateOpaqueRefreshToken(_options.RefreshTokenBytes);
        var tokenHash = ComputeSha256Hex(rawToken);
        var sessionId = Guid.CreateVersion7();

        var session = new UserSession
        {
            Id = sessionId,
            UserId = userId,
            RefreshTokenHash = tokenHash,
            CreatedAt = now,
            LastActivityAt = now,
            AbsoluteExpiresAt = absoluteExpiresAt,
            ConcurrencyVersion = 0
        };

        var tokenRecord = new UserSessionRefreshToken
        {
            Id = Guid.CreateVersion7(),
            SessionId = sessionId,
            TokenHash = tokenHash,
            CreatedAt = now,
            UsedAt = null
        };

        dbContext.UserSessions.Add(session);
        dbContext.UserSessionRefreshTokens.Add(tokenRecord);
        await dbContext.SaveChangesAsync(cancellationToken);

        return new CreatedSessionResult(
            SessionId: sessionId,
            RefreshToken: rawToken,
            CreatedAt: now,
            LastActivityAt: now,
            IdleExpiresAt: ComputeEffectiveIdleExpiry(now, idleTimeout, absoluteExpiresAt),
            AbsoluteExpiresAt: absoluteExpiresAt);
    }

    public async Task<SessionRefreshResult> RefreshSessionAsync(
        string refreshToken,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return Failed(SessionRefreshFailureReason.InvalidToken);
        }

        var trimmedToken = refreshToken.Trim();
        var incomingHash = ComputeSha256Hex(trimmedToken);
        var normalizedIdempotencyKey = NormalizeIdempotencyKey(idempotencyKey);
        var incomingIdempotencyKeyHash = normalizedIdempotencyKey is not null
            ? ComputeSha256Hex(normalizedIdempotencyKey)
            : null;
        var now = timeProvider.GetUtcNow();
        var idleTimeout = TimeSpan.FromMinutes(_options.IdleTimeoutMinutes);

        var useTransaction = dbContext.Database.IsRelational();
        await using var transaction = useTransaction
            ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;

        // First locate the session ID without tracking so we can acquire a PostgreSQL FOR UPDATE row lock
        // on user_sessions BEFORE reading the mutable token/session state.
        var tokenLookup = await dbContext.UserSessionRefreshTokens
            .AsNoTracking()
            .Where(t => t.TokenHash == incomingHash)
            .Select(t => new { t.Id, t.SessionId })
            .SingleOrDefaultAsync(cancellationToken);

        if (tokenLookup is null)
        {
            return Failed(SessionRefreshFailureReason.InvalidToken);
        }

        if (useTransaction)
        {
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM user_sessions WHERE id = {tokenLookup.SessionId} FOR UPDATE",
                cancellationToken);
        }

        var tokenRecord = await dbContext.UserSessionRefreshTokens
            .Include(t => t.Session)
            .SingleOrDefaultAsync(t => t.Id == tokenLookup.Id, cancellationToken);

        if (tokenRecord?.Session is null)
        {
            return Failed(SessionRefreshFailureReason.InvalidToken);
        }

        var session = tokenRecord.Session;

        // Token was already rotated/consumed. Distinguish bounded idempotent replay of the exact same
        // legitimate rotation operation from independent reuse of a stale token.
        if (tokenRecord.UsedAt is not null || !string.Equals(session.RefreshTokenHash, incomingHash, StringComparison.Ordinal))
        {
            if (IsEligibleIdempotentReplay(tokenRecord, session, incomingIdempotencyKeyHash, now, idleTimeout))
            {
                if (TryUnprotectSuccessorToken(tokenRecord.ProtectedSuccessorToken!, out var successorToken))
                {
                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(cancellationToken);
                    }

                    return new SessionRefreshResult(
                        Succeeded: true,
                        FailureReason: SessionRefreshFailureReason.None,
                        SessionId: session.Id,
                        UserId: session.UserId,
                        RefreshToken: successorToken,
                        LastActivityAt: session.LastActivityAt,
                        IdleExpiresAt: ComputeEffectiveIdleExpiry(
                            session.LastActivityAt,
                            idleTimeout,
                            session.AbsoluteExpiresAt),
                        AbsoluteExpiresAt: session.AbsoluteExpiresAt);
                }
            }

            if (session.RevokedAt is null)
            {
                session.RevokedAt = now;
                session.RevocationReason = SessionRevocationReasons.TokenReuseDetected;
                session.ConcurrencyVersion++;
                tokenRecord.ProtectedSuccessorToken = null;
                try
                {
                    await dbContext.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    await RevokeSessionInternalAsync(session.Id, now, SessionRevocationReasons.TokenReuseDetected, cancellationToken);
                }
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            logger.LogWarning(
                "Refresh token reuse detected for session {SessionId} (user {UserId}); session revoked.",
                session.Id,
                session.UserId);

            return Failed(SessionRefreshFailureReason.TokenReuseDetected);
        }

        if (session.RevokedAt is not null)
        {
            return Failed(SessionRefreshFailureReason.SessionRevoked);
        }

        if (now >= session.AbsoluteExpiresAt)
        {
            session.RevokedAt = now;
            session.RevocationReason = SessionRevocationReasons.AbsoluteExpired;
            session.ConcurrencyVersion++;
            await SaveIgnoringConcurrencyAsync(cancellationToken);

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return Failed(SessionRefreshFailureReason.AbsoluteExpired);
        }

        if (now - session.LastActivityAt >= idleTimeout)
        {
            session.RevokedAt = now;
            session.RevocationReason = SessionRevocationReasons.IdleExpired;
            session.ConcurrencyVersion++;
            await SaveIgnoringConcurrencyAsync(cancellationToken);

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return Failed(SessionRefreshFailureReason.IdleExpired);
        }

        // Rotate refresh token atomically. AbsoluteExpiresAt is NEVER extended.
        // Scrub any previously stored protected_successor_token values for this session inside the same transaction
        // while preserving token_hash and used_at for full-chain reuse detection.
        var previousProtectedTokens = await dbContext.UserSessionRefreshTokens
            .Where(t => t.SessionId == session.Id
                && t.Id != tokenRecord.Id
                && t.ProtectedSuccessorToken != null)
            .ToListAsync(cancellationToken);

        foreach (var prior in previousProtectedTokens)
        {
            prior.ProtectedSuccessorToken = null;
        }

        var nextRawToken = GenerateOpaqueRefreshToken(_options.RefreshTokenBytes);
        var nextHash = ComputeSha256Hex(nextRawToken);

        tokenRecord.UsedAt = now;
        if (incomingIdempotencyKeyHash is not null)
        {
            tokenRecord.RotationIdempotencyKeyHash = incomingIdempotencyKeyHash;
            tokenRecord.ProtectedSuccessorToken = _rotationProtector.Protect(nextRawToken);
            tokenRecord.IdempotencyExpiresAt = now.AddSeconds(_options.RotationIdempotencyWindowSeconds);
        }
        else
        {
            tokenRecord.ProtectedSuccessorToken = null;
        }

        session.RefreshTokenHash = nextHash;
        session.RotatedAt = now;
        session.LastActivityAt = now;
        session.ConcurrencyVersion++;

        dbContext.UserSessionRefreshTokens.Add(new UserSessionRefreshToken
        {
            Id = Guid.CreateVersion7(),
            SessionId = session.Id,
            TokenHash = nextHash,
            CreatedAt = now,
            UsedAt = null
        });

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
            }

            logger.LogInformation(
                "Concurrent refresh token rotation conflict detected for session {SessionId}.",
                session.Id);

            return Failed(SessionRefreshFailureReason.ConcurrentRotationConflict);
        }

        return new SessionRefreshResult(
            Succeeded: true,
            FailureReason: SessionRefreshFailureReason.None,
            SessionId: session.Id,
            UserId: session.UserId,
            RefreshToken: nextRawToken,
            LastActivityAt: now,
            IdleExpiresAt: ComputeEffectiveIdleExpiry(now, idleTimeout, session.AbsoluteExpiresAt),
            AbsoluteExpiresAt: session.AbsoluteExpiresAt);
    }

    public async Task<bool> ValidateActiveSessionAsync(
        Guid sessionId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (sessionId == Guid.Empty || userId == Guid.Empty)
        {
            return false;
        }

        var now = timeProvider.GetUtcNow();
        var idleTimeout = TimeSpan.FromMinutes(_options.IdleTimeoutMinutes);

        var session = await dbContext.UserSessions
            .AsNoTracking()
            .Where(s => s.Id == sessionId && s.UserId == userId)
            .Select(s => new
            {
                s.RevokedAt,
                s.LastActivityAt,
                s.AbsoluteExpiresAt
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (session is null || session.RevokedAt is not null)
        {
            return false;
        }

        if (now >= session.AbsoluteExpiresAt)
        {
            return false;
        }

        if (now - session.LastActivityAt >= idleTimeout)
        {
            return false;
        }

        return true;
    }

    public async Task<SessionActivityTouchResult> TouchActivityAsync(
        Guid sessionId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (sessionId == Guid.Empty || userId == Guid.Empty)
        {
            return new SessionActivityTouchResult(false, null, null, null);
        }

        var now = timeProvider.GetUtcNow();
        var idleTimeout = TimeSpan.FromMinutes(_options.IdleTimeoutMinutes);

        var session = await dbContext.UserSessions
            .SingleOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, cancellationToken);

        if (session is null || session.RevokedAt is not null)
        {
            return new SessionActivityTouchResult(false, null, null, null);
        }

        if (now >= session.AbsoluteExpiresAt)
        {
            session.RevokedAt = now;
            session.RevocationReason = SessionRevocationReasons.AbsoluteExpired;
            session.ConcurrencyVersion++;
            await SaveIgnoringConcurrencyAsync(cancellationToken);
            return new SessionActivityTouchResult(false, null, null, null);
        }

        if (now - session.LastActivityAt >= idleTimeout)
        {
            session.RevokedAt = now;
            session.RevocationReason = SessionRevocationReasons.IdleExpired;
            session.ConcurrencyVersion++;
            await SaveIgnoringConcurrencyAsync(cancellationToken);
            return new SessionActivityTouchResult(false, null, null, null);
        }

        // Update LastActivityAt without ever extending AbsoluteExpiresAt.
        if (now > session.LastActivityAt)
        {
            session.LastActivityAt = now;
            session.ConcurrencyVersion++;
            await SaveIgnoringConcurrencyAsync(cancellationToken);
        }

        return new SessionActivityTouchResult(
            Succeeded: true,
            LastActivityAt: session.LastActivityAt,
            IdleExpiresAt: ComputeEffectiveIdleExpiry(session.LastActivityAt, idleTimeout, session.AbsoluteExpiresAt),
            AbsoluteExpiresAt: session.AbsoluteExpiresAt);
    }

    public async Task RevokeByRefreshTokenAsync(
        string refreshToken,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        var hash = ComputeSha256Hex(refreshToken.Trim());
        var useTransaction = dbContext.Database.IsRelational();
        await using var transaction = useTransaction
            ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;

        var tokenRecord = await dbContext.UserSessionRefreshTokens
            .Include(t => t.Session)
            .SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);

        if (tokenRecord?.Session is null)
        {
            return;
        }

        var session = tokenRecord.Session;
        if (session.RevokedAt is null)
        {
            session.RevokedAt = timeProvider.GetUtcNow();
            session.RevocationReason = reason;
            session.ConcurrencyVersion++;
        }

        await ScrubProtectedSuccessorTokensAsync([session.Id], cancellationToken);
        await SaveIgnoringConcurrencyAsync(cancellationToken);

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    public async Task RevokeSessionAsync(
        Guid sessionId,
        Guid userId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (sessionId == Guid.Empty || userId == Guid.Empty)
        {
            return;
        }

        var useTransaction = dbContext.Database.IsRelational();
        await using var transaction = useTransaction
            ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;

        var session = await dbContext.UserSessions
            .SingleOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, cancellationToken);

        if (session is null)
        {
            return;
        }

        if (session.RevokedAt is null)
        {
            session.RevokedAt = timeProvider.GetUtcNow();
            session.RevocationReason = reason;
            session.ConcurrencyVersion++;
        }

        await ScrubProtectedSuccessorTokensAsync([session.Id], cancellationToken);
        await SaveIgnoringConcurrencyAsync(cancellationToken);

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    public async Task<int> RevokeAllUserSessionsAsync(
        Guid userId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
        {
            return 0;
        }

        var now = timeProvider.GetUtcNow();
        var useTransaction = dbContext.Database.IsRelational();
        await using var transaction = useTransaction
            ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;

        var activeSessions = await dbContext.UserSessions
            .Where(s => s.UserId == userId && s.RevokedAt == null)
            .ToListAsync(cancellationToken);

        if (activeSessions.Count == 0)
        {
            return 0;
        }

        var sessionIds = new List<Guid>(activeSessions.Count);
        foreach (var session in activeSessions)
        {
            session.RevokedAt = now;
            session.RevocationReason = reason;
            session.ConcurrencyVersion++;
            sessionIds.Add(session.Id);
        }

        await ScrubProtectedSuccessorTokensAsync(sessionIds, cancellationToken);
        await SaveIgnoringConcurrencyAsync(cancellationToken);

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return activeSessions.Count;
    }

    private async Task ScrubProtectedSuccessorTokensAsync(
        IReadOnlyCollection<Guid> sessionIds,
        CancellationToken cancellationToken)
    {
        if (sessionIds.Count == 0)
        {
            return;
        }

        var tokensWithProtectedSuccessor = await dbContext.UserSessionRefreshTokens
            .Where(t => sessionIds.Contains(t.SessionId) && t.ProtectedSuccessorToken != null)
            .ToListAsync(cancellationToken);

        foreach (var token in tokensWithProtectedSuccessor)
        {
            token.ProtectedSuccessorToken = null;
        }
    }

    internal static string ComputeSha256Hex(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    private static string GenerateOpaqueRefreshToken(int byteCount)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return WebEncoders.Base64UrlEncode(bytes);
    }

    private static DateTimeOffset ComputeEffectiveIdleExpiry(
        DateTimeOffset lastActivityAt,
        TimeSpan idleTimeout,
        DateTimeOffset absoluteExpiresAt)
    {
        var idleExpiry = lastActivityAt.Add(idleTimeout);
        return idleExpiry <= absoluteExpiresAt ? idleExpiry : absoluteExpiresAt;
    }

    private static SessionRefreshResult Failed(SessionRefreshFailureReason reason) =>
        new(
            Succeeded: false,
            FailureReason: reason,
            SessionId: null,
            UserId: null,
            RefreshToken: null,
            LastActivityAt: null,
            IdleExpiresAt: null,
            AbsoluteExpiresAt: null);

    private async Task RevokeSessionInternalAsync(
        Guid sessionId,
        DateTimeOffset now,
        string reason,
        CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        var reloaded = await dbContext.UserSessions
            .SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
        if (reloaded is not null && reloaded.RevokedAt is null)
        {
            reloaded.RevokedAt = now;
            reloaded.RevocationReason = reason;
            reloaded.ConcurrencyVersion++;
            await SaveIgnoringConcurrencyAsync(cancellationToken);
        }
    }

    private static string? NormalizeIdempotencyKey(string? idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return null;
        }

        var trimmed = idempotencyKey.Trim();
        return trimmed.Length is >= 8 and <= 128 ? trimmed : null;
    }

    private static bool IsEligibleIdempotentReplay(
        UserSessionRefreshToken tokenRecord,
        UserSession session,
        string? incomingIdempotencyKeyHash,
        DateTimeOffset now,
        TimeSpan idleTimeout)
    {
        if (incomingIdempotencyKeyHash is null
            || string.IsNullOrEmpty(tokenRecord.RotationIdempotencyKeyHash)
            || string.IsNullOrEmpty(tokenRecord.ProtectedSuccessorToken)
            || tokenRecord.IdempotencyExpiresAt is null)
        {
            return false;
        }

        if (now > tokenRecord.IdempotencyExpiresAt.Value)
        {
            return false;
        }

        if (session.RevokedAt is not null
            || now >= session.AbsoluteExpiresAt
            || now - session.LastActivityAt >= idleTimeout)
        {
            return false;
        }

        var expectedBytes = Encoding.ASCII.GetBytes(tokenRecord.RotationIdempotencyKeyHash);
        var actualBytes = Encoding.ASCII.GetBytes(incomingIdempotencyKeyHash);
        return expectedBytes.Length == actualBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    private bool TryUnprotectSuccessorToken(string protectedToken, out string plainToken)
    {
        try
        {
            plainToken = _rotationProtector.Unprotect(protectedToken);
            return !string.IsNullOrWhiteSpace(plainToken);
        }
        catch (CryptographicException)
        {
            plainToken = string.Empty;
            return false;
        }
    }

    private async Task SaveIgnoringConcurrencyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another concurrent request already updated this session row.
        }
    }
}
