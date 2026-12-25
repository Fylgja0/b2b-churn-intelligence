using ChurnIntelligence.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

internal sealed class UserSessionRefreshTokenConfiguration : IEntityTypeConfiguration<UserSessionRefreshToken>
{
    public void Configure(EntityTypeBuilder<UserSessionRefreshToken> builder)
    {
        builder.ToTable("user_session_refresh_tokens");

        builder.HasKey(t => t.Id);

        builder.Property(t => t.SessionId)
            .IsRequired();

        builder.Property(t => t.TokenHash)
            .IsRequired()
            .HasMaxLength(64);

        builder.Property(t => t.CreatedAt)
            .IsRequired();

        builder.Property(t => t.UsedAt);

        builder.Property(t => t.RotationIdempotencyKeyHash)
            .HasMaxLength(64);

        builder.Property(t => t.ProtectedSuccessorToken);

        builder.Property(t => t.IdempotencyExpiresAt);

        builder.HasIndex(t => t.TokenHash)
            .IsUnique()
            .HasDatabaseName("uq_user_session_refresh_tokens_token_hash");

        builder.HasIndex(t => t.SessionId)
            .HasDatabaseName("ix_user_session_refresh_tokens_session_id");

        builder.HasOne(t => t.Session)
            .WithMany(s => s.RefreshTokens)
            .HasForeignKey(t => t.SessionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
