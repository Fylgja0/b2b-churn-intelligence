using System.IdentityModel.Tokens.Jwt;
using ChurnIntelligence.Application.Abstractions.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace ChurnIntelligence.Infrastructure.Authentication;

public sealed class ConfigureJwtBearerOptions(
    IOptions<JwtOptions> jwtOptions,
    TimeProvider timeProvider)
    : IConfigureNamedOptions<JwtBearerOptions>
{
    private readonly JwtOptions _jwtOptions = jwtOptions.Value;
    private readonly TimeProvider _timeProvider = timeProvider;

    public void Configure(string? name, JwtBearerOptions options)
    {
        if (name != JwtBearerDefaults.AuthenticationScheme)
        {
            return;
        }

        Configure(options);
    }

    public void Configure(JwtBearerOptions options)
    {
        var signingKeyBytes = Convert.FromBase64String(_jwtOptions.SigningKey);
        var clockSkew = TimeSpan.FromSeconds(30);

        options.TimeProvider = _timeProvider;
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = _jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = _jwtOptions.Audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(signingKeyBytes),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = clockSkew,
            LifetimeValidator = (notBefore, expires, _, _) =>
            {
                if (expires is null)
                {
                    return false;
                }

                var now = _timeProvider.GetUtcNow().UtcDateTime;
                if (notBefore.HasValue && notBefore.Value > now + clockSkew)
                {
                    return false;
                }

                return expires.Value >= now - clockSkew;
            }
        };

        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var sessionOptions = context.HttpContext.RequestServices
                    .GetRequiredService<IOptions<SessionOptions>>().Value;

                var sidClaim = context.Principal?.FindFirst(JwtRegisteredClaimNames.Sid)?.Value;
                if (string.IsNullOrWhiteSpace(sidClaim))
                {
                    if (!sessionOptions.AllowLegacyTokensWithoutSid)
                    {
                        context.Fail("Session identifier is required.");
                    }

                    return;
                }

                var subClaim = context.Principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
                if (!Guid.TryParse(sidClaim, out var sessionId) || sessionId == Guid.Empty
                    || !Guid.TryParse(subClaim, out var userId) || userId == Guid.Empty)
                {
                    context.Fail("Invalid session identifier claim.");
                    return;
                }

                var sessionService = context.HttpContext.RequestServices
                    .GetRequiredService<ISessionService>();

                var isActive = await sessionService.ValidateActiveSessionAsync(
                    sessionId,
                    userId,
                    context.HttpContext.RequestAborted);

                if (!isActive)
                {
                    context.Fail("Session is revoked or expired.");
                }
            }
        };
    }
}
