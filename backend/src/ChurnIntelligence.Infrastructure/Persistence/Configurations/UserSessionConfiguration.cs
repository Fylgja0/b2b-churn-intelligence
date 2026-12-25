using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

internal sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> builder)
    {
        builder.ToTable("user_sessions", t =>
        {
            t.HasCheckConstraint(
                "ck_user_sessions_absolute_after_created",
                "absolute_expires_at > created_at");
            t.HasCheckConstraint(
                "ck_user_sessions_last_activity_valid",
                "last_activity_at >= created_at");
        });

        builder.HasKey(s => s.Id);

        builder.Property(s => s.UserId)
            .IsRequired();

        builder.Property(s => s.RefreshTokenHash)
            .IsRequired()
            .HasMaxLength(64);

        builder.Property(s => s.CreatedAt)
            .IsRequired();

        builder.Property(s => s.LastActivityAt)
            .IsRequired();

        builder.Property(s => s.AbsoluteExpiresAt)
            .IsRequired();

        builder.Property(s => s.RotatedAt);

        builder.Property(s => s.RevokedAt);

        builder.Property(s => s.RevocationReason)
            .HasMaxLength(64);

        builder.Property(s => s.ConcurrencyVersion)
            .IsRequired()
            .HasDefaultValue(0L)
            .IsConcurrencyToken();

        builder.HasIndex(s => s.RefreshTokenHash)
            .IsUnique()
            .HasDatabaseName("uq_user_sessions_refresh_token_hash");

        builder.HasIndex(s => new { s.UserId, s.RevokedAt })
            .HasDatabaseName("ix_user_sessions_user_id_revoked_at");

        builder.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
