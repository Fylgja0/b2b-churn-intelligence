using System.Text.Json;
using System.Text.Json.Serialization;
using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Domain.Modeling;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.PredictionRuns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ChurnIntelligence.Infrastructure.Interventions;

public sealed class InterventionDecisionService(
    AppDbContext dbContext,
    ITenantContext tenantContext,
    TimeProvider timeProvider,
    ILogger<InterventionDecisionService> logger) : IInterventionDecisionService
{
    public const int MaxNotesLength = 2000;
    private const string RecommendationsUniqueConstraintName = "uq_recommendations_pred_rule";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = false
    };

    public async Task<GenerateTopKRecommendationsResult> GenerateTopKAsync(
        GenerateTopKRecommendationsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var tenantId = EnsureActiveTenant();
        if (command.ActorUserId == Guid.Empty)
        {
            throw new ArgumentException("ActorUserId must be a non-empty GUID.", nameof(command));
        }

        if (!InterventionRecommendationRuleCodes.IsSupportedTopKCapacity(command.CapacityPct))
        {
            return new GenerateTopKRecommendationsResult(
                Succeeded: false,
                FailureReason: GenerateTopKRecommendationsFailureReason.InvalidCapacity,
                ErrorMessage: "Capacity percentage must be one of: 5, 10, 15, 20.",
                Response: null);
        }

        var run = await (
                from r in dbContext.PredictionRuns.AsNoTracking()
                join mv in dbContext.ModelVersions.AsNoTracking()
                    on r.ModelVersionId equals mv.Id
                where r.Id == command.PredictionRunId
                select new
                {
                    r.Id,
                    r.Status,
                    r.TotalScored,
                    r.RunType,
                    r.ObservationDate,
                    ModelObservationDate = mv.ObservationDate,
                    ModelValidationStatus = mv.ValidationStatus
                })
            .SingleOrDefaultAsync(cancellationToken);

        if (run is null)
        {
            return new GenerateTopKRecommendationsResult(
                Succeeded: false,
                FailureReason: GenerateTopKRecommendationsFailureReason.PredictionRunNotFound,
                ErrorMessage: "Prediction run was not found.",
                Response: null);
        }

        if (!IsOperationalRun(run.RunType, run.ModelValidationStatus))
        {
            return new GenerateTopKRecommendationsResult(
                Succeeded: false,
                FailureReason: GenerateTopKRecommendationsFailureReason.NonOperationalPredictionRun,
                ErrorMessage: "Intervention recommendations cannot be generated for historical demo or unvalidated-model prediction runs.",
                Response: null);
        }

        if (!string.Equals(run.Status, PredictionRunExecutionService.CompletedStatus, StringComparison.Ordinal))
        {
            return new GenerateTopKRecommendationsResult(
                Succeeded: false,
                FailureReason: GenerateTopKRecommendationsFailureReason.PredictionRunNotCompleted,
                ErrorMessage: $"Recommendations can only be generated for completed prediction runs (current status: '{run.Status}').",
                Response: null);
        }

        if (run.TotalScored <= 0)
        {
            return new GenerateTopKRecommendationsResult(
                Succeeded: false,
                FailureReason: GenerateTopKRecommendationsFailureReason.EmptyScoredRun,
                ErrorMessage: "Cannot generate recommendations for a prediction run with zero scored predictions.",
                Response: null);
        }

        var candidates = await dbContext.ChurnPredictions
            .AsNoTracking()
            .Where(p => p.PredictionRunId == command.PredictionRunId)
            .Select(p => new TopKPredictionCandidate(p.Id, p.ChurnProbability, p.RankPosition))
            .ToListAsync(cancellationToken);

        var selection = TopKDecisionEngine.Select(run.TotalScored, command.CapacityPct, candidates);
        if (!selection.Succeeded)
        {
            var reason = selection.FailureReason switch
            {
                TopKSelectionFailureReason.InvalidCapacity => GenerateTopKRecommendationsFailureReason.InvalidCapacity,
                TopKSelectionFailureReason.EmptyScoredRun => GenerateTopKRecommendationsFailureReason.EmptyScoredRun,
                _ => GenerateTopKRecommendationsFailureReason.DataIntegrityViolation
            };

            return new GenerateTopKRecommendationsResult(
                Succeeded: false,
                FailureReason: reason,
                ErrorMessage: selection.ErrorMessage,
                Response: null);
        }

        var ruleCode = selection.RuleCode!;
        var expectedPredictionIds = selection.SelectedPredictions
            .Select(p => p.PredictionId)
            .ToHashSet();

        var existingPredictionIds = await GetExistingRecommendationPredictionIdsAsync(
            command.PredictionRunId,
            ruleCode,
            cancellationToken);

        if (existingPredictionIds.Count > 0)
        {
            return EvaluateExistingRecommendations(
                command.PredictionRunId,
                selection,
                existingPredictionIds,
                expectedPredictionIds);
        }

        var selectedContextRows = await (
                from p in dbContext.ChurnPredictions.AsNoTracking()
                join s in dbContext.Subscriptions.AsNoTracking()
                    on new { p.TenantId, p.SubscriptionId }
                    equals new { s.TenantId, SubscriptionId = s.Id }
                join a in dbContext.Accounts.AsNoTracking()
                    on new { s.TenantId, s.AccountId }
                    equals new { a.TenantId, AccountId = a.Id }
                where p.PredictionRunId == command.PredictionRunId
                    && expectedPredictionIds.Contains(p.Id)
                select new
                {
                    PredictionId = p.Id,
                    a.Segment,
                    a.Region,
                    s.PlanName,
                    s.MrrAmount,
                    s.Seats,
                    s.SubscriptionStartDate
                })
            .ToDictionaryAsync(x => x.PredictionId, cancellationToken);

        var effectiveObservationDate = run.ObservationDate != default
            ? run.ObservationDate
            : run.ModelObservationDate;

        var now = timeProvider.GetUtcNow();
        var recommendations = new List<InterventionRecommendation>(selection.SelectedCount);
        var createdEvents = new List<InterventionEvent>(selection.SelectedCount);

        // Pre-sort primary keys so EF Core emits recommendation INSERTs in deterministic
        // RankPosition order across concurrent transactions, preventing unique-index deadlocks.
        var recommendationIds = Enumerable.Range(0, selection.SelectedCount)
            .Select(_ => Guid.CreateVersion7())
            .OrderBy(id => id)
            .ToArray();

        for (var i = 0; i < selection.SelectedPredictions.Count; i++)
        {
            var candidate = selection.SelectedPredictions[i];
            var recommendationId = recommendationIds[i];

            selectedContextRows.TryGetValue(candidate.PredictionId, out var row);
            var tenureDays = row is not null
                ? InterventionRecommendationRuleEngine.ComputeTenureDays(
                    effectiveObservationDate,
                    row.SubscriptionStartDate)
                : null;

            var decision = InterventionRecommendationRuleEngine.Evaluate(
                new InterventionRecommendationInput(
                    ChurnProbability: candidate.ChurnProbability,
                    Segment: row?.Segment,
                    MrrAmount: row?.MrrAmount ?? 0m,
                    PlanName: row?.PlanName,
                    Seats: row?.Seats,
                    Region: row?.Region,
                    SubscriptionTenureDays: tenureDays));

            var ruleContextJson = InterventionRuleContextCodec.Serialize(selection, decision);

            recommendations.Add(new InterventionRecommendation
            {
                Id = recommendationId,
                TenantId = tenantId,
                ChurnPredictionId = candidate.PredictionId,
                AssignedToUserId = null,
                RecommendationType = decision.RecommendationType,
                RuleCode = ruleCode,
                PriorityRank = candidate.RankPosition,
                TopKCutoffPct = selection.CapacityPct,
                Status = InterventionRecommendationStatuses.Pending,
                RuleContext = ruleContextJson,
                RecommendedAt = now,
                UpdatedAt = now
            });

            createdEvents.Add(new InterventionEvent
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                RecommendationId = recommendationId,
                SubscriptionId = null,
                ActorUserId = command.ActorUserId,
                EventType = InterventionEventTypes.Created,
                Channel = InterventionEventChannels.System,
                Notes = null,
                EventPayload = JsonSerializer.Serialize(
                    new CreatedEventPayload(
                        RuleCode: ruleCode,
                        CapacityPct: selection.CapacityPct,
                        PriorityRank: candidate.RankPosition),
                    SerializerOptions),
                OccurredAt = now,
                CreatedAt = now
            });
        }

        dbContext.InterventionRecommendations.AddRange(recommendations);
        dbContext.InterventionEvents.AddRange(createdEvents);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            PostgresErrorCodes.UniqueViolation,
            RecommendationsUniqueConstraintName))
        {
            logger.LogInformation(
                ex,
                "Concurrent Top-K recommendation generation detected for run {PredictionRunId}, rule {RuleCode}, tenant {TenantId}.",
                command.PredictionRunId,
                ruleCode,
                tenantId);

            DetachPendingRecommendationWrites();

            var racedExistingIds = await GetExistingRecommendationPredictionIdsAsync(
                command.PredictionRunId,
                ruleCode,
                cancellationToken);

            return EvaluateExistingRecommendations(
                command.PredictionRunId,
                selection,
                racedExistingIds,
                expectedPredictionIds);
        }

        return new GenerateTopKRecommendationsResult(
            Succeeded: true,
            FailureReason: GenerateTopKRecommendationsFailureReason.None,
            ErrorMessage: null,
            Response: new GenerateTopKRecommendationsResponseDto(
                PredictionRunId: command.PredictionRunId,
                CapacityPct: selection.CapacityPct,
                RuleCode: ruleCode,
                TotalScored: selection.TotalScored,
                SelectedCount: selection.SelectedCount,
                CreatedCount: recommendations.Count,
                AlreadyGenerated: false,
                CutoffProbability: selection.CutoffProbability));
    }

    public async Task<UpdateRecommendationResult> UpdateAssigneeAsync(
        UpdateRecommendationAssigneeCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var tenantId = EnsureActiveTenant();
        if (command.ActorUserId == Guid.Empty)
        {
            throw new ArgumentException("ActorUserId must be a non-empty GUID.", nameof(command));
        }

        if (command.AssignedToUserId is Guid emptyCheck && emptyCheck == Guid.Empty)
        {
            return new UpdateRecommendationResult(
                Succeeded: false,
                FailureReason: UpdateRecommendationFailureReason.InvalidInput,
                ErrorMessage: "AssignedToUserId cannot be an empty GUID.",
                RecommendationId: null);
        }

        var recommendation = await FindTrackedRecommendationAsync(
            command.PredictionRunId,
            command.RecommendationId,
            cancellationToken);

        if (recommendation is null)
        {
            return new UpdateRecommendationResult(
                Succeeded: false,
                FailureReason: UpdateRecommendationFailureReason.NotFound,
                ErrorMessage: "Intervention recommendation was not found.",
                RecommendationId: null);
        }

        if (!await IsOperationalPredictionRunAsync(command.PredictionRunId, cancellationToken))
        {
            return new UpdateRecommendationResult(
                Succeeded: false,
                FailureReason: UpdateRecommendationFailureReason.NonOperationalPredictionRun,
                ErrorMessage: "Operational intervention updates are not allowed for historical demo or unvalidated-model prediction runs.",
                RecommendationId: recommendation.Id);
        }

        if (!InterventionRecommendationStatuses.CanAssign(recommendation.Status))
        {
            return new UpdateRecommendationResult(
                Succeeded: false,
                FailureReason: UpdateRecommendationFailureReason.TerminalStatus,
                ErrorMessage: $"Cannot change assignee when recommendation status is '{recommendation.Status}'.",
                RecommendationId: recommendation.Id);
        }

        if (command.AssignedToUserId is Guid assigneeUserId)
        {
            var isActiveTenantMember = await dbContext.TenantMembers
                .AsNoTracking()
                .AnyAsync(
                    m => m.UserId == assigneeUserId && m.Status == "active",
                    cancellationToken);

            if (!isActiveTenantMember)
            {
                return new UpdateRecommendationResult(
                    Succeeded: false,
                    FailureReason: UpdateRecommendationFailureReason.InvalidAssignee,
                    ErrorMessage: "Assignee must be an active member of the current tenant.",
                    RecommendationId: recommendation.Id);
            }
        }

        if (recommendation.AssignedToUserId == command.AssignedToUserId)
        {
            return new UpdateRecommendationResult(
                Succeeded: true,
                FailureReason: UpdateRecommendationFailureReason.None,
                ErrorMessage: null,
                RecommendationId: recommendation.Id);
        }

        var previousAssigneeId = recommendation.AssignedToUserId;
        var now = timeProvider.GetUtcNow();

        recommendation.AssignedToUserId = command.AssignedToUserId;
        recommendation.UpdatedAt = now;
        recommendation.ConcurrencyVersion++;

        var assignedEvent = new InterventionEvent
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            RecommendationId = recommendation.Id,
            SubscriptionId = null,
            ActorUserId = command.ActorUserId,
            EventType = InterventionEventTypes.Assigned,
            Channel = InterventionEventChannels.System,
            Notes = null,
            EventPayload = JsonSerializer.Serialize(
                new AssignedEventPayload(
                    PreviousAssignedToUserId: previousAssigneeId,
                    AssignedToUserId: command.AssignedToUserId),
                SerializerOptions),
            OccurredAt = now,
            CreatedAt = now
        };

        return await SaveRecommendationUpdateAsync(recommendation, assignedEvent, tenantId, cancellationToken);
    }

    public async Task<UpdateRecommendationResult> UpdateStatusAsync(
        UpdateRecommendationStatusCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var tenantId = EnsureActiveTenant();
        if (command.ActorUserId == Guid.Empty)
        {
            throw new ArgumentException("ActorUserId must be a non-empty GUID.", nameof(command));
        }

        var normalizedStatus = command.Status?.Trim() ?? string.Empty;
        if (!InterventionRecommendationStatuses.Allowed.Contains(normalizedStatus))
        {
            return new UpdateRecommendationResult(
                Succeeded: false,
                FailureReason: UpdateRecommendationFailureReason.InvalidInput,
                ErrorMessage: "Status must be one of: pending, in_progress, completed, dismissed.",
                RecommendationId: null);
        }

        var normalizedNotes = NormalizeNotes(command.Notes, out var notesValid);
        if (!notesValid)
        {
            return new UpdateRecommendationResult(
                Succeeded: false,
                FailureReason: UpdateRecommendationFailureReason.InvalidInput,
                ErrorMessage: $"Notes cannot exceed {MaxNotesLength} characters.",
                RecommendationId: null);
        }

        var recommendation = await FindTrackedRecommendationAsync(
            command.PredictionRunId,
            command.RecommendationId,
            cancellationToken);

        if (recommendation is null)
        {
            return new UpdateRecommendationResult(
                Succeeded: false,
                FailureReason: UpdateRecommendationFailureReason.NotFound,
                ErrorMessage: "Intervention recommendation was not found.",
                RecommendationId: null);
        }

        if (!await IsOperationalPredictionRunAsync(command.PredictionRunId, cancellationToken))
        {
            return new UpdateRecommendationResult(
                Succeeded: false,
                FailureReason: UpdateRecommendationFailureReason.NonOperationalPredictionRun,
                ErrorMessage: "Operational intervention updates are not allowed for historical demo or unvalidated-model prediction runs.",
                RecommendationId: recommendation.Id);
        }

        if (!InterventionRecommendationStatuses.CanTransition(recommendation.Status, normalizedStatus))
        {
            return new UpdateRecommendationResult(
                Succeeded: false,
                FailureReason: UpdateRecommendationFailureReason.InvalidStatusTransition,
                ErrorMessage: $"Status transition from '{recommendation.Status}' to '{normalizedStatus}' is not allowed.",
                RecommendationId: recommendation.Id);
        }

        var previousStatus = recommendation.Status;
        var now = timeProvider.GetUtcNow();

        recommendation.Status = normalizedStatus;
        recommendation.UpdatedAt = now;
        recommendation.ConcurrencyVersion++;

        var statusEvent = new InterventionEvent
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            RecommendationId = recommendation.Id,
            SubscriptionId = null,
            ActorUserId = command.ActorUserId,
            EventType = InterventionRecommendationStatuses.GetTransitionEventType(normalizedStatus),
            Channel = InterventionEventChannels.System,
            Notes = normalizedNotes,
            EventPayload = JsonSerializer.Serialize(
                new StatusTransitionEventPayload(
                    PreviousStatus: previousStatus,
                    NewStatus: normalizedStatus),
                SerializerOptions),
            OccurredAt = now,
            CreatedAt = now
        };

        return await SaveRecommendationUpdateAsync(recommendation, statusEvent, tenantId, cancellationToken);
    }

    private async Task<UpdateRecommendationResult> SaveRecommendationUpdateAsync(
        InterventionRecommendation recommendation,
        InterventionEvent lifecycleEvent,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        dbContext.InterventionEvents.Add(lifecycleEvent);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            logger.LogWarning(
                ex,
                "Concurrency conflict while updating recommendation {RecommendationId} for tenant {TenantId}.",
                recommendation.Id,
                tenantId);

            dbContext.Entry(lifecycleEvent).State = EntityState.Detached;
            dbContext.Entry(recommendation).State = EntityState.Detached;

            return new UpdateRecommendationResult(
                Succeeded: false,
                FailureReason: UpdateRecommendationFailureReason.ConcurrencyConflict,
                ErrorMessage: "The intervention recommendation was modified by another request. Reload and retry.",
                RecommendationId: recommendation.Id);
        }

        return new UpdateRecommendationResult(
            Succeeded: true,
            FailureReason: UpdateRecommendationFailureReason.None,
            ErrorMessage: null,
            RecommendationId: recommendation.Id);
    }

    private async Task<List<Guid>> GetExistingRecommendationPredictionIdsAsync(
        Guid predictionRunId,
        string ruleCode,
        CancellationToken cancellationToken)
    {
        return await (
                from r in dbContext.InterventionRecommendations.AsNoTracking()
                join p in dbContext.ChurnPredictions.AsNoTracking()
                    on new { r.TenantId, r.ChurnPredictionId }
                    equals new { p.TenantId, ChurnPredictionId = p.Id }
                where p.PredictionRunId == predictionRunId && r.RuleCode == ruleCode
                select r.ChurnPredictionId)
            .ToListAsync(cancellationToken);
    }

    private static GenerateTopKRecommendationsResult EvaluateExistingRecommendations(
        Guid predictionRunId,
        TopKSelectionResult selection,
        IReadOnlyList<Guid> existingPredictionIds,
        HashSet<Guid> expectedPredictionIds)
    {
        var matchesExactly = existingPredictionIds.Count == expectedPredictionIds.Count
                             && existingPredictionIds.ToHashSet().SetEquals(expectedPredictionIds);

        if (!matchesExactly)
        {
            return new GenerateTopKRecommendationsResult(
                Succeeded: false,
                FailureReason: GenerateTopKRecommendationsFailureReason.ExistingRecommendationsMismatch,
                ErrorMessage: $"Existing recommendations for rule '{selection.RuleCode}' do not match the expected Top-{selection.CapacityPct}% selection.",
                Response: null);
        }

        return new GenerateTopKRecommendationsResult(
            Succeeded: true,
            FailureReason: GenerateTopKRecommendationsFailureReason.None,
            ErrorMessage: null,
            Response: new GenerateTopKRecommendationsResponseDto(
                PredictionRunId: predictionRunId,
                CapacityPct: selection.CapacityPct,
                RuleCode: selection.RuleCode!,
                TotalScored: selection.TotalScored,
                SelectedCount: selection.SelectedCount,
                CreatedCount: 0,
                AlreadyGenerated: true,
                CutoffProbability: selection.CutoffProbability));
    }

    private async Task<InterventionRecommendation?> FindTrackedRecommendationAsync(
        Guid predictionRunId,
        Guid recommendationId,
        CancellationToken cancellationToken)
    {
        return await dbContext.InterventionRecommendations
            .Where(r => r.Id == recommendationId
                        && dbContext.ChurnPredictions.Any(
                            p => p.Id == r.ChurnPredictionId
                                 && p.TenantId == r.TenantId
                                 && p.PredictionRunId == predictionRunId))
            .SingleOrDefaultAsync(cancellationToken);
    }

    private void DetachPendingRecommendationWrites()
    {
        var pending = dbContext.ChangeTracker
            .Entries()
            .Where(e => e.State == EntityState.Added
                        && (e.Entity is InterventionRecommendation || e.Entity is InterventionEvent))
            .ToList();

        foreach (var entry in pending)
        {
            entry.State = EntityState.Detached;
        }
    }

    private static string? NormalizeNotes(string? rawNotes, out bool isValid)
    {
        if (string.IsNullOrWhiteSpace(rawNotes))
        {
            isValid = true;
            return null;
        }

        var trimmed = rawNotes.Trim();
        if (trimmed.Length > MaxNotesLength)
        {
            isValid = false;
            return null;
        }

        isValid = true;
        return trimmed;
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

        return runInfo is not null && IsOperationalRun(runInfo.RunType, runInfo.ValidationStatus);
    }

    private static bool IsOperationalRun(string runType, string validationStatus) =>
        !string.Equals(runType, PredictionRunExecutionService.HistoricalDemoRunType, StringComparison.Ordinal)
        && ModelValidationStatuses.IsPromotionEligible(validationStatus);

    private Guid EnsureActiveTenant()
    {
        if (tenantContext.TenantId is not Guid tenantId || tenantId == Guid.Empty)
        {
            throw new InvalidOperationException("An active tenant context is required.");
        }

        return tenantId;
    }

    private sealed record CreatedEventPayload(
        [property: JsonPropertyName("rule_code")] string RuleCode,
        [property: JsonPropertyName("capacity_pct")] int CapacityPct,
        [property: JsonPropertyName("priority_rank")] int PriorityRank);

    private sealed record AssignedEventPayload(
        [property: JsonPropertyName("previous_assigned_to_user_id")] Guid? PreviousAssignedToUserId,
        [property: JsonPropertyName("assigned_to_user_id")] Guid? AssignedToUserId);

    private sealed record StatusTransitionEventPayload(
        [property: JsonPropertyName("previous_status")] string PreviousStatus,
        [property: JsonPropertyName("new_status")] string NewStatus);
}
