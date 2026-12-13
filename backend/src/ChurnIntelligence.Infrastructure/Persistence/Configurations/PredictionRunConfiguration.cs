using ChurnIntelligence.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

public sealed class PredictionRunConfiguration : IEntityTypeConfiguration<PredictionRun>
{
    public void Configure(EntityTypeBuilder<PredictionRun> builder)
    {
        builder.ToTable("prediction_runs", t =>
        {
            t.HasCheckConstraint(
                "ck_prediction_runs_type",
                "run_type IN ('historical_simulation', 'historical_demo', 'batch_scoring', 'ad_hoc')");
            t.HasCheckConstraint(
                "ck_prediction_runs_status",
                "status IN ('pending', 'running', 'completed', 'failed')");
            t.HasCheckConstraint(
                "ck_prediction_runs_total_scored_nonneg",
                "total_scored >= 0");
            t.HasCheckConstraint(
                "ck_prediction_runs_times_order",
                "completed_at IS NULL OR started_at IS NULL OR completed_at >= started_at");
        });

        builder.HasKey(x => x.Id).HasName("pk_prediction_runs");

        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.ModelVersionId).IsRequired();
        builder.Property(x => x.RunType).IsRequired();
        builder.Property(x => x.ObservationDate).IsRequired();
        builder.Property(x => x.Status).IsRequired();
        builder.Property(x => x.TotalScored).HasDefaultValue(0).IsRequired();
        builder.Property(x => x.RunConfig).HasColumnType("jsonb");
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .HasConstraintName("fk_prediction_runs_tenant")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<ModelVersion>()
            .WithMany()
            .HasForeignKey(x => x.ModelVersionId)
            .HasConstraintName("fk_prediction_runs_model_version")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<TenantMember>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.InitiatedByUserId })
            .HasPrincipalKey(m => new { m.TenantId, m.UserId })
            .IsRequired(false)
            .HasConstraintName("fk_prediction_runs_initiator")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasAlternateKey(x => new { x.TenantId, x.Id })
            .HasName("uq_prediction_runs_tenant_id");

        builder.HasIndex(x => new { x.TenantId, x.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("ix_prediction_runs_tenant_created");

        builder.HasIndex(x => new { x.TenantId, x.Status })
            .HasDatabaseName("ix_prediction_runs_tenant_status");
    }
}
