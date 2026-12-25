using ChurnIntelligence.Application.Abstractions.Authentication;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Infrastructure.Authentication;
using ChurnIntelligence.Infrastructure.Identity;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class SessionLifecyclePostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
{
    private PostgreSqlTestDatabase _testDb = null!;
    private readonly IDataProtectionProvider _dataProtectionProvider =
        new EphemeralDataProtectionProvider();

    public async Task InitializeAsync()
    {
        _testDb = await PostgreSqlTestDatabase.CreateAsync(fixture);
    }

    public async Task DisposeAsync()
    {
        await _testDb.DisposeAsync();
    }

    [Fact]
    public async Task Scenario1_TwoTrulyConcurrentLegitimateRequests_SameIdempotencyKey_BothSucceedAndSessionRemainsActive()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero));
        var userId = await SeedUserAsync("pg-concurrent-legit@acme.io");

        CreatedSessionResult created;
        await using (var db = _testDb.CreateDbContext())
        {
            created = await CreateSessionService(db, clock).CreateSessionAsync(userId);
        }

        clock.Advance(TimeSpan.FromMinutes(10));
        var sharedIdempotencyKey = $"session-key-{Guid.NewGuid():N}";

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<SessionRefreshResult> RunConcurrentRefreshAsync()
        {
            await using var db = _testDb.CreateDbContext();
            var svc = CreateSessionService(db, clock);
            await gate.Task;
            return await svc.RefreshSessionAsync(created.RefreshToken, sharedIdempotencyKey);
        }

        var t1 = RunConcurrentRefreshAsync();
        var t2 = RunConcurrentRefreshAsync();
        gate.SetResult();

        var results = await Task.WhenAll(t1, t2);
        Assert.All(results, r => Assert.True(r.Succeeded));
        Assert.Equal(results[0].RefreshToken, results[1].RefreshToken);
        Assert.NotEqual(created.RefreshToken, results[0].RefreshToken);

        // Session MUST remain active (RevokedAt == null) and the successor token must continue rotating cleanly.
        await using (var db = _testDb.CreateDbContext())
        {
            var session = await db.UserSessions.SingleAsync(s => s.Id == created.SessionId);
            Assert.Null(session.RevokedAt);
            Assert.Equal(SessionService.ComputeSha256Hex(results[0].RefreshToken!), session.RefreshTokenHash);

            clock.Advance(TimeSpan.FromMinutes(5));
            var nextRotation = await CreateSessionService(db, clock)
                .RefreshSessionAsync(results[0].RefreshToken!, sharedIdempotencyKey);
            Assert.True(nextRotation.Succeeded);

            // Prior token's protected_successor_token must be scrubbed on subsequent rotation,
            // while token_hash and used_at remain intact for reuse detection.
            var rt1Hash = SessionService.ComputeSha256Hex(created.RefreshToken);
            var rt1Record = await db.UserSessionRefreshTokens.SingleAsync(t => t.TokenHash == rt1Hash);
            Assert.NotNull(rt1Record.UsedAt);
            Assert.Null(rt1Record.ProtectedSuccessorToken);
        }
    }

    [Fact]
    public async Task Scenario2_SequentialRetryOfSameLegitimateOperation_Within15sWindow_ReturnsSameTokenAndKeepsSessionActive()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));
        var userId = await SeedUserAsync("pg-idempotent-retry@acme.io");

        CreatedSessionResult created;
        await using (var db = _testDb.CreateDbContext())
        {
            created = await CreateSessionService(db, clock).CreateSessionAsync(userId);
        }

        clock.Advance(TimeSpan.FromMinutes(10));
        var idempotencyKey = $"retry-{Guid.NewGuid():N}";

        // First request completes and commits
        SessionRefreshResult first;
        await using (var db = _testDb.CreateDbContext())
        {
            first = await CreateSessionService(db, clock).RefreshSessionAsync(created.RefreshToken, idempotencyKey);
        }
        Assert.True(first.Succeeded);

        // 15 seconds later (exact upper boundary) -> still returns identical successor token
        clock.Advance(TimeSpan.FromSeconds(15));
        SessionRefreshResult retry;
        await using (var db = _testDb.CreateDbContext())
        {
            retry = await CreateSessionService(db, clock).RefreshSessionAsync(created.RefreshToken, idempotencyKey);
        }
        Assert.True(retry.Succeeded);
        Assert.Equal(first.RefreshToken, retry.RefreshToken);

        await using (var db = _testDb.CreateDbContext())
        {
            var session = await db.UserSessions.SingleAsync(s => s.Id == created.SessionId);
            Assert.Null(session.RevokedAt);
        }
    }

    [Fact]
    public async Task Scenario3_After15SecondIdempotencyWindowExpires_SameKeyWithStaleTokenTriggersReuseDetection()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 12, 30, 0, TimeSpan.Zero));
        var userId = await SeedUserAsync("pg-window-expired@acme.io");

        CreatedSessionResult created;
        await using (var db = _testDb.CreateDbContext())
        {
            created = await CreateSessionService(db, clock).CreateSessionAsync(userId);
        }

        var idempotencyKey = $"session-key-{Guid.NewGuid():N}";
        clock.Advance(TimeSpan.FromMinutes(10));

        SessionRefreshResult first;
        await using (var db = _testDb.CreateDbContext())
        {
            first = await CreateSessionService(db, clock).RefreshSessionAsync(created.RefreshToken, idempotencyKey);
        }
        Assert.True(first.Succeeded);

        // 16 seconds later (> 15s idempotency window) -> MUST be rejected as reuse even with the same key
        clock.Advance(TimeSpan.FromSeconds(16));
        await using (var db = _testDb.CreateDbContext())
        {
            var expiredReplay = await CreateSessionService(db, clock)
                .RefreshSessionAsync(created.RefreshToken, idempotencyKey);
            Assert.False(expiredReplay.Succeeded);
            Assert.Equal(SessionRefreshFailureReason.TokenReuseDetected, expiredReplay.FailureReason);

            var session = await db.UserSessions.SingleAsync(s => s.Id == created.SessionId);
            Assert.NotNull(session.RevokedAt);
            Assert.Equal(SessionRevocationReasons.TokenReuseDetected, session.RevocationReason);
        }
    }

    [Fact]
    public async Task Scenario4_IndependentReuseOfStaleToken_WithDifferentKey_RevokesEntireSessionAndStoresOnlySha256Hash()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero));
        var userId = await SeedUserAsync("pg-session-reuse@acme.io");

        CreatedSessionResult created;
        await using (var db = _testDb.CreateDbContext())
        {
            created = await CreateSessionService(db, clock).CreateSessionAsync(userId);
        }

        // Verify raw token is NOT stored in PostgreSQL; only 64-char SHA-256 hex hash is stored.
        await using (var db = _testDb.CreateDbContext())
        {
            var storedSession = await db.UserSessions.SingleAsync(s => s.Id == created.SessionId);
            Assert.NotEqual(created.RefreshToken, storedSession.RefreshTokenHash);
            Assert.Equal(64, storedSession.RefreshTokenHash.Length);
            Assert.Equal(SessionService.ComputeSha256Hex(created.RefreshToken), storedSession.RefreshTokenHash);
        }

        // Rotate RT1 -> RT2 with key1
        clock.Advance(TimeSpan.FromMinutes(15));
        SessionRefreshResult r2;
        await using (var db = _testDb.CreateDbContext())
        {
            r2 = await CreateSessionService(db, clock)
                .RefreshSessionAsync(created.RefreshToken, $"legit-{Guid.NewGuid():N}");
        }
        Assert.True(r2.Succeeded);
        Assert.Equal(created.AbsoluteExpiresAt, r2.AbsoluteExpiresAt);

        // Independent replay of RT1 with a DIFFERENT idempotency key -> revokes session immediately!
        await using (var db = _testDb.CreateDbContext())
        {
            var replay = await CreateSessionService(db, clock)
                .RefreshSessionAsync(created.RefreshToken, $"attacker-{Guid.NewGuid():N}");
            Assert.False(replay.Succeeded);
            Assert.Equal(SessionRefreshFailureReason.TokenReuseDetected, replay.FailureReason);
        }

        // Verify session is revoked in PostgreSQL and RT2 is now rejected
        await using (var db = _testDb.CreateDbContext())
        {
            var stored = await db.UserSessions.SingleAsync(s => s.Id == created.SessionId);
            Assert.NotNull(stored.RevokedAt);
            Assert.Equal(SessionRevocationReasons.TokenReuseDetected, stored.RevocationReason);

            var r2Retry = await CreateSessionService(db, clock).RefreshSessionAsync(r2.RefreshToken!);
            Assert.False(r2Retry.Succeeded);
        }
    }

    [Fact]
    public async Task Scenario5_TwoSeparateApiInstances_SharingPostgreSqlKeyRing_ReturnConsistentSuccessorToken()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 13, 30, 0, TimeSpan.Zero));
        var userId = await SeedUserAsync("pg-two-instances@acme.io");
        var idempotencyKey = $"multi-inst-{Guid.NewGuid():N}";

        await using var spInstanceA = BuildDataProtectionServiceProvider(_testDb.ConnectionString);
        await using var spInstanceB = BuildDataProtectionServiceProvider(_testDb.ConnectionString);

        var dpA = spInstanceA.GetRequiredService<IDataProtectionProvider>();
        var dpB = spInstanceB.GetRequiredService<IDataProtectionProvider>();

        CreatedSessionResult created;
        await using (var db = _testDb.CreateDbContext())
        {
            created = await CreateSessionService(db, clock, dpA).CreateSessionAsync(userId);
        }

        clock.Advance(TimeSpan.FromMinutes(10));

        // Instance A rotates RT1 -> RT2 and protects successor using PostgreSQL key ring
        SessionRefreshResult fromA;
        await using (var dbA = _testDb.CreateDbContext())
        {
            fromA = await CreateSessionService(dbA, clock, dpA)
                .RefreshSessionAsync(created.RefreshToken, idempotencyKey);
        }
        Assert.True(fromA.Succeeded);

        // Instance B (separate DI container / separate API replica) receives duplicate retry with same key
        clock.Advance(TimeSpan.FromSeconds(2));
        SessionRefreshResult fromB;
        await using (var dbB = _testDb.CreateDbContext())
        {
            fromB = await CreateSessionService(dbB, clock, dpB)
                .RefreshSessionAsync(created.RefreshToken, idempotencyKey);
        }
        Assert.True(fromB.Succeeded);
        Assert.Equal(fromA.RefreshToken, fromB.RefreshToken);

        await using (var db = _testDb.CreateDbContext())
        {
            var session = await db.UserSessions.SingleAsync(s => s.Id == created.SessionId);
            Assert.Null(session.RevokedAt);
        }
    }

    [Fact]
    public async Task LogoutAndRevokeAll_ScrubProtectedSuccessorTokens_WhilePreservingTokenHashAndUsedAt()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 14, 30, 0, TimeSpan.Zero));
        var userId = await SeedUserAsync("pg-scrub-logout@acme.io");
        var key = $"scrub-key-{Guid.NewGuid():N}";

        CreatedSessionResult created;
        await using (var db = _testDb.CreateDbContext())
        {
            created = await CreateSessionService(db, clock).CreateSessionAsync(userId);
        }

        clock.Advance(TimeSpan.FromMinutes(5));
        SessionRefreshResult rotated;
        await using (var db = _testDb.CreateDbContext())
        {
            rotated = await CreateSessionService(db, clock).RefreshSessionAsync(created.RefreshToken, key);
        }
        Assert.True(rotated.Succeeded);

        // Verify protected_successor_token is currently populated on RT1
        var rt1Hash = SessionService.ComputeSha256Hex(created.RefreshToken);
        await using (var db = _testDb.CreateDbContext())
        {
            var rt1Before = await db.UserSessionRefreshTokens.SingleAsync(t => t.TokenHash == rt1Hash);
            Assert.NotNull(rt1Before.ProtectedSuccessorToken);
            Assert.NotNull(rt1Before.UsedAt);

            // Logout revokes session and scrubs all protected_successor_token values
            await CreateSessionService(db, clock)
                .RevokeByRefreshTokenAsync(rotated.RefreshToken!, SessionRevocationReasons.Logout);
        }

        await using (var db = _testDb.CreateDbContext())
        {
            var rt1After = await db.UserSessionRefreshTokens.SingleAsync(t => t.TokenHash == rt1Hash);
            Assert.Null(rt1After.ProtectedSuccessorToken);
            Assert.NotNull(rt1After.UsedAt);
            Assert.Equal(rt1Hash, rt1After.TokenHash);

            var allProtectedCount = await db.UserSessionRefreshTokens
                .CountAsync(t => t.SessionId == created.SessionId && t.ProtectedSuccessorToken != null);
            Assert.Equal(0, allProtectedCount);
        }
    }

    [Fact]
    public async Task UserSessions_CheckConstraints_EnforceAbsoluteAfterCreatedAndLastActivityValid()
    {
        var userId = await SeedUserAsync("pg-session-checks@acme.io");
        var now = new DateTimeOffset(2026, 12, 25, 13, 0, 0, TimeSpan.Zero);

        // 1) absolute_expires_at <= created_at -> 23514 check_violation
        await using (var db = _testDb.CreateDbContext())
        {
            db.UserSessions.Add(new UserSession
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                RefreshTokenHash = SessionService.ComputeSha256Hex("bad-abs-token"),
                CreatedAt = now,
                LastActivityAt = now,
                AbsoluteExpiresAt = now // invalid: must be > created_at
            });

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            var pgEx = Assert.IsType<PostgresException>(ex.InnerException);
            Assert.Equal(PostgresErrorCodes.CheckViolation, pgEx.SqlState);
            Assert.Equal("ck_user_sessions_absolute_after_created", pgEx.ConstraintName);
        }

        // 2) last_activity_at < created_at -> 23514 check_violation
        await using (var db = _testDb.CreateDbContext())
        {
            db.UserSessions.Add(new UserSession
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                RefreshTokenHash = SessionService.ComputeSha256Hex("bad-activity-token"),
                CreatedAt = now,
                LastActivityAt = now.AddMinutes(-1), // invalid: must be >= created_at
                AbsoluteExpiresAt = now.AddHours(12)
            });

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            var pgEx = Assert.IsType<PostgresException>(ex.InnerException);
            Assert.Equal(PostgresErrorCodes.CheckViolation, pgEx.SqlState);
            Assert.Equal("ck_user_sessions_last_activity_valid", pgEx.ConstraintName);
        }
    }

    [Fact]
    public async Task UserSessionsAndRefreshTokens_OnDeleteCascade_RemovesRowsWhenUserIsDeleted()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 14, 0, 0, TimeSpan.Zero));
        var userId = await SeedUserAsync("pg-session-cascade@acme.io");

        CreatedSessionResult created;
        await using (var db = _testDb.CreateDbContext())
        {
            created = await CreateSessionService(db, clock).CreateSessionAsync(userId);
        }

        await using (var db = _testDb.CreateDbContext())
        {
            Assert.Equal(1, await db.UserSessions.CountAsync(s => s.UserId == userId));
            Assert.Equal(1, await db.UserSessionRefreshTokens.CountAsync(t => t.SessionId == created.SessionId));

            var user = await db.Users.SingleAsync(u => u.Id == userId);
            db.Users.Remove(user);
            await db.SaveChangesAsync();
        }

        await using (var db = _testDb.CreateDbContext())
        {
            Assert.Equal(0, await db.UserSessions.CountAsync(s => s.UserId == userId));
            Assert.Equal(0, await db.UserSessionRefreshTokens.CountAsync(t => t.SessionId == created.SessionId));
        }
    }

    private async Task<Guid> SeedUserAsync(string email)
    {
        var userId = Guid.CreateVersion7();
        await using var db = _testDb.CreateDbContext();
        db.Users.Add(new AppUser
        {
            Id = userId,
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            SecurityStamp = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        return userId;
    }

    private SessionService CreateSessionService(
        AppDbContext db,
        TimeProvider clock,
        IDataProtectionProvider? dataProtectionProvider = null) =>
        new(
            db,
            Options.Create(new SessionOptions
            {
                IdleTimeoutMinutes = 120,
                AbsoluteLifetimeMinutes = 720,
                RefreshTokenBytes = 32,
                RotationIdempotencyWindowSeconds = 15,
                AllowLegacyTokensWithoutSid = true
            }),
            dataProtectionProvider ?? _dataProtectionProvider,
            clock,
            NullLogger<SessionService>.Instance);

    private static ServiceProvider BuildDataProtectionServiceProvider(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<ChurnIntelligence.Infrastructure.Tenancy.TenantContext>();
        services.AddScoped<ChurnIntelligence.Application.Abstractions.Tenancy.ITenantContext>(
            sp => sp.GetRequiredService<ChurnIntelligence.Infrastructure.Tenancy.TenantContext>());
        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention());
        services.AddDataProtection()
            .SetApplicationName("ChurnIntelligence")
            .PersistKeysToDbContext<AppDbContext>();
        return services.BuildServiceProvider();
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }
}
