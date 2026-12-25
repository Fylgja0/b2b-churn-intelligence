namespace ChurnIntelligence.Domain.Entities;

public sealed class UserSessionRefreshToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid SessionId { get; set; }

    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    public string? RotationIdempotencyKeyHash { get; set; }

    public string? ProtectedSuccessorToken { get; set; }

    public DateTimeOffset? IdempotencyExpiresAt { get; set; }

    public UserSession? Session { get; set; }
}
