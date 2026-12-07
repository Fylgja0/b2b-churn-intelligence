using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Subscriptions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ChurnIntelligence.Infrastructure.Subscriptions;

public sealed class SubscriptionService(
    AppDbContext dbContext,
    ITenantContext tenantContext,
    TimeProvider timeProvider) : ISubscriptionService
{
    private const decimal MaxMrrAmount = 9_999_999_999.99m;

    private static readonly string[] DeleteConflictSqlStates =
    [
        PostgresErrorCodes.ForeignKeyViolation,
        PostgresErrorCodes.RestrictViolation
    ];

    public async Task<PagedResult<SubscriptionDto>> ListAsync(
        ListSubscriptionsQuery query,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var subscriptionsQuery = dbContext.Subscriptions.AsNoTracking();

        if (query.AccountId is Guid accountId && accountId != Guid.Empty)
        {
            subscriptionsQuery = subscriptionsQuery.Where(s => s.AccountId == accountId);
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var status = query.Status.Trim();
            subscriptionsQuery = subscriptionsQuery.Where(s => s.Status == status);
        }

        var totalCount = await subscriptionsQuery.CountAsync(cancellationToken);
        var offset = (long)(page - 1) * pageSize;

        if (offset >= totalCount)
        {
            return new PagedResult<SubscriptionDto>([], page, pageSize, totalCount);
        }

        var items = await subscriptionsQuery
            .OrderBy(s => s.CreatedAt)
            .ThenBy(s => s.Id)
            .Skip((int)offset)
            .Take(pageSize)
            .Select(s => new SubscriptionDto(
                s.Id,
                s.TenantId,
                s.AccountId,
                s.ExternalSubscriptionId,
                s.PlanName,
                s.Status,
                s.MrrAmount,
                s.Seats,
                s.SubscriptionStartDate,
                s.SubscriptionEndDate,
                s.Metadata,
                s.CreatedAt,
                s.UpdatedAt))
            .ToListAsync(cancellationToken);

        return new PagedResult<SubscriptionDto>(items, page, pageSize, totalCount);
    }

    public async Task<SubscriptionDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        return await dbContext.Subscriptions
            .AsNoTracking()
            .Where(s => s.Id == id)
            .Select(s => new SubscriptionDto(
                s.Id,
                s.TenantId,
                s.AccountId,
                s.ExternalSubscriptionId,
                s.PlanName,
                s.Status,
                s.MrrAmount,
                s.Seats,
                s.SubscriptionStartDate,
                s.SubscriptionEndDate,
                s.Metadata,
                s.CreatedAt,
                s.UpdatedAt))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<SubscriptionMutationResult> CreateAsync(
        CreateSubscriptionCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantId = EnsureActiveTenant();

        var validation = ValidateAndNormalize(
            command.ExternalSubscriptionId,
            command.PlanName,
            command.Status,
            command.MrrAmount,
            command.Seats,
            command.SubscriptionStartDate,
            command.SubscriptionEndDate,
            command.Metadata);

        if (validation.Error is not null)
        {
            return validation.Error;
        }

        if (command.AccountId == Guid.Empty)
        {
            return new SubscriptionMutationResult(
                SubscriptionMutationStatus.ValidationError,
                ErrorField: nameof(CreateSubscriptionCommand.AccountId),
                ErrorMessage: "AccountId is required.");
        }

        // Relies on AppDbContext global query filter to ensure Account belongs to the active tenant.
        var accountExists = await dbContext.Accounts
            .AsNoTracking()
            .AnyAsync(a => a.Id == command.AccountId, cancellationToken);

        if (!accountExists)
        {
            return new SubscriptionMutationResult(SubscriptionMutationStatus.AccountNotFound);
        }

        var duplicateExists = await dbContext.Subscriptions
            .AsNoTracking()
            .AnyAsync(s => s.ExternalSubscriptionId == validation.ExternalSubscriptionId, cancellationToken);

        if (duplicateExists)
        {
            return new SubscriptionMutationResult(SubscriptionMutationStatus.DuplicateExternalId);
        }

        var now = timeProvider.GetUtcNow();
        var subscription = new Subscription
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            AccountId = command.AccountId,
            ExternalSubscriptionId = validation.ExternalSubscriptionId,
            PlanName = validation.PlanName,
            Status = validation.Status,
            MrrAmount = command.MrrAmount,
            Seats = command.Seats,
            SubscriptionStartDate = command.SubscriptionStartDate,
            SubscriptionEndDate = command.SubscriptionEndDate,
            Metadata = validation.Metadata,
            CreatedAt = now,
            UpdatedAt = now
        };

        dbContext.Subscriptions.Add(subscription);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            PostgresErrorCodes.UniqueViolation,
            "uq_subscriptions_tenant_external"))
        {
            return new SubscriptionMutationResult(SubscriptionMutationStatus.DuplicateExternalId);
        }

        return new SubscriptionMutationResult(SubscriptionMutationStatus.Success, MapToDto(subscription));
    }

    public async Task<SubscriptionMutationResult> UpdateAsync(
        Guid id,
        UpdateSubscriptionCommand command,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var validation = ValidateAndNormalize(
            command.ExternalSubscriptionId,
            command.PlanName,
            command.Status,
            command.MrrAmount,
            command.Seats,
            command.SubscriptionStartDate,
            command.SubscriptionEndDate,
            command.Metadata);

        if (validation.Error is not null)
        {
            return validation.Error;
        }

        var subscription = await dbContext.Subscriptions
            .SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (subscription is null)
        {
            return new SubscriptionMutationResult(SubscriptionMutationStatus.NotFound);
        }

        var duplicateExists = await dbContext.Subscriptions
            .AsNoTracking()
            .AnyAsync(
                s => s.ExternalSubscriptionId == validation.ExternalSubscriptionId && s.Id != id,
                cancellationToken);

        if (duplicateExists)
        {
            return new SubscriptionMutationResult(SubscriptionMutationStatus.DuplicateExternalId);
        }

        subscription.ExternalSubscriptionId = validation.ExternalSubscriptionId;
        subscription.PlanName = validation.PlanName;
        subscription.Status = validation.Status;
        subscription.MrrAmount = command.MrrAmount;
        subscription.Seats = command.Seats;
        subscription.SubscriptionStartDate = command.SubscriptionStartDate;
        subscription.SubscriptionEndDate = command.SubscriptionEndDate;
        subscription.Metadata = validation.Metadata;
        subscription.UpdatedAt = timeProvider.GetUtcNow();

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            PostgresErrorCodes.UniqueViolation,
            "uq_subscriptions_tenant_external"))
        {
            return new SubscriptionMutationResult(SubscriptionMutationStatus.DuplicateExternalId);
        }

        return new SubscriptionMutationResult(SubscriptionMutationStatus.Success, MapToDto(subscription));
    }

    public async Task<SubscriptionDeleteStatus> DeleteAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var subscription = await dbContext.Subscriptions
            .SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (subscription is null)
        {
            return SubscriptionDeleteStatus.NotFound;
        }

        var hasPredictions = await dbContext.ChurnPredictions
            .AsNoTracking()
            .AnyAsync(p => p.SubscriptionId == id, cancellationToken);

        if (hasPredictions)
        {
            return SubscriptionDeleteStatus.ConflictInUse;
        }

        var hasEvents = await dbContext.InterventionEvents
            .AsNoTracking()
            .AnyAsync(e => e.SubscriptionId == id, cancellationToken);

        if (hasEvents)
        {
            return SubscriptionDeleteStatus.ConflictInUse;
        }

        dbContext.Subscriptions.Remove(subscription);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            DeleteConflictSqlStates,
            "fk_churn_predictions_subscription",
            "fk_intervention_events_subscription"))
        {
            return SubscriptionDeleteStatus.ConflictInUse;
        }

        return SubscriptionDeleteStatus.Success;
    }

    private Guid EnsureActiveTenant()
    {
        if (tenantContext.TenantId is not Guid tenantId || tenantId == Guid.Empty)
        {
            throw new InvalidOperationException("An active tenant context is required.");
        }

        return tenantId;
    }

    private static (
        string ExternalSubscriptionId,
        string PlanName,
        string Status,
        string? Metadata,
        SubscriptionMutationResult? Error) ValidateAndNormalize(
        string? externalSubscriptionId,
        string? planName,
        string? status,
        decimal mrrAmount,
        int? seats,
        DateOnly startDate,
        DateOnly? endDate,
        string? metadata)
    {
        var trimmedExternalId = externalSubscriptionId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedExternalId))
        {
            return (string.Empty, string.Empty, string.Empty, null,
                new SubscriptionMutationResult(
                    SubscriptionMutationStatus.ValidationError,
                    ErrorField: nameof(CreateSubscriptionCommand.ExternalSubscriptionId),
                    ErrorMessage: "ExternalSubscriptionId cannot be empty."));
        }

        var trimmedPlanName = planName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedPlanName))
        {
            return (string.Empty, string.Empty, string.Empty, null,
                new SubscriptionMutationResult(
                    SubscriptionMutationStatus.ValidationError,
                    ErrorField: nameof(CreateSubscriptionCommand.PlanName),
                    ErrorMessage: "PlanName cannot be empty."));
        }

        var trimmedStatus = status?.Trim() ?? string.Empty;
        if (!SubscriptionStatuses.Allowed.Contains(trimmedStatus))
        {
            return (string.Empty, string.Empty, string.Empty, null,
                new SubscriptionMutationResult(
                    SubscriptionMutationStatus.ValidationError,
                    ErrorField: nameof(CreateSubscriptionCommand.Status),
                    ErrorMessage: "Status must be one of: active, cancelled, paused, trial."));
        }

        if (mrrAmount < 0 || mrrAmount > MaxMrrAmount || decimal.Round(mrrAmount, 2) != mrrAmount)
        {
            return (string.Empty, string.Empty, string.Empty, null,
                new SubscriptionMutationResult(
                    SubscriptionMutationStatus.ValidationError,
                    ErrorField: nameof(CreateSubscriptionCommand.MrrAmount),
                    ErrorMessage: "MrrAmount must be between 0 and 9999999999.99 with at most 2 decimal places."));
        }

        if (seats is <= 0)
        {
            return (string.Empty, string.Empty, string.Empty, null,
                new SubscriptionMutationResult(
                    SubscriptionMutationStatus.ValidationError,
                    ErrorField: nameof(CreateSubscriptionCommand.Seats),
                    ErrorMessage: "Seats must be greater than zero when specified."));
        }

        if (endDate.HasValue && endDate.Value < startDate)
        {
            return (string.Empty, string.Empty, string.Empty, null,
                new SubscriptionMutationResult(
                    SubscriptionMutationStatus.ValidationError,
                    ErrorField: nameof(CreateSubscriptionCommand.SubscriptionEndDate),
                    ErrorMessage: "SubscriptionEndDate cannot be earlier than SubscriptionStartDate."));
        }

        if (!PersistenceHelpers.TryNormalizeJson(metadata, out var normalizedMetadata))
        {
            return (string.Empty, string.Empty, string.Empty, null,
                new SubscriptionMutationResult(
                    SubscriptionMutationStatus.ValidationError,
                    ErrorField: nameof(CreateSubscriptionCommand.Metadata),
                    ErrorMessage: "Metadata must be valid JSON."));
        }

        return (trimmedExternalId, trimmedPlanName, trimmedStatus, normalizedMetadata, null);
    }

    private static SubscriptionDto MapToDto(Subscription subscription) => new(
        subscription.Id,
        subscription.TenantId,
        subscription.AccountId,
        subscription.ExternalSubscriptionId,
        subscription.PlanName,
        subscription.Status,
        subscription.MrrAmount,
        subscription.Seats,
        subscription.SubscriptionStartDate,
        subscription.SubscriptionEndDate,
        subscription.Metadata,
        subscription.CreatedAt,
        subscription.UpdatedAt);
}
