using ChurnIntelligence.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

public sealed class PredictionOutcomeConfiguration : IEntityTypeConfiguration<PredictionOutcome>
{
    public void Configure(EntityTypeBuilder<PredictionOutcome> builder)
    {
        builder.ToTable("prediction_outcomes", t =>
        {
            t.HasCheckConstraint(
                "ck_prediction_outcomes_source_nonempty",
                "char_length(btrim(outcome_source)) > 0");
            t.HasCheckConstraint(
                "ck_prediction_outcomes_date_consistency",
                "(observed_churn = true AND outcome_date IS NOT NULL) OR (observed_churn = false AND outcome_date IS NULL)");
        });

        builder.HasKey(x => x.Id).HasName("pk_prediction_outcomes");

        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.ChurnPredictionId).IsRequired();
        builder.Property(x => x.ObservedChurn).IsRequired();
        builder.Property(x => x.ObservedAt).IsRequired();
        builder.Property(x => x.OutcomeSource).HasMaxLength(64).IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .HasConstraintName("fk_prediction_outcomes_tenant")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<ChurnPrediction>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.ChurnPredictionId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id })
            .HasConstraintName("fk_prediction_outcomes_prediction")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.TenantId, x.ChurnPredictionId })
            .IsUnique()
            .HasDatabaseName("uq_prediction_outcomes_tenant_prediction");

        builder.HasIndex(x => new { x.TenantId, x.ObservedChurn, x.OutcomeDate })
            .HasDatabaseName("ix_prediction_outcomes_tenant_observed");
    }
}
