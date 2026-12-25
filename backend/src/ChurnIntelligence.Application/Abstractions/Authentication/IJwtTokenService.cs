namespace ChurnIntelligence.Application.Abstractions.Authentication;

public sealed record AccessTokenResult(
    string AccessToken,
    DateTimeOffset ExpiresAt);

public interface IJwtTokenService
{
    AccessTokenResult GenerateToken(Guid userId, string email, Guid? sessionId = null);
}
