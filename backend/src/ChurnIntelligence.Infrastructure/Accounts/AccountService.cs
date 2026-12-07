using ChurnIntelligence.Application.Abstractions.Accounts;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ChurnIntelligence.Infrastructure.Accounts;

public sealed class AccountService(
    AppDbContext dbContext,
    ITenantContext tenantContext,
    TimeProvider timeProvider) : IAccountService
{
    private static readonly string[] DeleteConflictSqlStates =
    [
        PostgresErrorCodes.ForeignKeyViolation,
        PostgresErrorCodes.RestrictViolation
    ];
    public async Task<PagedResult<AccountDto>> ListAsync(
        ListAccountsQuery query,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var accountsQuery = dbContext.Accounts.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Segment))
        {
            var segment = query.Segment.Trim();
            accountsQuery = accountsQuery.Where(a => a.Segment == segment);
        }

        if (!string.IsNullOrWhiteSpace(query.AcquisitionChannel))
        {
            var channel = query.AcquisitionChannel.Trim();
            accountsQuery = accountsQuery.Where(a => a.AcquisitionChannel == channel);
        }

        var totalCount = await accountsQuery.CountAsync(cancellationToken);
        var offset = (long)(page - 1) * pageSize;

        if (offset >= totalCount)
        {
            return new PagedResult<AccountDto>([], page, pageSize, totalCount);
        }

        var items = await accountsQuery
            .OrderBy(a => a.CreatedAt)
            .ThenBy(a => a.Id)
            .Skip((int)offset)
            .Take(pageSize)
            .Select(a => new AccountDto(
                a.Id,
                a.TenantId,
                a.ExternalAccountId,
                a.AccountName,
                a.Segment,
                a.AcquisitionChannel,
                a.Region,
                a.AccountCreatedDate,
                a.Metadata,
                a.CreatedAt,
                a.UpdatedAt))
            .ToListAsync(cancellationToken);

        return new PagedResult<AccountDto>(items, page, pageSize, totalCount);
    }

    public async Task<AccountDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        return await dbContext.Accounts
            .AsNoTracking()
            .Where(a => a.Id == id)
            .Select(a => new AccountDto(
                a.Id,
                a.TenantId,
                a.ExternalAccountId,
                a.AccountName,
                a.Segment,
                a.AcquisitionChannel,
                a.Region,
                a.AccountCreatedDate,
                a.Metadata,
                a.CreatedAt,
                a.UpdatedAt))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<AccountMutationResult> CreateAsync(
        CreateAccountCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantId = EnsureActiveTenant();

        var validation = ValidateAndNormalize(
            command.ExternalAccountId,
            command.AccountName,
            command.Segment,
            command.AcquisitionChannel,
            command.Region,
            command.Metadata);

        if (validation.Error is not null)
        {
            return validation.Error;
        }

        var duplicateExists = await dbContext.Accounts
            .AsNoTracking()
            .AnyAsync(a => a.ExternalAccountId == validation.ExternalAccountId, cancellationToken);

        if (duplicateExists)
        {
            return new AccountMutationResult(AccountMutationStatus.DuplicateExternalId);
        }

        var now = timeProvider.GetUtcNow();
        var account = new Account
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ExternalAccountId = validation.ExternalAccountId,
            AccountName = validation.AccountName,
            Segment = validation.Segment,
            AcquisitionChannel = validation.AcquisitionChannel,
            Region = validation.Region,
            AccountCreatedDate = command.AccountCreatedDate,
            Metadata = validation.Metadata,
            CreatedAt = now,
            UpdatedAt = now
        };

        dbContext.Accounts.Add(account);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            PostgresErrorCodes.UniqueViolation,
            "uq_accounts_tenant_external"))
        {
            return new AccountMutationResult(AccountMutationStatus.DuplicateExternalId);
        }

        return new AccountMutationResult(AccountMutationStatus.Success, MapToDto(account));
    }

    public async Task<AccountMutationResult> UpdateAsync(
        Guid id,
        UpdateAccountCommand command,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var validation = ValidateAndNormalize(
            command.ExternalAccountId,
            command.AccountName,
            command.Segment,
            command.AcquisitionChannel,
            command.Region,
            command.Metadata);

        if (validation.Error is not null)
        {
            return validation.Error;
        }

        var account = await dbContext.Accounts
            .SingleOrDefaultAsync(a => a.Id == id, cancellationToken);

        if (account is null)
        {
            return new AccountMutationResult(AccountMutationStatus.NotFound);
        }

        var duplicateExists = await dbContext.Accounts
            .AsNoTracking()
            .AnyAsync(
                a => a.ExternalAccountId == validation.ExternalAccountId && a.Id != id,
                cancellationToken);

        if (duplicateExists)
        {
            return new AccountMutationResult(AccountMutationStatus.DuplicateExternalId);
        }

        account.ExternalAccountId = validation.ExternalAccountId;
        account.AccountName = validation.AccountName;
        account.Segment = validation.Segment;
        account.AcquisitionChannel = validation.AcquisitionChannel;
        account.Region = validation.Region;
        account.AccountCreatedDate = command.AccountCreatedDate;
        account.Metadata = validation.Metadata;
        account.UpdatedAt = timeProvider.GetUtcNow();

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            PostgresErrorCodes.UniqueViolation,
            "uq_accounts_tenant_external"))
        {
            return new AccountMutationResult(AccountMutationStatus.DuplicateExternalId);
        }

        return new AccountMutationResult(AccountMutationStatus.Success, MapToDto(account));
    }

    public async Task<AccountDeleteStatus> DeleteAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var account = await dbContext.Accounts
            .SingleOrDefaultAsync(a => a.Id == id, cancellationToken);

        if (account is null)
        {
            return AccountDeleteStatus.NotFound;
        }

        var hasSubscriptions = await dbContext.Subscriptions
            .AsNoTracking()
            .AnyAsync(s => s.AccountId == id, cancellationToken);

        if (hasSubscriptions)
        {
            return AccountDeleteStatus.ConflictHasSubscriptions;
        }

        dbContext.Accounts.Remove(account);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            DeleteConflictSqlStates,
            "fk_subscriptions_account"))
        {
            return AccountDeleteStatus.ConflictHasSubscriptions;
        }

        return AccountDeleteStatus.Success;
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
        string ExternalAccountId,
        string? AccountName,
        string Segment,
        string AcquisitionChannel,
        string? Region,
        string? Metadata,
        AccountMutationResult? Error) ValidateAndNormalize(
        string? externalAccountId,
        string? accountName,
        string? segment,
        string? acquisitionChannel,
        string? region,
        string? metadata)
    {
        var trimmedExternalId = externalAccountId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedExternalId))
        {
            return (string.Empty, null, string.Empty, string.Empty, null, null,
                new AccountMutationResult(
                    AccountMutationStatus.ValidationError,
                    ErrorField: nameof(CreateAccountCommand.ExternalAccountId),
                    ErrorMessage: "ExternalAccountId cannot be empty."));
        }

        var trimmedSegment = segment?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedSegment))
        {
            return (string.Empty, null, string.Empty, string.Empty, null, null,
                new AccountMutationResult(
                    AccountMutationStatus.ValidationError,
                    ErrorField: nameof(CreateAccountCommand.Segment),
                    ErrorMessage: "Segment cannot be empty."));
        }

        var trimmedChannel = acquisitionChannel?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedChannel))
        {
            return (string.Empty, null, string.Empty, string.Empty, null, null,
                new AccountMutationResult(
                    AccountMutationStatus.ValidationError,
                    ErrorField: nameof(CreateAccountCommand.AcquisitionChannel),
                    ErrorMessage: "AcquisitionChannel cannot be empty."));
        }

        if (!PersistenceHelpers.TryNormalizeJson(metadata, out var normalizedMetadata))
        {
            return (string.Empty, null, string.Empty, string.Empty, null, null,
                new AccountMutationResult(
                    AccountMutationStatus.ValidationError,
                    ErrorField: nameof(CreateAccountCommand.Metadata),
                    ErrorMessage: "Metadata must be valid JSON."));
        }

        var normalizedName = string.IsNullOrWhiteSpace(accountName) ? null : accountName.Trim();
        var normalizedRegion = string.IsNullOrWhiteSpace(region) ? null : region.Trim();

        return (
            trimmedExternalId,
            normalizedName,
            trimmedSegment,
            trimmedChannel,
            normalizedRegion,
            normalizedMetadata,
            null);
    }

    private static AccountDto MapToDto(Account account) => new(
        account.Id,
        account.TenantId,
        account.ExternalAccountId,
        account.AccountName,
        account.Segment,
        account.AcquisitionChannel,
        account.Region,
        account.AccountCreatedDate,
        account.Metadata,
        account.CreatedAt,
        account.UpdatedAt);
}
