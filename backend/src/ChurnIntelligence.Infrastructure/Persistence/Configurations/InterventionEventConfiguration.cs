using ChurnIntelligence.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChurnIntelligence.Infrastructure.Persistence.Configurations;

public sealed class InterventionEventConfiguration : IEntityTypeConfiguration<InterventionEvent>
{
    public void Configure(EntityTypeBuilder<InterventionEvent> builder)
    {
        builder.ToTable("intervention_events", t =>
        {
            t.HasCheckConstraint(
                "ck_intervention_events_target_consistency",
                "(recommendation_id IS NOT NULL AND subscription_id IS NULL) OR (recommendation_id IS NULL AND subscription_id IS NOT NULL)");
            t.HasCheckConstraint(
                "ck_intervention_events_type",
                "event_type IN ('created', 'assigned', 'status_changed', 'contacted', 'offer_sent', 'dismissed', 'completed', 'outcome_recorded')");
            t.HasCheckConstraint(
                "ck_intervention_events_channel",
                "channel IS NULL OR channel IN ('email', 'call', 'meeting', 'in_app', 'system')");
        });

        builder.HasKey(x => x.Id).HasName("pk_intervention_events");

        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.EventType).IsRequired();
        builder.Property(x => x.EventPayload).HasColumnType("jsonb");
        builder.Property(x => x.OccurredAt).IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .HasConstraintName("fk_intervention_events_tenant")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<InterventionRecommendation>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.RecommendationId })
            .HasPrincipalKey(r => new { r.TenantId, r.Id })
            .IsRequired(false)
            .HasConstraintName("fk_intervention_events_recommendation")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Subscription>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.SubscriptionId })
            .HasPrincipalKey(s => new { s.TenantId, s.Id })
            .IsRequired(false)
            .HasConstraintName("fk_intervention_events_subscription")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<TenantMember>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.ActorUserId })
            .HasPrincipalKey(m => new { m.TenantId, m.UserId })
            .IsRequired(false)
            .HasConstraintName("fk_intervention_events_actor")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.TenantId, x.SubscriptionId, x.OccurredAt })
            .IsDescending(false, false, true)
            .HasDatabaseName("ix_intervention_events_tenant_sub_occurred");

        builder.HasIndex(x => new { x.TenantId, x.RecommendationId, x.OccurredAt })
            .HasDatabaseName("ix_intervention_events_tenant_rec_occurred");

        builder.HasIndex(x => new { x.TenantId, x.ActorUserId, x.OccurredAt })
            .IsDescending(false, false, true)
            .HasDatabaseName("ix_intervention_events_tenant_actor");
    }
}
