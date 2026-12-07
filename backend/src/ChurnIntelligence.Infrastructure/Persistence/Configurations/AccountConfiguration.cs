using ChurnIntelligence.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

public sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("accounts", t =>
        {
            t.HasCheckConstraint("ck_accounts_external_id_nonempty", "char_length(btrim(external_account_id)) > 0");
            t.HasCheckConstraint("ck_accounts_segment_nonempty", "char_length(btrim(segment)) > 0");
            t.HasCheckConstraint("ck_accounts_channel_nonempty", "char_length(btrim(acquisition_channel)) > 0");
        });

        builder.HasKey(x => x.Id).HasName("pk_accounts");

        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.ExternalAccountId).IsRequired();
        builder.Property(x => x.Segment).IsRequired();
        builder.Property(x => x.AcquisitionChannel).IsRequired();
        builder.Property(x => x.AccountCreatedDate).IsRequired();
        builder.Property(x => x.Metadata).HasColumnType("jsonb");
        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.UpdatedAt).IsRequired();

        builder.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .HasConstraintName("fk_accounts_tenant")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasAlternateKey(x => new { x.TenantId, x.Id })
            .HasName("uq_accounts_tenant_id");

        builder.HasIndex(x => new { x.TenantId, x.ExternalAccountId })
            .IsUnique()
            .HasDatabaseName("uq_accounts_tenant_external");

        builder.HasIndex(x => new { x.TenantId, x.Segment })
            .HasDatabaseName("ix_accounts_tenant_segment");

        builder.HasIndex(x => new { x.TenantId, x.AcquisitionChannel })
            .HasDatabaseName("ix_accounts_tenant_channel");
    }
}
