using ChurnIntelligence.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

public sealed class InterventionRecommendationConfiguration : IEntityTypeConfiguration<InterventionRecommendation>
{
    public void Configure(EntityTypeBuilder<InterventionRecommendation> builder)
    {
        builder.ToTable("intervention_recommendations", t =>
        {
            t.HasCheckConstraint(
                "ck_recommendations_priority_positive",
                "priority_rank >= 1");
            t.HasCheckConstraint(
                "ck_recommendations_topk_range",
                "top_k_cutoff_pct IS NULL OR (top_k_cutoff_pct > 0 AND top_k_cutoff_pct <= 100)");
            t.HasCheckConstraint(
                "ck_recommendations_status",
                "status IN ('pending', 'in_progress', 'completed', 'dismissed')");
        });

        builder.HasKey(x => x.Id).HasName("pk_intervention_recommendations");

        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.ChurnPredictionId).IsRequired();
        builder.Property(x => x.RecommendationType).IsRequired();
        builder.Property(x => x.RuleCode).IsRequired();
        builder.Property(x => x.PriorityRank).IsRequired();
        builder.Property(x => x.TopKCutoffPct).HasColumnType("numeric(5, 2)");
        builder.Property(x => x.Status).IsRequired();
        builder.Property(x => x.RuleContext).HasColumnType("jsonb");
        builder.Property(x => x.ConcurrencyVersion).HasDefaultValue(1L).IsRequired().IsConcurrencyToken();
        builder.Property(x => x.RecommendedAt).IsRequired();
        builder.Property(x => x.UpdatedAt).IsRequired();

        builder.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .HasConstraintName("fk_recommendations_tenant")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<ChurnPrediction>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.ChurnPredictionId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id })
            .HasConstraintName("fk_recommendations_prediction")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<TenantMember>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.AssignedToUserId })
            .HasPrincipalKey(m => new { m.TenantId, m.UserId })
            .IsRequired(false)
            .HasConstraintName("fk_recommendations_assignee")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasAlternateKey(x => new { x.TenantId, x.Id })
            .HasName("uq_recommendations_tenant_id");

        builder.HasIndex(x => new { x.TenantId, x.ChurnPredictionId, x.RuleCode })
            .IsUnique()
            .HasDatabaseName("uq_recommendations_pred_rule");

        builder.HasIndex(x => new { x.TenantId, x.Status, x.PriorityRank })
            .HasDatabaseName("ix_recommendations_tenant_status_priority");

        builder.HasIndex(x => new { x.TenantId, x.AssignedToUserId, x.Status })
            .HasDatabaseName("ix_recommendations_tenant_assigned");
    }
}
