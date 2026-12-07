using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using ChurnIntelligence.Infrastructure.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace ChurnIntelligence.Tests.Authentication;

public sealed class JwtTokenServiceTests
{
    private static readonly string ValidSigningKey =
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static JwtOptions CreateValidOptions() => new()
    {
        Issuer = "https://auth.churn-intelligence.test",
        Audience = "churn-intelligence-api",
        SigningKey = ValidSigningKey,
        AccessTokenMinutes = 15
    };

    [Fact]
    public void GenerateToken_ShouldIncludeRequiredClaims_UseHs256_AndExcludeTenantClaims()
    {
        var fixedNow = new DateTimeOffset(2026, 12, 7, 18, 0, 0, TimeSpan.Zero);
        var timeProvider = new FixedTimeProvider(fixedNow);
        var options = CreateValidOptions();
        var service = new JwtTokenService(Options.Create(options), timeProvider);

        var userId = Guid.CreateVersion7();
        const string email = "analyst@acme.io";

        var result = service.GenerateToken(userId, email);

        Assert.False(string.IsNullOrWhiteSpace(result.AccessToken));
        Assert.Equal(fixedNow.AddMinutes(15), result.ExpiresAt);

        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var validationParams = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = options.Issuer,
            ValidateAudience = true,
            ValidAudience = options.Audience,
            ValidateLifetime = false,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(options.SigningKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(30)
        };

        var principal = handler.ValidateToken(result.AccessToken, validationParams, out var validatedToken);
        var jwt = Assert.IsType<JwtSecurityToken>(validatedToken);

        Assert.Equal(SecurityAlgorithms.HmacSha256, jwt.Header.Alg);
        Assert.Equal(userId.ToString(), principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value);
        Assert.Equal(email, principal.FindFirst(JwtRegisteredClaimNames.Email)?.Value);
        Assert.True(Guid.TryParse(principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value, out _));

        var expClaim = principal.FindFirst(JwtRegisteredClaimNames.Exp)?.Value;
        Assert.NotNull(expClaim);
        Assert.Equal(fixedNow.AddMinutes(options.AccessTokenMinutes).ToUnixTimeSeconds(), long.Parse(expClaim));

        Assert.Null(principal.FindFirst("tenant_id"));
        Assert.Null(principal.FindFirst("role"));
        Assert.Null(principal.FindFirst("roles"));
    }

    [Fact]
    public void ValidateToken_ShouldRejectTamperedOrWrongKeyToken()
    {
        var options = CreateValidOptions();
        var service = new JwtTokenService(Options.Create(options), TimeProvider.System);
        var result = service.GenerateToken(Guid.CreateVersion7(), "user@acme.io");

        var wrongKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var validationParams = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = options.Issuer,
            ValidateAudience = true,
            ValidAudience = options.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(wrongKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(30)
        };

        Assert.ThrowsAny<SecurityTokenException>(() =>
            handler.ValidateToken(result.AccessToken, validationParams, out _));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
