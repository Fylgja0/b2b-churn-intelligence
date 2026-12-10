using ChurnIntelligence.Application.Abstractions.ModelVersions;
using ChurnIntelligence.Domain.Modeling;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChurnIntelligence.Infrastructure.ModelVersions;

public sealed class ModelVersionPromotionService(
    AppDbContext dbContext) : IModelVersionPromotionService
{
    /// <summary>
    /// Fixed, application-dedicated 64-bit PostgreSQL advisory lock key used to serialize
    /// global active model promotions via <c>pg_advisory_xact_lock(bigint)</c>.
    /// Because <c>pg_advisory_xact_lock</c> is transaction-scoped, PostgreSQL automatically
    /// releases the lock when the surrounding transaction commits or rolls back.
    /// </summary>
    internal const long ActiveModelPromotionAdvisoryLockKey = 6_419_832_104_557_913_281L;

    public async Task<ModelVersionPromotionResult> PromoteByVersionAsync(
        string version,
        CancellationToken cancellationToken = default)
    {
        var normalizedVersion = version?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(normalizedVersion))
        {
            return new ModelVersionPromotionResult(
                ModelVersionPromotionStatus.NotFound,
                TargetVersion: string.Empty,
                Message: "Model version must be a non-empty string.");
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // Acquire a transaction-scoped PostgreSQL advisory lock before reading or mutating
        // active model state so concurrent promotions execute strictly one at a time.
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({ActiveModelPromotionAdvisoryLockKey})",
            cancellationToken);

        var targetModel = await dbContext.ModelVersions
            .SingleOrDefaultAsync(m => m.Version == normalizedVersion, cancellationToken);

        if (targetModel is null)
        {
            return new ModelVersionPromotionResult(
                ModelVersionPromotionStatus.NotFound,
                TargetVersion: normalizedVersion,
                Message: $"Model version '{normalizedVersion}' was not found.");
        }

        if (!ModelValidationStatuses.IsPromotionEligible(targetModel.ValidationStatus))
        {
            return new ModelVersionPromotionResult(
                ModelVersionPromotionStatus.NotEligible,
                TargetVersion: targetModel.Version,
                TargetValidationStatus: targetModel.ValidationStatus,
                Message:
                $"Model version '{targetModel.Version}' has validation status '{targetModel.ValidationStatus}' and is not eligible for promotion. Only '{ModelValidationStatuses.Validated}' models can be promoted.");
        }

        if (targetModel.IsActive)
        {
            return new ModelVersionPromotionResult(
                ModelVersionPromotionStatus.AlreadyActive,
                TargetVersion: targetModel.Version,
                PreviousActiveVersion: targetModel.Version,
                TargetValidationStatus: targetModel.ValidationStatus,
                Message: $"Model version '{targetModel.Version}' is already active.");
        }

        var currentActiveModel = await dbContext.ModelVersions
            .SingleOrDefaultAsync(m => m.IsActive, cancellationToken);

        string? previousActiveVersion = null;
        if (currentActiveModel is not null)
        {
            previousActiveVersion = currentActiveModel.Version;
            currentActiveModel.IsActive = false;

            // Persist deactivation first within the same transaction because PostgreSQL evaluates
            // the partial unique index (uq_model_versions_single_active) immediately per row update.
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        targetModel.IsActive = true;
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ModelVersionPromotionResult(
            ModelVersionPromotionStatus.Promoted,
            TargetVersion: targetModel.Version,
            PreviousActiveVersion: previousActiveVersion,
            TargetValidationStatus: targetModel.ValidationStatus,
            Message: previousActiveVersion is null
                ? $"Promoted model version '{targetModel.Version}' as the active model."
                : $"Promoted model version '{targetModel.Version}' as the active model (replaced '{previousActiveVersion}').");
    }
}
