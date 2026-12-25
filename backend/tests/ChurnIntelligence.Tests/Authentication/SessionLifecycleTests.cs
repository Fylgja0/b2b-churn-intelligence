using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Application.Abstractions.Authentication;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ChurnIntelligence.Tests.Authentication;

public sealed class SessionLifecycleTests
{
    private const string TestSigningKeyBase64 = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";
    private const string TestPassword = "ValidPassword1234";

    [Fact]
    public async Task IdleTimeout_2HourBoundary_SucceedsJustBeforeAndExpiresAtExactBoundary()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero));
        await using var factory = CreateFactory(clock);
        using var client = factory.CreateClient();

        var auth = await RegisterUserAsync(client, "idle-boundary@example.com");
        Assert.False(string.IsNullOrWhiteSpace(auth.RefreshToken));
        Assert.NotEqual(Guid.Empty, auth.SessionId);

        // 1h 59m 59s idle -> refresh succeeds and resets idle window
        clock.Advance(TimeSpan.FromHours(2) - TimeSpan.FromSeconds(1));
        var beforeBoundaryRes = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshSessionRequest(auth.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, beforeBoundaryRes.StatusCode);

        var refreshed = await beforeBoundaryRes.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(refreshed);
        Assert.NotEqual(auth.RefreshToken, refreshed.RefreshToken);
        Assert.Equal(auth.AbsoluteExpiresAt, refreshed.AbsoluteExpiresAt);

        // Now go idle for exact 2h 00m 00s -> refresh rejected with 401
        clock.Advance(TimeSpan.FromHours(2));
        var atBoundaryRes = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshSessionRequest(refreshed.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, atBoundaryRes.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var session = await db.UserSessions.SingleAsync(s => s.Id == auth.SessionId);
        Assert.NotNull(session.RevokedAt);
        Assert.Equal(SessionRevocationReasons.IdleExpired, session.RevocationReason);
    }

    [Fact]
    public async Task AbsoluteLifetime_12HourBoundary_NeverExtendedByActivityOrRefresh()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));
        await using var factory = CreateFactory(clock);
        using var client = factory.CreateClient();

        var initial = await RegisterUserAsync(client, "absolute-boundary@example.com");
        var expectedAbsoluteExpiry = initial.AbsoluteExpiresAt;
        var currentRefreshToken = initial.RefreshToken;
        var currentAccessToken = initial.AccessToken;

        // Continuously active: touch activity & refresh every 1 hour for 11 hours
        for (var hour = 1; hour <= 11; hour++)
        {
            clock.Advance(TimeSpan.FromMinutes(10));
            using (var actReq = CreateBearerRequest(HttpMethod.Post, "/api/auth/activity", currentAccessToken))
            {
                var actRes = await client.SendAsync(actReq);
                Assert.Equal(HttpStatusCode.OK, actRes.StatusCode);
                var actDto = await actRes.Content.ReadFromJsonAsync<SessionActivityResponse>();
                Assert.NotNull(actDto);
                Assert.Equal(expectedAbsoluteExpiry, actDto.AbsoluteExpiresAt);
            }

            clock.Advance(TimeSpan.FromMinutes(50));
            var refreshRes = await client.PostAsJsonAsync(
                "/api/auth/refresh",
                new RefreshSessionRequest(currentRefreshToken));
            Assert.Equal(HttpStatusCode.OK, refreshRes.StatusCode);
            var next = await refreshRes.Content.ReadFromJsonAsync<AuthResponse>();
            Assert.NotNull(next);
            Assert.Equal(expectedAbsoluteExpiry, next.AbsoluteExpiresAt);
            currentRefreshToken = next.RefreshToken;
            currentAccessToken = next.AccessToken;
        }

        // At 11h 59m 59s -> still succeeds
        clock.Advance(TimeSpan.FromMinutes(59) + TimeSpan.FromSeconds(59));
        var almostEndRes = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshSessionRequest(currentRefreshToken));
        Assert.Equal(HttpStatusCode.OK, almostEndRes.StatusCode);
        var lastValid = await almostEndRes.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(lastValid);
        Assert.Equal(expectedAbsoluteExpiry, lastValid.AbsoluteExpiresAt);

        // At exact 12h 00m 00s -> rejected even though last activity was 1 second ago
        clock.Advance(TimeSpan.FromSeconds(1));
        var expiredRes = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshSessionRequest(lastValid.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, expiredRes.StatusCode);

        // Protected API call with otherwise non-expired JWT is also rejected by sid validation
        using var meReq = CreateBearerRequest(HttpMethod.Get, "/api/auth/me", lastValid.AccessToken);
        var meRes = await client.SendAsync(meReq);
        Assert.Equal(HttpStatusCode.Unauthorized, meRes.StatusCode);
    }

    [Fact]
    public async Task ActiveUsage_ActivityTouchExtendsIdleWindowWithoutExtendingAbsoluteLimit()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));
        await using var factory = CreateFactory(clock);
        using var client = factory.CreateClient();

        var auth = await RegisterUserAsync(client, "activity-touch@example.com");

        // Advance 10 minutes (access token still valid), touch activity
        clock.Advance(TimeSpan.FromMinutes(10));
        using (var touchReq = CreateBearerRequest(HttpMethod.Post, "/api/auth/activity", auth.AccessToken))
        {
            var touchRes = await client.SendAsync(touchReq);
            Assert.Equal(HttpStatusCode.OK, touchRes.StatusCode);
            var dto = await touchRes.Content.ReadFromJsonAsync<SessionActivityResponse>();
            Assert.NotNull(dto);
            Assert.Equal(clock.GetUtcNow(), dto.LastActivityAt);
            Assert.Equal(clock.GetUtcNow().AddHours(2), dto.IdleExpiresAt);
            Assert.Equal(auth.AbsoluteExpiresAt, dto.AbsoluteExpiresAt);
        }

        // Advance 1h 55m from the activity touch (total 2h 05m from login, but < 2h from last activity)
        clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(55));
        var refreshRes = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshSessionRequest(auth.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refreshRes.StatusCode);
    }

    [Fact]
    public async Task RefreshTokenReuseDetection_FullChainReplayRevokesEntireSessionAndBlocksActiveAccessToken()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero));
        var logSink = new InMemoryLogSink();
        await using var factory = CreateFactory(clock, logSink: logSink);
        using var client = factory.CreateClient();

        var initial = await RegisterUserAsync(client, "reuse-detect@example.com");
        var rt1 = initial.RefreshToken;

        // Rotate RT1 -> RT2
        clock.Advance(TimeSpan.FromMinutes(1));
        var r2Res = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshSessionRequest(rt1));
        Assert.Equal(HttpStatusCode.OK, r2Res.StatusCode);
        var r2 = (await r2Res.Content.ReadFromJsonAsync<AuthResponse>())!;

        // Rotate RT2 -> RT3
        clock.Advance(TimeSpan.FromMinutes(1));
        var r3Res = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshSessionRequest(r2.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, r3Res.StatusCode);
        var r3 = (await r3Res.Content.ReadFromJsonAsync<AuthResponse>())!;

        // Replay ancestor RT1 (2 steps old) -> 401 AND revokes entire session
        var replayRes = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshSessionRequest(rt1));
        Assert.Equal(HttpStatusCode.Unauthorized, replayRes.StatusCode);

        // Current RT3 is now also rejected
        var rt3AfterReuseRes = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshSessionRequest(r3.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, rt3AfterReuseRes.StatusCode);

        // Even non-expired AccessToken from R3 is immediately rejected on protected endpoint via sid check
        using var meReq = CreateBearerRequest(HttpMethod.Get, "/api/auth/me", r3.AccessToken);
        var meRes = await client.SendAsync(meReq);
        Assert.Equal(HttpStatusCode.Unauthorized, meRes.StatusCode);

        // Verify refresh token plaintext and JWT never leaked into logs
        var allLogs = string.Join("\n", logSink.Messages);
        Assert.DoesNotContain(rt1, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(r2.RefreshToken, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(r3.RefreshToken, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(r3.AccessToken, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("reuse-detect@example.com", allLogs, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Logout_RevokesSessionImmediatelyAndBlocksSubsequentApiAndRefreshCalls()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));
        await using var factory = CreateFactory(clock);
        using var client = factory.CreateClient();

        var auth = await RegisterUserAsync(client, "logout-revoke@example.com");

        // Verify /me succeeds before logout
        using (var meBefore = CreateBearerRequest(HttpMethod.Get, "/api/auth/me", auth.AccessToken))
        {
            var res = await client.SendAsync(meBefore);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        // Logout with refresh token
        var logoutRes = await client.PostAsJsonAsync("/api/auth/logout", new LogoutRequest(auth.RefreshToken));
        Assert.Equal(HttpStatusCode.NoContent, logoutRes.StatusCode);

        // Both /me (non-expired JWT with sid) and /refresh are immediately rejected with 401
        using (var meAfter = CreateBearerRequest(HttpMethod.Get, "/api/auth/me", auth.AccessToken))
        {
            var res = await client.SendAsync(meAfter);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        var refreshAfter = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshSessionRequest(auth.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, refreshAfter.StatusCode);
    }

    [Fact]
    public async Task LegacyTokenWithoutSid_HonorsAllowLegacyTokensWithoutSidSetting()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 13, 0, 0, TimeSpan.Zero));

        // 1) Transition mode (AllowLegacyTokensWithoutSid = true) -> accepted
        await using (var permissiveFactory = CreateFactory(clock, allowLegacyTokensWithoutSid: true))
        {
            using var client = permissiveFactory.CreateClient();
            var auth = await RegisterUserAsync(client, "legacy-ok@example.com");

            using var scope = permissiveFactory.Services.CreateScope();
            var jwtService = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
            var legacyToken = jwtService.GenerateToken(auth.User.Id, auth.User.Email, sessionId: null);

            var handler = new JwtSecurityTokenHandler();
            var parsed = handler.ReadJwtToken(legacyToken.AccessToken);
            Assert.DoesNotContain(parsed.Claims, c => c.Type == JwtRegisteredClaimNames.Sid);

            using var req = CreateBearerRequest(HttpMethod.Get, "/api/auth/me", legacyToken.AccessToken);
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        // 2) Strict mode (AllowLegacyTokensWithoutSid = false) -> rejected with 401
        await using (var strictFactory = CreateFactory(clock, allowLegacyTokensWithoutSid: false))
        {
            using var client = strictFactory.CreateClient();
            var auth = await RegisterUserAsync(client, "legacy-strict@example.com");

            using var scope = strictFactory.Services.CreateScope();
            var jwtService = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
            var legacyToken = jwtService.GenerateToken(auth.User.Id, auth.User.Email, sessionId: null);

            using var req = CreateBearerRequest(HttpMethod.Get, "/api/auth/me", legacyToken.AccessToken);
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }
    }

    [Fact]
    public async Task AuthRefreshRateLimit_UsesSeparateQuotaFromAuthLoginPolicy()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 14, 0, 0, TimeSpan.Zero));
        await using var factory = CreateFactory(
            clock,
            enableRateLimiting: true,
            authPermitLimit: 2,
            refreshPermitLimit: 4);
        using var client = factory.CreateClient();

        // Exhaust refresh quota (4 allowed, 5th -> 429) without exhausting /login quota
        for (var i = 0; i < 4; i++)
        {
            var res = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshSessionRequest("invalid-token"));
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        var rateLimitedRes = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshSessionRequest("invalid-token"));
        Assert.Equal(HttpStatusCode.TooManyRequests, rateLimitedRes.StatusCode);

        // /login still has its own separate partition quota (not 429)
        var loginRes = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("nobody@example.com", "WrongPassword1234"));
        Assert.Equal(HttpStatusCode.Unauthorized, loginRes.StatusCode);
    }

    [Fact]
    public async Task ResetPassword_RevokesAllActiveSessionsImmediately()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 25, 15, 0, 0, TimeSpan.Zero));
        await using var factory = CreateFactory(clock, enableEmail: true);
        using var client = factory.CreateClient();

        var auth = await RegisterUserAsync(client, "reset-revoke@example.com");

        // Verify session is active before password reset
        using (var meBefore = CreateBearerRequest(HttpMethod.Get, "/api/auth/me", auth.AccessToken))
        {
            var res = await client.SendAsync(meBefore);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        // Generate valid Identity password reset token directly via UserManager
        string encodedResetToken;
        using (var scope = factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ChurnIntelligence.Infrastructure.Identity.AppUser>>();
            var user = await userManager.FindByEmailAsync("reset-revoke@example.com");
            Assert.NotNull(user);
            var rawResetToken = await userManager.GeneratePasswordResetTokenAsync(user!);
            encodedResetToken = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(
                System.Text.Encoding.UTF8.GetBytes(rawResetToken));
        }

        var resetRes = await client.PostAsJsonAsync(
            "/api/auth/reset-password",
            new ResetPasswordRequest("reset-revoke@example.com", encodedResetToken, "NewStrongPassword999!"));
        Assert.Equal(HttpStatusCode.OK, resetRes.StatusCode);

        // Both active JWT (via sid check) and refresh token are immediately revoked
        using (var meAfter = CreateBearerRequest(HttpMethod.Get, "/api/auth/me", auth.AccessToken))
        {
            var res = await client.SendAsync(meAfter);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        var refreshAfter = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshSessionRequest(auth.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, refreshAfter.StatusCode);
    }

    private static async Task<AuthResponse> RegisterUserAsync(HttpClient client, string email)
    {
        var response = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, TestPassword));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(dto);
        return dto;
    }

    private static HttpRequestMessage CreateBearerRequest(HttpMethod method, string path, string token)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return req;
    }

    private static WebApplicationFactory<Program> CreateFactory(
        TimeProvider timeProvider,
        bool allowLegacyTokensWithoutSid = true,
        bool enableRateLimiting = false,
        int authPermitLimit = 60,
        int refreshPermitLimit = 60,
        bool enableEmail = false,
        InMemoryLogSink? logSink = null)
    {
        var dbName = $"session-lifecycle-tests-{Guid.NewGuid():N}";

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:DefaultConnection", "Host=localhost;Database=ignored;Username=ignored;Password=ignored");
            builder.UseSetting("Jwt:Issuer", "churn-intelligence-tests");
            builder.UseSetting("Jwt:Audience", "churn-intelligence-tests-audience");
            builder.UseSetting("Jwt:SigningKey", TestSigningKeyBase64);
            builder.UseSetting("Jwt:AccessTokenMinutes", "15");
            builder.UseSetting("Session:IdleTimeoutMinutes", "120");
            builder.UseSetting("Session:AbsoluteLifetimeMinutes", "720");
            builder.UseSetting("Session:AllowLegacyTokensWithoutSid", allowLegacyTokensWithoutSid.ToString());
            builder.UseSetting("AuthSecurity:EnableRateLimiting", enableRateLimiting.ToString());
            builder.UseSetting("AuthSecurity:PermitLimit", authPermitLimit.ToString());
            builder.UseSetting("AuthSecurity:WindowSeconds", "60");
            builder.UseSetting("AuthSecurity:RefreshPermitLimit", refreshPermitLimit.ToString());
            builder.UseSetting("AuthSecurity:RefreshWindowSeconds", "60");
            if (enableEmail)
            {
                builder.UseSetting("Email:Enabled", "true");
                builder.UseSetting("Email:ResendApiKey", "re_test_key_12345");
                builder.UseSetting("Email:FromAddress", "noreply@churn-intelligence.test");
                builder.UseSetting("PasswordReset:FrontendBaseUrl", "https://app.churn-intelligence.test");
            }

            if (logSink is not null)
            {
                builder.ConfigureLogging(logging => logging.AddProvider(logSink));
            }

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<AppDbContext>();
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(timeProvider);
                services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(dbName));
            });
        });
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class InMemoryLogSink : ILoggerProvider
    {
        private readonly List<string> _messages = [];
        public IReadOnlyList<string> Messages => _messages;

        public ILogger CreateLogger(string categoryName) => new SinkLogger(_messages);
        public void Dispose() { }

        private sealed class SinkLogger(List<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lock (messages)
                {
                    messages.Add(formatter(state, exception));
                }
            }
        }
    }
}
