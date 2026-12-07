using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ChurnIntelligence.Infrastructure.Persistence;

public sealed class AppDbContext
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>
{
    private readonly ITenantContext _tenantContext;

    public AppDbContext(
        DbContextOptions<AppDbContext> options,
        ITenantContext tenantContext)
        : base(options)
    {
        _tenantContext = tenantContext;
    }

    public Guid? CurrentTenantId => _tenantContext.TenantId;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<TenantMember> TenantMembers => Set<TenantMember>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<ModelVersion> ModelVersions => Set<ModelVersion>();
    public DbSet<PredictionRun> PredictionRuns => Set<PredictionRun>();
    public DbSet<ChurnPrediction> ChurnPredictions => Set<ChurnPrediction>();
    public DbSet<PredictionOutcome> PredictionOutcomes => Set<PredictionOutcome>();
    public DbSet<InterventionRecommendation> InterventionRecommendations => Set<InterventionRecommendation>();
    public DbSet<InterventionEvent> InterventionEvents => Set<InterventionEvent>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<IdentityRole<Guid>>(entity =>
        {
            entity.ToTable("asp_net_roles");
            entity.HasIndex(r => r.NormalizedName)
                .IsUnique()
                .HasDatabaseName("ix_asp_net_roles_normalized_name");
        });

        builder.Entity<IdentityUserRole<Guid>>().ToTable("asp_net_user_roles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("asp_net_user_claims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("asp_net_user_logins");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("asp_net_user_tokens");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("asp_net_role_claims");

        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        builder.Entity<Tenant>().HasQueryFilter(x => x.Id == CurrentTenantId);
        builder.Entity<TenantMember>().HasQueryFilter(x => x.TenantId == CurrentTenantId);
        builder.Entity<Account>().HasQueryFilter(x => x.TenantId == CurrentTenantId);
        builder.Entity<Subscription>().HasQueryFilter(x => x.TenantId == CurrentTenantId);
        builder.Entity<PredictionRun>().HasQueryFilter(x => x.TenantId == CurrentTenantId);
        builder.Entity<ChurnPrediction>().HasQueryFilter(x => x.TenantId == CurrentTenantId);
        builder.Entity<PredictionOutcome>().HasQueryFilter(x => x.TenantId == CurrentTenantId);
        builder.Entity<InterventionRecommendation>().HasQueryFilter(x => x.TenantId == CurrentTenantId);
        builder.Entity<InterventionEvent>().HasQueryFilter(x => x.TenantId == CurrentTenantId);
    }
}
