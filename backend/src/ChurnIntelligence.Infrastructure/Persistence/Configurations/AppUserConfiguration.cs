using ChurnIntelligence.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

public sealed class AppUserConfiguration : IEntityTypeConfiguration<AppUser>
{
    public void Configure(EntityTypeBuilder<AppUser> builder)
    {
        builder.ToTable("asp_net_users", t =>
        {
            t.HasCheckConstraint("ck_asp_net_users_access_failed_nonneg", "access_failed_count >= 0");
        });

        builder.HasKey(u => u.Id).HasName("pk_asp_net_users");

        builder.Property(u => u.CreatedAt).IsRequired();

        builder.HasIndex(u => u.NormalizedUserName)
            .IsUnique()
            .HasFilter("normalized_user_name IS NOT NULL")
            .HasDatabaseName("ix_asp_net_users_normalized_user_name");

        builder.HasIndex(u => u.NormalizedEmail)
            .IsUnique()
            .HasFilter("normalized_email IS NOT NULL")
            .HasDatabaseName("ix_asp_net_users_normalized_email");
    }
}
