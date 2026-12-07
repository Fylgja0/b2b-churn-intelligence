using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

public sealed class TenantMemberConfiguration : IEntityTypeConfiguration<TenantMember>
{
    public void Configure(EntityTypeBuilder<TenantMember> builder)
    {
        builder.ToTable("tenant_members", t =>
        {
            t.HasCheckConstraint("ck_tenant_members_role", "role IN ('owner', 'admin', 'analyst', 'viewer')");
            t.HasCheckConstraint("ck_tenant_members_status", "status IN ('active', 'invited', 'disabled')");
        });

        builder.HasKey(x => new { x.TenantId, x.UserId }).HasName("pk_tenant_members");

        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.UserId).IsRequired();
        builder.Property(x => x.Role).IsRequired();
        builder.Property(x => x.Status).IsRequired();
        builder.Property(x => x.JoinedAt).IsRequired();
        builder.Property(x => x.UpdatedAt).IsRequired();

        builder.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .HasConstraintName("fk_tenant_members_tenant")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_tenant_members_user")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.UserId)
            .HasDatabaseName("ix_tenant_members_user_id");

        builder.HasIndex(x => new { x.TenantId, x.Status })
            .HasDatabaseName("ix_tenant_members_tenant_status");
    }
}
