using ChurnIntelligence.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

public sealed class ChurnPredictionConfiguration : IEntityTypeConfiguration<ChurnPrediction>
{
    public void Configure(EntityTypeBuilder<ChurnPrediction> builder)
    {
        builder.ToTable("churn_predictions", t =>
        {
            t.HasCheckConstraint(
                "ck_churn_predictions_prob_range",
                "churn_probability >= 0 AND churn_probability <= 1");
            t.HasCheckConstraint(
                "ck_churn_predictions_rank_positive",
                "rank_position >= 1");
            t.HasCheckConstraint(
                "ck_churn_predictions_features_object",
                "jsonb_typeof(input_features) = 'object'");
            t.HasCheckConstraint(
                "ck_churn_predictions_required_features",
                "input_features ?& array['segment', 'acquisition_channel', 'account_age_days_at_t0', 'subscription_tenure_days_at_t0', 'subscription_start_month', 'plan_name']");
        });

        builder.HasKey(x => x.Id).HasName("pk_churn_predictions");

        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.PredictionRunId).IsRequired();
        builder.Property(x => x.SubscriptionId).IsRequired();
        builder.Property(x => x.ChurnProbability).HasColumnType("numeric(9, 6)").IsRequired();
        builder.Property(x => x.RankPosition).IsRequired();
        builder.Property(x => x.InputFeatures).HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.ScoredAt).IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .HasConstraintName("fk_churn_predictions_tenant")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<PredictionRun>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.PredictionRunId })
            .HasPrincipalKey(r => new { r.TenantId, r.Id })
            .HasConstraintName("fk_churn_predictions_run")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Subscription>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.SubscriptionId })
            .HasPrincipalKey(s => new { s.TenantId, s.Id })
            .HasConstraintName("fk_churn_predictions_subscription")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasAlternateKey(x => new { x.TenantId, x.Id })
            .HasName("uq_churn_predictions_tenant_id");

        builder.HasIndex(x => new { x.TenantId, x.PredictionRunId, x.SubscriptionId })
            .IsUnique()
            .HasDatabaseName("uq_churn_predictions_run_sub");

        builder.HasIndex(x => new { x.TenantId, x.PredictionRunId, x.RankPosition })
            .IsUnique()
            .HasDatabaseName("uq_churn_predictions_run_rank");

        builder.HasIndex(x => new { x.TenantId, x.PredictionRunId, x.ChurnProbability })
            .IsDescending(false, false, true)
            .HasDatabaseName("ix_churn_predictions_run_prob");

        builder.HasIndex(x => new { x.TenantId, x.SubscriptionId, x.ScoredAt })
            .IsDescending(false, false, true)
            .HasDatabaseName("ix_churn_predictions_sub_scored");
    }
}
