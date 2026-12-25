using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Identity;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace ChurnIntelligence.Infrastructure.Persistence;

public sealed class AppDbContext
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>, IDataProtectionKeyContext
{
    private readonly ITenantContext _tenantContext;
    private bool _isProvisioningScopeActive;
    private bool _isProvisioningScopeConsumed;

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
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<UserSessionRefreshToken> UserSessionRefreshTokens => Set<UserSessionRefreshToken>();

    internal IDisposable BeginProvisioningScope()
    {
        if (_isProvisioningScopeActive)
        {
            throw new InvalidOperationException("A tenant provisioning scope is already active.");
        }

        _isProvisioningScopeActive = true;
        _isProvisioningScopeConsumed = false;
        return new ProvisioningScope(this);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateTenantWriteIsolation();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        ValidateTenantWriteIsolation();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void ValidateTenantWriteIsolation()
    {
        var changedEntries = ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        if (_isProvisioningScopeActive)
        {
            if (_isProvisioningScopeConsumed)
            {
                throw new InvalidOperationException(
                    "The active tenant provisioning scope has already been consumed and cannot be reused.");
            }

            _isProvisioningScopeConsumed = true;
            ValidateProvisioningEntries(changedEntries);
            return;
        }

        if (changedEntries.Count == 0)
        {
            return;
        }

        foreach (var entry in changedEntries)
        {
            if (entry.Entity is InterventionEvent &&
                entry.State is EntityState.Modified or EntityState.Deleted)
            {
                throw new InvalidOperationException(
                    "InterventionEvent records are append-only and cannot be modified or deleted.");
            }

            if (entry.Entity is Tenant tenant)
            {
                ValidateTenantRootEntry(entry, tenant);
                continue;
            }

            if (entry.Entity is ITenantScopedEntity scopedEntity)
            {
                ValidateTenantScopedEntry(entry, scopedEntity);
            }
        }
    }

    private static void ValidateProvisioningEntries(IReadOnlyList<EntityEntry> entries)
    {
        if (entries.Count != 2)
        {
            throw new InvalidOperationException(
                "Tenant provisioning scope allows only a single new Tenant and its initial owner TenantMember.");
        }

        var tenantEntry = entries.SingleOrDefault(e => e.Entity is Tenant && e.State == EntityState.Added);
        var memberEntry = entries.SingleOrDefault(e => e.Entity is TenantMember && e.State == EntityState.Added);

        if (tenantEntry is null || memberEntry is null)
        {
            throw new InvalidOperationException(
                "Tenant provisioning scope requires exactly one added Tenant and one added TenantMember.");
        }

        var tenant = (Tenant)tenantEntry.Entity;
        var member = (TenantMember)memberEntry.Entity;

        if (tenant.Id == Guid.Empty ||
            member.TenantId != tenant.Id ||
            member.UserId == Guid.Empty ||
            !string.Equals(member.Role, TenantRoles.Owner, StringComparison.Ordinal) ||
            !string.Equals(member.Status, "active", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Tenant provisioning scope requires an active owner TenantMember matching the new TenantId and a valid UserId.");
        }
    }

    private void ValidateTenantRootEntry(EntityEntry entry, Tenant tenant)
    {
        switch (entry.State)
        {
            case EntityState.Added:
                throw new InvalidOperationException(
                    "Tenants can only be created through the tenant provisioning service.");

            case EntityState.Deleted:
                throw new InvalidOperationException(
                    "Deleting tenants is not permitted.");

            case EntityState.Modified:
            {
                var activeTenantId = RequireActiveTenantId();
                var originalId = entry.OriginalValues.GetValue<Guid>(nameof(Tenant.Id));
                if (originalId != activeTenantId || tenant.Id != activeTenantId)
                {
                    throw new InvalidOperationException(
                        "Cannot modify a tenant outside the active tenant context.");
                }

                break;
            }
        }
    }

    private void ValidateTenantScopedEntry(EntityEntry entry, ITenantScopedEntity scopedEntity)
    {
        var activeTenantId = RequireActiveTenantId();

        if (entry.State == EntityState.Added)
        {
            if (scopedEntity.TenantId != activeTenantId)
            {
                throw new InvalidOperationException(
                    "Cannot insert a tenant-scoped entity for a different tenant.");
            }

            return;
        }

        var originalTenantId = entry.OriginalValues.GetValue<Guid>(nameof(ITenantScopedEntity.TenantId));
        if (originalTenantId != activeTenantId || scopedEntity.TenantId != activeTenantId)
        {
            throw new InvalidOperationException(
                "Cannot modify or delete a tenant-scoped entity belonging to another tenant or change its TenantId.");
        }
    }

    private Guid RequireActiveTenantId()
    {
        if (CurrentTenantId is not Guid activeTenantId || activeTenantId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "Cannot write tenant-scoped entities without an active tenant context.");
        }

        return activeTenantId;
    }

    private sealed class ProvisioningScope(AppDbContext dbContext) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            dbContext._isProvisioningScopeActive = false;
            dbContext._isProvisioningScopeConsumed = false;
            _disposed = true;
        }
    }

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
        builder.Entity<DataProtectionKey>().ToTable("data_protection_keys");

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
