using ChurnIntelligence.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

public sealed class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    public void Configure(EntityTypeBuilder<Subscription> builder)
    {
        builder.ToTable("subscriptions", t =>
        {
            t.HasCheckConstraint("ck_subscriptions_mrr_nonneg", "mrr_amount >= 0");
            t.HasCheckConstraint("ck_subscriptions_seats_positive", "seats IS NULL OR seats > 0");
            t.HasCheckConstraint("ck_subscriptions_dates_order", "subscription_end_date IS NULL OR subscription_end_date >= subscription_start_date");
            t.HasCheckConstraint("ck_subscriptions_status", "status IN ('active', 'cancelled', 'paused', 'trial')");
        });

        builder.HasKey(x => x.Id).HasName("pk_subscriptions");

        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.AccountId).IsRequired();
        builder.Property(x => x.ExternalSubscriptionId).IsRequired();
        builder.Property(x => x.PlanName).IsRequired();
        builder.Property(x => x.Status).IsRequired();
        builder.Property(x => x.MrrAmount).HasColumnType("numeric(12, 2)").IsRequired();
        builder.Property(x => x.SubscriptionStartDate).IsRequired();
        builder.Property(x => x.Metadata).HasColumnType("jsonb");
        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.UpdatedAt).IsRequired();

        builder.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .HasConstraintName("fk_subscriptions_tenant")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Account>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.AccountId })
            .HasPrincipalKey(a => new { a.TenantId, a.Id })
            .HasConstraintName("fk_subscriptions_account")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasAlternateKey(x => new { x.TenantId, x.Id })
            .HasName("uq_subscriptions_tenant_id");

        builder.HasIndex(x => new { x.TenantId, x.ExternalSubscriptionId })
            .IsUnique()
            .HasDatabaseName("uq_subscriptions_tenant_external");

        builder.HasIndex(x => new { x.TenantId, x.AccountId })
            .HasDatabaseName("ix_subscriptions_tenant_account");

        builder.HasIndex(x => new { x.TenantId, x.Status })
            .HasDatabaseName("ix_subscriptions_tenant_status");

        builder.HasIndex(x => new { x.TenantId, x.SubscriptionStartDate })
            .HasDatabaseName("ix_subscriptions_tenant_start_date");
    }
}
