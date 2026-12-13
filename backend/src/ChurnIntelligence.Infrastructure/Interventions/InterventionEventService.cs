using System.Data;
using System.Data.Common;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Domain.Modeling;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.PredictionRuns;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ChurnIntelligence.Infrastructure.Interventions;

public sealed class InterventionEventService(
    AppDbContext dbContext,
    ITenantContext tenantContext,
    TimeProvider timeProvider) : IInterventionEventService
{
    public const int MaxNotesLength = 2000;
    private const string NpgsqlProviderName = "Npgsql.EntityFrameworkCore.PostgreSQL";

    public async Task<PagedResult<InterventionEventDto>?> ListByRecommendationAsync(
        ListInterventionEventsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        EnsureActiveTenant();

        var recommendationStatus = await GetRecommendationStatusInRunAsync(
            query.PredictionRunId,
            query.RecommendationId,
            cancellationToken);

        if (recommendationStatus is null)
        {
            return null;
        }

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var eventsQuery = dbContext.InterventionEvents
            .AsNoTracking()
            .Where(e => e.RecommendationId == query.RecommendationId);

        var totalCount = await eventsQuery.CountAsync(cancellationToken);
        var offset = (long)(page - 1) * pageSize;

        if (offset >= totalCount)
        {
            return new PagedResult<InterventionEventDto>([], page, pageSize, totalCount);
        }

        var items = await eventsQuery
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Id)
            .Select(e => new InterventionEventDto(
                e.Id,
                e.TenantId,
                e.RecommendationId,
                e.ActorUserId,
                e.EventType,
                e.Channel,
                e.Notes,
                e.EventPayload,
                e.OccurredAt,
                e.CreatedAt))
            .Skip((int)offset)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<InterventionEventDto>(items, page, pageSize, totalCount);
    }

    public async Task<CreateInterventionEventResult> CreateAsync(
        CreateInterventionEventCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var tenantId = EnsureActiveTenant();
        if (command.ActorUserId == Guid.Empty)
        {
            throw new ArgumentException("ActorUserId must be a non-empty GUID.", nameof(command));
        }

        var normalizedEventType = command.EventType?.Trim() ?? string.Empty;
        if (!InterventionEventTypes.AllowedUserInitiated.Contains(normalizedEventType))
        {
            return new CreateInterventionEventResult(
                Succeeded: false,
                FailureReason: CreateInterventionEventFailureReason.InvalidInput,
                ErrorMessage: "EventType must be one of: contacted, offer_sent.",
                Event: null);
        }

        var normalizedChannel = command.Channel?.Trim() ?? string.Empty;
        if (!InterventionEventChannels.AllowedUserInitiated.Contains(normalizedChannel))
        {
            return new CreateInterventionEventResult(
                Succeeded: false,
                FailureReason: CreateInterventionEventFailureReason.InvalidInput,
                ErrorMessage: "Channel must be one of: email, call, meeting, in_app.",
                Event: null);
        }

        string? normalizedNotes = null;
        if (!string.IsNullOrWhiteSpace(command.Notes))
        {
            normalizedNotes = command.Notes.Trim();
            if (normalizedNotes.Length > MaxNotesLength)
            {
                return new CreateInterventionEventResult(
                    Succeeded: false,
                    FailureReason: CreateInterventionEventFailureReason.InvalidInput,
                    ErrorMessage: $"Notes cannot exceed {MaxNotesLength} characters.",
                    Event: null);
            }
        }

        if (!PersistenceHelpers.TryNormalizeJson(command.EventPayload, out var normalizedPayload))
        {
            return new CreateInterventionEventResult(
                Succeeded: false,
                FailureReason: CreateInterventionEventFailureReason.InvalidInput,
                ErrorMessage: "EventPayload must be valid JSON.",
                Event: null);
        }

        var providerName = dbContext.Database.ProviderName;
        var usePostgreSqlRowLock = string.Equals(
            providerName,
            NpgsqlProviderName,
            StringComparison.Ordinal);

        if (!usePostgreSqlRowLock && dbContext.Database.IsRelational())
        {
            throw new NotSupportedException(
                $"PostgreSQL row-level locking is not supported for database provider '{providerName}'.");
        }

        IDbContextTransaction? transaction = null;
        if (usePostgreSqlRowLock)
        {
            transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        }

        try
        {
            var recommendationStatus = transaction is not null
                ? await LockAndGetRecommendationStatusInRunAsync(
                    tenantId,
                    command.PredictionRunId,
                    command.RecommendationId,
                    transaction,
                    cancellationToken)
                : await GetRecommendationStatusInRunAsync(
                    command.PredictionRunId,
                    command.RecommendationId,
                    cancellationToken);

            if (recommendationStatus is null)
            {
                return new CreateInterventionEventResult(
                    Succeeded: false,
                    FailureReason: CreateInterventionEventFailureReason.RecommendationNotFound,
                    ErrorMessage: "Intervention recommendation was not found.",
                    Event: null);
            }

            if (!await IsOperationalPredictionRunAsync(command.PredictionRunId, cancellationToken))
            {
                return new CreateInterventionEventResult(
                    Succeeded: false,
                    FailureReason: CreateInterventionEventFailureReason.NonOperationalPredictionRun,
                    ErrorMessage: "Operational intervention events cannot be recorded for historical demo or unvalidated-model prediction runs.",
                    Event: null);
            }

            if (InterventionRecommendationStatuses.IsTerminal(recommendationStatus))
            {
                return new CreateInterventionEventResult(
                    Succeeded: false,
                    FailureReason: CreateInterventionEventFailureReason.TerminalRecommendation,
                    ErrorMessage: $"Cannot record user intervention events when recommendation status is '{recommendationStatus}'.",
                    Event: null);
            }

            var now = timeProvider.GetUtcNow();
            var entity = new InterventionEvent
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                RecommendationId = command.RecommendationId,
                SubscriptionId = null,
                ActorUserId = command.ActorUserId,
                EventType = normalizedEventType,
                Channel = normalizedChannel,
                Notes = normalizedNotes,
                EventPayload = normalizedPayload,
                OccurredAt = now,
                CreatedAt = now
            };

            dbContext.InterventionEvents.Add(entity);
            await dbContext.SaveChangesAsync(cancellationToken);

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return new CreateInterventionEventResult(
                Succeeded: true,
                FailureReason: CreateInterventionEventFailureReason.None,
                ErrorMessage: null,
                Event: new InterventionEventDto(
                    entity.Id,
                    entity.TenantId,
                    entity.RecommendationId,
                    entity.ActorUserId,
                    entity.EventType,
                    entity.Channel,
                    entity.Notes,
                    entity.EventPayload,
                    entity.OccurredAt,
                    entity.CreatedAt));
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

    private async Task<string?> LockAndGetRecommendationStatusInRunAsync(
        Guid tenantId,
        Guid predictionRunId,
        Guid recommendationId,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        var connection = dbContext.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction.GetDbTransaction();
        cmd.CommandText = """
            SELECT r.status
            FROM intervention_recommendations AS r
            INNER JOIN churn_predictions AS p
                ON r.tenant_id = p.tenant_id
               AND r.churn_prediction_id = p.id
            WHERE r.tenant_id = @tenantId
              AND r.id = @recommendationId
              AND p.prediction_run_id = @predictionRunId
            FOR UPDATE OF r;
            """;

        AddGuidParameter(cmd, "@tenantId", tenantId);
        AddGuidParameter(cmd, "@recommendationId", recommendationId);
        AddGuidParameter(cmd, "@predictionRunId", predictionRunId);

        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return result is string status ? status : null;
    }

    private static void AddGuidParameter(DbCommand command, string name, Guid value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.Guid;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private async Task<string?> GetRecommendationStatusInRunAsync(
        Guid predictionRunId,
        Guid recommendationId,
        CancellationToken cancellationToken)
    {
        return await (
                from r in dbContext.InterventionRecommendations.AsNoTracking()
                join p in dbContext.ChurnPredictions.AsNoTracking()
                    on new { r.TenantId, r.ChurnPredictionId }
                    equals new { p.TenantId, ChurnPredictionId = p.Id }
                where p.PredictionRunId == predictionRunId && r.Id == recommendationId
                select r.Status)
            .SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<bool> IsOperationalPredictionRunAsync(
        Guid predictionRunId,
        CancellationToken cancellationToken)
    {
        var runInfo = await (
                from r in dbContext.PredictionRuns.AsNoTracking()
                join mv in dbContext.ModelVersions.AsNoTracking()
                    on r.ModelVersionId equals mv.Id
                where r.Id == predictionRunId
                select new { r.RunType, mv.ValidationStatus })
            .SingleOrDefaultAsync(cancellationToken);

        return runInfo is not null
               && !string.Equals(runInfo.RunType, PredictionRunExecutionService.HistoricalDemoRunType, StringComparison.Ordinal)
               && ModelValidationStatuses.IsPromotionEligible(runInfo.ValidationStatus);
    }

    private Guid EnsureActiveTenant()
    {
        if (tenantContext.TenantId is not Guid tenantId || tenantId == Guid.Empty)
        {
            throw new InvalidOperationException("An active tenant context is required.");
        }

        return tenantId;
    }
}
