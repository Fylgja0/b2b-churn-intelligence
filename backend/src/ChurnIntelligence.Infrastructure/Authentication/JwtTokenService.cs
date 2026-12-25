using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ChurnIntelligence.Application.Abstractions.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace ChurnIntelligence.Infrastructure.Authentication;

public sealed class JwtTokenService(
    IOptions<JwtOptions> jwtOptions,
    TimeProvider timeProvider) : IJwtTokenService
{
    private readonly JwtOptions _options = jwtOptions.Value;
    private readonly TimeProvider _timeProvider = timeProvider;

    public AccessTokenResult GenerateToken(Guid userId, string email, Guid? sessionId = null)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("UserId cannot be Guid.Empty.", nameof(userId));
        }

        if (string.IsNullOrWhiteSpace(email))
        {
            throw new ArgumentException("Email is required for token generation.", nameof(email));
        }

        if (sessionId.HasValue && sessionId.Value == Guid.Empty)
        {
            throw new ArgumentException("SessionId cannot be Guid.Empty when provided.", nameof(sessionId));
        }

        var now = _timeProvider.GetUtcNow();
        var expiresAt = now.AddMinutes(_options.AccessTokenMinutes);

        var keyBytes = Convert.FromBase64String(_options.SigningKey);
        var signingKey = new SymmetricSecurityKey(keyBytes);
        var credentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>(4)
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(JwtRegisteredClaimNames.Email, email)
        };

        if (sessionId.HasValue)
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.Sid, sessionId.Value.ToString()));
        }

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);

        var serializedToken = new JwtSecurityTokenHandler().WriteToken(token);

        return new AccessTokenResult(serializedToken, expiresAt);
    }
}
