using System.Data;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Identity;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace ChurnIntelligence.Infrastructure.Tenancy;

public sealed class TenantMemberService(
    AppDbContext dbContext,
    ITenantContext tenantContext,
    UserManager<AppUser> userManager,
    TimeProvider timeProvider) : ITenantMemberService
{
    private static readonly IReadOnlySet<string> AssignableRoles = new HashSet<string>(StringComparer.Ordinal)
    {
        TenantRoles.Admin,
        TenantRoles.Analyst,
        TenantRoles.Viewer
    };

    public async Task<IReadOnlyList<TenantMemberDto>> ListAsync(CancellationToken cancellationToken = default)
    {
        var (tenantId, _) = EnsureManageMembersContext();

        return await (
                from m in dbContext.TenantMembers.AsNoTracking()
                join u in dbContext.Users.AsNoTracking()
                    on m.UserId equals u.Id
                where m.TenantId == tenantId
                orderby m.Status == TenantMemberStatuses.Active ? 0 : 1,
                    m.Role == TenantRoles.Owner ? 0 :
                    m.Role == TenantRoles.Admin ? 1 :
                    m.Role == TenantRoles.Analyst ? 2 : 3,
                    u.Email,
                    m.UserId
                select new TenantMemberDto(
                    m.UserId,
                    u.Email ?? string.Empty,
                    u.UserName ?? string.Empty,
                    m.Role,
                    m.Status,
                    m.JoinedAt,
                    m.UpdatedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<TenantMemberMutationResult> AddByEmailAsync(
        AddTenantMemberCommand command,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, actorRole) = EnsureManageMembersContext();

        var normalizedEmailInput = command.Email?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedEmailInput))
        {
            return Failure(
                TenantMemberMutationFailureReason.ValidationError,
                nameof(command.Email),
                "Email is required.");
        }

        var roleValidation = ValidateAssignableRole(command.Role, actorRole, nameof(command.Role));
        if (roleValidation is not null)
        {
            return roleValidation;
        }

        var normalizedRole = command.Role.Trim();
        var normalizedEmail = userManager.NormalizeEmail(normalizedEmailInput);
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return Failure(
                TenantMemberMutationFailureReason.ValidationError,
                nameof(command.Email),
                "Email is invalid.");
        }

        var user = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.NormalizedEmail == normalizedEmail)
            .Select(u => new { u.Id, u.Email, u.UserName })
            .SingleOrDefaultAsync(cancellationToken);

        if (user is null)
        {
            return Failure(
                TenantMemberMutationFailureReason.UserNotFound,
                nameof(command.Email),
                "No registered user was found with this email address.");
        }

        await using var transaction = await BeginSerializableTransactionIfRelationalAsync(cancellationToken);

        var existingMember = await dbContext.TenantMembers
            .SingleOrDefaultAsync(
                m => m.TenantId == tenantId && m.UserId == user.Id,
                cancellationToken);

        var now = timeProvider.GetUtcNow();
        TenantMember targetMember;

        if (existingMember is not null)
        {
            if (string.Equals(existingMember.Status, TenantMemberStatuses.Active, StringComparison.Ordinal))
            {
                return Failure(
                    TenantMemberMutationFailureReason.DuplicateActiveMembership,
                    errorMessage: "This user is already an active member of the workspace.");
            }

            if (string.Equals(existingMember.Role, TenantRoles.Owner, StringComparison.Ordinal))
            {
                return Failure(
                    TenantMemberMutationFailureReason.OwnerProtected,
                    errorMessage: "Owner memberships cannot be modified through this endpoint.");
            }

            existingMember.Role = normalizedRole;
            existingMember.Status = TenantMemberStatuses.Active;
            existingMember.UpdatedAt = now;
            targetMember = existingMember;
        }
        else
        {
            targetMember = new TenantMember
            {
                TenantId = tenantId,
                UserId = user.Id,
                Role = normalizedRole,
                Status = TenantMemberStatuses.Active,
                JoinedAt = now,
                UpdatedAt = now
            };
            dbContext.TenantMembers.Add(targetMember);
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (IsConcurrencyOrConstraintConflict(ex))
        {
            return Failure(
                TenantMemberMutationFailureReason.ConcurrencyConflict,
                errorMessage: "Membership changed concurrently. Please retry.");
        }

        return Success(new TenantMemberDto(
            targetMember.UserId,
            user.Email ?? string.Empty,
            user.UserName ?? string.Empty,
            targetMember.Role,
            targetMember.Status,
            targetMember.JoinedAt,
            targetMember.UpdatedAt));
    }

    public async Task<TenantMemberMutationResult> UpdateRoleAsync(
        UpdateTenantMemberRoleCommand command,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, actorRole) = EnsureManageMembersContext();

        if (command.TargetUserId == Guid.Empty)
        {
            return Failure(
                TenantMemberMutationFailureReason.ValidationError,
                nameof(command.TargetUserId),
                "TargetUserId cannot be empty.");
        }

        var roleValidation = ValidateAssignableRole(command.Role, actorRole, nameof(command.Role));
        if (roleValidation is not null)
        {
            return roleValidation;
        }

        var normalizedRole = command.Role.Trim();

        await using var transaction = await BeginSerializableTransactionIfRelationalAsync(cancellationToken);

        var member = await dbContext.TenantMembers
            .SingleOrDefaultAsync(
                m => m.TenantId == tenantId && m.UserId == command.TargetUserId,
                cancellationToken);

        if (member is null || !string.Equals(member.Status, TenantMemberStatuses.Active, StringComparison.Ordinal))
        {
            return Failure(
                TenantMemberMutationFailureReason.MemberNotFound,
                errorMessage: "Active workspace member not found.");
        }

        if (string.Equals(member.Role, TenantRoles.Owner, StringComparison.Ordinal))
        {
            return Failure(
                TenantMemberMutationFailureReason.OwnerProtected,
                errorMessage: "Owner memberships cannot be modified or demoted.");
        }

        if (!string.Equals(actorRole, TenantRoles.Owner, StringComparison.Ordinal) &&
            string.Equals(member.Role, TenantRoles.Admin, StringComparison.Ordinal))
        {
            return Failure(
                TenantMemberMutationFailureReason.ForbiddenRoleOperation,
                errorMessage: "Admins cannot modify another admin's membership.");
        }

        var activeOwnerCount = await dbContext.TenantMembers
            .AsNoTracking()
            .CountAsync(
                m => m.TenantId == tenantId &&
                     m.Status == TenantMemberStatuses.Active &&
                     m.Role == TenantRoles.Owner,
                cancellationToken);

        if (activeOwnerCount < 1)
        {
            return Failure(
                TenantMemberMutationFailureReason.LastOwnerProtected,
                errorMessage: "Workspace must retain at least one active owner.");
        }

        member.Role = normalizedRole;
        member.UpdatedAt = timeProvider.GetUtcNow();

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (IsConcurrencyOrConstraintConflict(ex))
        {
            return Failure(
                TenantMemberMutationFailureReason.ConcurrencyConflict,
                errorMessage: "Membership changed concurrently. Please retry.");
        }

        var user = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == member.UserId)
            .Select(u => new { u.Email, u.UserName })
            .SingleOrDefaultAsync(cancellationToken);

        return Success(new TenantMemberDto(
            member.UserId,
            user?.Email ?? string.Empty,
            user?.UserName ?? string.Empty,
            member.Role,
            member.Status,
            member.JoinedAt,
            member.UpdatedAt));
    }

    public async Task<TenantMemberMutationResult> RemoveAsync(
        RemoveTenantMemberCommand command,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, actorRole) = EnsureManageMembersContext();

        if (command.TargetUserId == Guid.Empty)
        {
            return Failure(
                TenantMemberMutationFailureReason.ValidationError,
                nameof(command.TargetUserId),
                "TargetUserId cannot be empty.");
        }

        await using var transaction = await BeginSerializableTransactionIfRelationalAsync(cancellationToken);

        var member = await dbContext.TenantMembers
            .SingleOrDefaultAsync(
                m => m.TenantId == tenantId && m.UserId == command.TargetUserId,
                cancellationToken);

        if (member is null || !string.Equals(member.Status, TenantMemberStatuses.Active, StringComparison.Ordinal))
        {
            return Failure(
                TenantMemberMutationFailureReason.MemberNotFound,
                errorMessage: "Active workspace member not found.");
        }

        if (string.Equals(member.Role, TenantRoles.Owner, StringComparison.Ordinal))
        {
            return Failure(
                TenantMemberMutationFailureReason.OwnerProtected,
                errorMessage: "Owner memberships cannot be removed.");
        }

        if (!string.Equals(actorRole, TenantRoles.Owner, StringComparison.Ordinal) &&
            string.Equals(member.Role, TenantRoles.Admin, StringComparison.Ordinal))
        {
            return Failure(
                TenantMemberMutationFailureReason.ForbiddenRoleOperation,
                errorMessage: "Admins cannot remove another admin's membership.");
        }

        var activeOwnerCount = await dbContext.TenantMembers
            .AsNoTracking()
            .CountAsync(
                m => m.TenantId == tenantId &&
                     m.Status == TenantMemberStatuses.Active &&
                     m.Role == TenantRoles.Owner,
                cancellationToken);

        if (activeOwnerCount < 1)
        {
            return Failure(
                TenantMemberMutationFailureReason.LastOwnerProtected,
                errorMessage: "Workspace must retain at least one active owner.");
        }

        member.Status = TenantMemberStatuses.Disabled;
        member.UpdatedAt = timeProvider.GetUtcNow();

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (IsConcurrencyOrConstraintConflict(ex))
        {
            return Failure(
                TenantMemberMutationFailureReason.ConcurrencyConflict,
                errorMessage: "Membership changed concurrently. Please retry.");
        }

        var user = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == member.UserId)
            .Select(u => new { u.Email, u.UserName })
            .SingleOrDefaultAsync(cancellationToken);

        return Success(new TenantMemberDto(
            member.UserId,
            user?.Email ?? string.Empty,
            user?.UserName ?? string.Empty,
            member.Role,
            member.Status,
            member.JoinedAt,
            member.UpdatedAt));
    }

    private (Guid TenantId, string ActorRole) EnsureManageMembersContext()
    {
        if (tenantContext.TenantId is not Guid tenantId || tenantId == Guid.Empty)
        {
            throw new InvalidOperationException("An active tenant context is required.");
        }

        var role = tenantContext.Role;
        if (!string.Equals(role, TenantRoles.Owner, StringComparison.Ordinal) &&
            !string.Equals(role, TenantRoles.Admin, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Only workspace owners and admins can manage members.");
        }

        return (tenantId, role!);
    }

    private static TenantMemberMutationResult? ValidateAssignableRole(
        string? rawRole,
        string actorRole,
        string errorField)
    {
        var normalizedRole = rawRole?.Trim() ?? string.Empty;
        if (string.Equals(normalizedRole, TenantRoles.Owner, StringComparison.Ordinal))
        {
            return Failure(
                TenantMemberMutationFailureReason.ValidationError,
                errorField,
                "Owner role cannot be assigned through member management.");
        }

        if (!AssignableRoles.Contains(normalizedRole))
        {
            return Failure(
                TenantMemberMutationFailureReason.ValidationError,
                errorField,
                "Role must be one of: admin, analyst, viewer.");
        }

        if (string.Equals(normalizedRole, TenantRoles.Admin, StringComparison.Ordinal) &&
            !string.Equals(actorRole, TenantRoles.Owner, StringComparison.Ordinal))
        {
            return Failure(
                TenantMemberMutationFailureReason.ForbiddenRoleOperation,
                errorField,
                "Only workspace owners can assign the admin role.");
        }

        return null;
    }

    private async Task<IDbContextTransaction?> BeginSerializableTransactionIfRelationalAsync(
        CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            return null;
        }

        return await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);
    }

    private static bool IsConcurrencyOrConstraintConflict(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbUpdateConcurrencyException)
            {
                return true;
            }

            if (current is PostgresException pgException &&
                (string.Equals(pgException.SqlState, PostgresErrorCodes.UniqueViolation, StringComparison.Ordinal) ||
                 string.Equals(pgException.SqlState, PostgresErrorCodes.SerializationFailure, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static TenantMemberMutationResult Failure(
        TenantMemberMutationFailureReason reason,
        string? errorField = null,
        string? errorMessage = null) =>
        new(false, reason, errorField, errorMessage);

    private static TenantMemberMutationResult Success(TenantMemberDto member) =>
        new(true, TenantMemberMutationFailureReason.None, Member: member);
}
