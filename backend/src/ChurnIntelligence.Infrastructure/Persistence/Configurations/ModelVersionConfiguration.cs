using ChurnIntelligence.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

public sealed class ModelVersionConfiguration : IEntityTypeConfiguration<ModelVersion>
{
    public void Configure(EntityTypeBuilder<ModelVersion> builder)
    {
        builder.ToTable("model_versions", t =>
        {
            t.HasCheckConstraint("ck_model_versions_sha256_format", "artifact_sha256 ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_model_versions_cutoff_after_obs", "dataset_cutoff_date >= observation_date");
        });

        builder.HasKey(x => x.Id).HasName("pk_model_versions");

        builder.Property(x => x.Version)
            .HasColumnName("model_version")
            .IsRequired();

        builder.Property(x => x.ModelName).IsRequired();
        builder.Property(x => x.ConfigurationKey).IsRequired();
        builder.Property(x => x.TargetName).IsRequired();
        builder.Property(x => x.CalibrationMethod).IsRequired();
        builder.Property(x => x.Scenario).IsRequired();
        builder.Property(x => x.ArtifactLocation).IsRequired();
        builder.Property(x => x.ArtifactSha256).IsRequired();
        builder.Property(x => x.ObservationDate).IsRequired();
        builder.Property(x => x.DatasetCutoffDate).IsRequired();
        builder.Property(x => x.ValidationStatus).IsRequired();
        builder.Property(x => x.IsActive).IsRequired();
        builder.Property(x => x.FeatureSchema).HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.ModelParameters).HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasIndex(x => x.Version)
            .IsUnique()
            .HasDatabaseName("uq_model_versions_version");

        builder.HasIndex(x => x.IsActive)
            .IsUnique()
            .HasFilter("is_active = true")
            .HasDatabaseName("uq_model_versions_single_active");
    }
}
