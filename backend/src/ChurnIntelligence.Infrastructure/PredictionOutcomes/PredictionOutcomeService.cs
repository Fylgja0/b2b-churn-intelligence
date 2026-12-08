using ChurnIntelligence.Application.Abstractions.PredictionOutcomes;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ChurnIntelligence.Infrastructure.PredictionOutcomes;

public sealed class PredictionOutcomeService(
    AppDbContext dbContext,
    ITenantContext tenantContext,
    TimeProvider timeProvider) : IPredictionOutcomeService
{
    private const int MaxOutcomeSourceLength = 64;
    private const int ObservationWindowDays = 365;

    public async Task<PredictionOutcomeDto?> GetByPredictionAsync(
        Guid predictionRunId,
        Guid predictionId,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        return await (
                from o in dbContext.PredictionOutcomes.AsNoTracking()
                join p in dbContext.ChurnPredictions.AsNoTracking()
                    on new { o.TenantId, o.ChurnPredictionId }
                    equals new { p.TenantId, ChurnPredictionId = p.Id }
                where p.PredictionRunId == predictionRunId && p.Id == predictionId
                select new PredictionOutcomeDto(
                    o.Id,
                    o.TenantId,
                    o.ChurnPredictionId,
                    o.ObservedChurn,
                    o.OutcomeDate,
                    o.ObservedAt,
                    o.OutcomeSource,
                    o.CreatedAt))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<PredictionOutcomeCreationResult> CreateAsync(
        CreatePredictionOutcomeCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantId = EnsureActiveTenant();

        var validation = ValidateCommand(command);
        if (validation.Error is not null)
        {
            return validation.Error;
        }

        var predictionInfo = await (
                from p in dbContext.ChurnPredictions.AsNoTracking()
                join r in dbContext.PredictionRuns.AsNoTracking()
                    on new { p.TenantId, p.PredictionRunId }
                    equals new { r.TenantId, PredictionRunId = r.Id }
                where p.PredictionRunId == command.PredictionRunId && p.Id == command.ChurnPredictionId
                select new { p.Id, r.ObservationDate })
            .SingleOrDefaultAsync(cancellationToken);

        if (predictionInfo is null)
        {
            return new PredictionOutcomeCreationResult(PredictionOutcomeCreationStatus.PredictionNotFound);
        }

        var outcomeExists = await dbContext.PredictionOutcomes
            .AsNoTracking()
            .AnyAsync(o => o.ChurnPredictionId == command.ChurnPredictionId, cancellationToken);

        if (outcomeExists)
        {
            return new PredictionOutcomeCreationResult(PredictionOutcomeCreationStatus.AlreadyExists);
        }

        var nowUtc = timeProvider.GetUtcNow();
        if (!command.ObservedChurn)
        {
            var currentUtcDate = DateOnly.FromDateTime(nowUtc.UtcDateTime);
            var windowEndDate = predictionInfo.ObservationDate.AddDays(ObservationWindowDays);
            if (currentUtcDate < windowEndDate)
            {
                return new PredictionOutcomeCreationResult(
                    PredictionOutcomeCreationStatus.ObservationWindowIncomplete,
                    ErrorMessage:
                    $"A negative outcome cannot be recorded before the {ObservationWindowDays}-day observation window completes on {windowEndDate:yyyy-MM-dd}.");
            }
        }

        var outcome = new PredictionOutcome
        {
            TenantId = tenantId,
            ChurnPredictionId = command.ChurnPredictionId,
            ObservedChurn = command.ObservedChurn,
            OutcomeDate = command.OutcomeDate,
            ObservedAt = nowUtc,
            OutcomeSource = validation.NormalizedSource,
            CreatedAt = nowUtc
        };

        dbContext.PredictionOutcomes.Add(outcome);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            PostgresErrorCodes.UniqueViolation,
            "uq_prediction_outcomes_tenant_prediction"))
        {
            return new PredictionOutcomeCreationResult(PredictionOutcomeCreationStatus.AlreadyExists);
        }

        return new PredictionOutcomeCreationResult(
            PredictionOutcomeCreationStatus.Success,
            new PredictionOutcomeDto(
                outcome.Id,
                outcome.TenantId,
                outcome.ChurnPredictionId,
                outcome.ObservedChurn,
                outcome.OutcomeDate,
                outcome.ObservedAt,
                outcome.OutcomeSource,
                outcome.CreatedAt));
    }

    private Guid EnsureActiveTenant()
    {
        if (tenantContext.TenantId is not Guid tenantId || tenantId == Guid.Empty)
        {
            throw new InvalidOperationException("An active tenant context is required.");
        }

        return tenantId;
    }

    private static (string NormalizedSource, PredictionOutcomeCreationResult? Error) ValidateCommand(
        CreatePredictionOutcomeCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.OutcomeSource))
        {
            return (string.Empty, new PredictionOutcomeCreationResult(
                PredictionOutcomeCreationStatus.ValidationError,
                ErrorField: nameof(CreatePredictionOutcomeCommand.OutcomeSource),
                ErrorMessage: "OutcomeSource cannot be empty."));
        }

        var trimmedSource = command.OutcomeSource.Trim();
        if (trimmedSource.Length > MaxOutcomeSourceLength)
        {
            return (string.Empty, new PredictionOutcomeCreationResult(
                PredictionOutcomeCreationStatus.ValidationError,
                ErrorField: nameof(CreatePredictionOutcomeCommand.OutcomeSource),
                ErrorMessage: $"OutcomeSource cannot exceed {MaxOutcomeSourceLength} characters."));
        }

        if (command.ObservedChurn)
        {
            if (command.OutcomeDate is null || command.OutcomeDate.Value == DateOnly.MinValue)
            {
                return (string.Empty, new PredictionOutcomeCreationResult(
                    PredictionOutcomeCreationStatus.ValidationError,
                    ErrorField: nameof(CreatePredictionOutcomeCommand.OutcomeDate),
                    ErrorMessage: "OutcomeDate is required when ObservedChurn is true."));
            }
        }
        else if (command.OutcomeDate is not null)
        {
            return (string.Empty, new PredictionOutcomeCreationResult(
                PredictionOutcomeCreationStatus.ValidationError,
                ErrorField: nameof(CreatePredictionOutcomeCommand.OutcomeDate),
                ErrorMessage: "OutcomeDate must be null when ObservedChurn is false."));
        }

        return (trimmedSource, null);
    }
}
