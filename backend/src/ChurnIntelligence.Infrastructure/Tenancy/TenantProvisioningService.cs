using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ChurnIntelligence.Infrastructure.Tenancy;

public sealed class TenantProvisioningService(
    AppDbContext dbContext,
    TimeProvider timeProvider) : ITenantProvisioningService
{
    public async Task<CreateTenantResult> CreateTenantAsync(
        CreateTenantCommand command,
        CancellationToken cancellationToken = default)
    {
        if (dbContext.CurrentTenantId is not null)
        {
            throw new InvalidOperationException(
                "Tenant provisioning cannot be executed while an active tenant context is set.");
        }

        if (command.OwnerUserId == Guid.Empty)
        {
            throw new ArgumentException("OwnerUserId cannot be Guid.Empty.", nameof(command));
        }

        // TenantContext is unset during provisioning, so query filters are bypassed and slug uniqueness is checked globally.
        var slugExists = await dbContext.Tenants
            .IgnoreQueryFilters()
            .AnyAsync(t => t.Slug == command.Slug, cancellationToken);

        if (slugExists)
        {
            return CreateTenantResult.DuplicateSlug();
        }

        var now = timeProvider.GetUtcNow();
        var tenant = new Tenant
        {
            Id = Guid.CreateVersion7(),
            Name = command.Name,
            Slug = command.Slug,
            Status = "active",
            CreatedAt = now,
            UpdatedAt = now
        };

        var ownerMembership = new TenantMember
        {
            TenantId = tenant.Id,
            UserId = command.OwnerUserId,
            Role = TenantRoles.Owner,
            Status = "active",
            JoinedAt = now,
            UpdatedAt = now
        };

        using var _ = dbContext.BeginProvisioningScope();

        dbContext.Tenants.Add(tenant);
        dbContext.TenantMembers.Add(ownerMembership);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsDuplicateSlugUniqueViolation(ex))
        {
            return CreateTenantResult.DuplicateSlug();
        }

        return CreateTenantResult.Success(new ProvisionedTenant(
            tenant.Id,
            tenant.Name,
            tenant.Slug,
            ownerMembership.Role,
            tenant.CreatedAt));
    }

    private static bool IsDuplicateSlugUniqueViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pgException)
            {
                return string.Equals(
                           pgException.SqlState,
                           PostgresErrorCodes.UniqueViolation,
                           StringComparison.Ordinal) &&
                       string.Equals(
                           pgException.ConstraintName,
                           "uq_tenants_slug",
                           StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }
}
