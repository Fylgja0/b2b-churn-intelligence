using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.PredictionRuns;
using Microsoft.EntityFrameworkCore;

namespace ChurnIntelligence.Infrastructure.Interventions;

public sealed class DemoInterventionPreviewService(
    AppDbContext dbContext,
    ITenantContext tenantContext) : IDemoInterventionPreviewService
{
    private const string CompletedStatus = "completed";

    public async Task<DemoRecommendationPreviewResult> PreviewTopKAsync(
        Guid predictionRunId,
        int capacityPct,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        if (!InterventionRecommendationRuleCodes.IsSupportedTopKCapacity(capacityPct))
        {
            return Failure(
                DemoRecommendationPreviewFailureReason.InvalidCapacity,
                "CapacityPct must be one of: 5, 10, 15, 20.");
        }

        var run = await (
            from predictionRun in dbContext.PredictionRuns.AsNoTracking()
            join modelVersion in dbContext.ModelVersions.AsNoTracking()
                on predictionRun.ModelVersionId equals modelVersion.Id
            where predictionRun.Id == predictionRunId
            select new
            {
                predictionRun.Id,
                predictionRun.RunType,
                predictionRun.Status,
                predictionRun.TotalScored,
                RunObservationDate = predictionRun.ObservationDate,
                ModelVersion = modelVersion.Version,
                modelVersion.ObservationDate,
                modelVersion.DatasetCutoffDate,
                modelVersion.ValidationStatus
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (run is null)
        {
            return Failure(
                DemoRecommendationPreviewFailureReason.PredictionRunNotFound,
                "Prediction run was not found in the active tenant.");
        }

        if (!string.Equals(run.RunType, PredictionRunExecutionService.HistoricalDemoRunType, StringComparison.Ordinal))
        {
            return Failure(
                DemoRecommendationPreviewFailureReason.NotHistoricalDemoRun,
                "Read-only recommendation preview is only available for historical_demo prediction runs. Use operational recommendation generation for validated runs.");
        }

        if (!string.Equals(run.Status, CompletedStatus, StringComparison.Ordinal))
        {
            return Failure(
                DemoRecommendationPreviewFailureReason.PredictionRunNotCompleted,
                $"Demo recommendations can only be previewed for completed prediction runs (current status: '{run.Status}').");
        }

        if (run.TotalScored <= 0)
        {
            return Failure(
                DemoRecommendationPreviewFailureReason.EmptyScoredRun,
                "Cannot preview recommendations for a prediction run with zero scored predictions.");
        }

        var predictionRows = await (
            from prediction in dbContext.ChurnPredictions.AsNoTracking()
            join subscription in dbContext.Subscriptions.AsNoTracking()
                on new { prediction.TenantId, SubscriptionId = prediction.SubscriptionId }
                equals new { subscription.TenantId, SubscriptionId = subscription.Id }
            join account in dbContext.Accounts.AsNoTracking()
                on new { subscription.TenantId, AccountId = subscription.AccountId }
                equals new { account.TenantId, AccountId = account.Id }
            where prediction.PredictionRunId == predictionRunId
            select new
            {
                prediction.Id,
                prediction.SubscriptionId,
                prediction.RankPosition,
                prediction.ChurnProbability,
                subscription.ExternalSubscriptionId,
                subscription.AccountId,
                account.ExternalAccountId,
                account.AccountName,
                account.Segment,
                account.Region,
                subscription.PlanName,
                subscription.MrrAmount,
                subscription.Seats,
                subscription.SubscriptionStartDate
            })
            .ToListAsync(cancellationToken);

        var candidates = predictionRows
            .Select(p => new TopKPredictionCandidate(p.Id, p.ChurnProbability, p.RankPosition))
            .ToList();

        var selection = TopKDecisionEngine.Select(run.TotalScored, capacityPct, candidates);
        if (!selection.Succeeded || string.IsNullOrWhiteSpace(selection.RuleCode))
        {
            return Failure(
                DemoRecommendationPreviewFailureReason.DataIntegrityViolation,
                selection.ErrorMessage ?? "Prediction run data failed Top-K ranking integrity checks.");
        }

        var rowByPredictionId = predictionRows.ToDictionary(r => r.Id);
        var effectiveObservationDate = run.RunObservationDate != default
            ? run.RunObservationDate
            : run.ObservationDate;

        var items = new List<DemoRecommendationPreviewItemDto>(selection.SelectedPredictions.Count);
        var distinctTypes = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < selection.SelectedPredictions.Count; i++)
        {
            var selected = selection.SelectedPredictions[i];
            var row = rowByPredictionId[selected.PredictionId];
            var tenureDays = InterventionRecommendationRuleEngine.ComputeTenureDays(
                effectiveObservationDate,
                row.SubscriptionStartDate);

            var decision = InterventionRecommendationRuleEngine.Evaluate(
                new InterventionRecommendationInput(
                    ChurnProbability: row.ChurnProbability,
                    Segment: row.Segment,
                    MrrAmount: row.MrrAmount,
                    PlanName: row.PlanName,
                    Seats: row.Seats,
                    Region: row.Region,
                    SubscriptionTenureDays: tenureDays));

            distinctTypes.Add(decision.RecommendationType);

            items.Add(new DemoRecommendationPreviewItemDto(
                PriorityRank: i + 1,
                ChurnPredictionId: row.Id,
                SubscriptionId: row.SubscriptionId,
                ExternalSubscriptionId: row.ExternalSubscriptionId,
                AccountId: row.AccountId,
                ExternalAccountId: row.ExternalAccountId,
                AccountName: row.AccountName,
                AccountSegment: row.Segment,
                AccountRegion: row.Region,
                PlanName: row.PlanName,
                MrrAmount: row.MrrAmount,
                Seats: row.Seats,
                ChurnProbability: row.ChurnProbability,
                RecommendationType: decision.RecommendationType,
                RuleCode: selection.RuleCode,
                IsReadOnlyPreview: true,
                MatchedRuleCode: decision.MatchedRuleCode,
                PriorityLevel: decision.PriorityLevel,
                RecommendationTitle: decision.TitleTr,
                RecommendationReason: decision.ReasonTr,
                SuggestedAction: decision.SuggestedActionTr));
        }

        var summaryRecommendationType = distinctTypes.Count == 1
            ? distinctTypes.First()
            : InterventionRecommendationTypes.RuleBasedMixed;

        return new DemoRecommendationPreviewResult(
            Succeeded: true,
            FailureReason: null,
            ErrorMessage: null,
            Response: new DemoRecommendationPreviewDto(
                PredictionRunId: run.Id,
                IsPreviewOnly: true,
                IsDemo: true,
                RunType: run.RunType,
                ModelVersion: run.ModelVersion,
                ObservationDate: run.ObservationDate,
                DatasetCutoffDate: run.DatasetCutoffDate,
                ValidationStatus: run.ValidationStatus,
                PolicyName: InterventionRecommendationRuleCodes.TopKPolicyName,
                PolicyVersion: InterventionRecommendationRuleCodes.TopKPolicyVersion,
                RuleCode: selection.RuleCode,
                CapacityPct: selection.CapacityPct,
                TotalScored: selection.TotalScored,
                SelectedCount: selection.SelectedCount,
                CutoffProbability: selection.CutoffProbability,
                RecommendationType: summaryRecommendationType,
                Items: items));
    }

    private void EnsureActiveTenant()
    {
        if (tenantContext.TenantId is null || tenantContext.TenantId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "An active tenant context is required for demo intervention recommendation preview.");
        }
    }

    private static DemoRecommendationPreviewResult Failure(
        DemoRecommendationPreviewFailureReason reason,
        string errorMessage)
    {
        return new DemoRecommendationPreviewResult(
            Succeeded: false,
            FailureReason: reason,
            ErrorMessage: errorMessage,
            Response: null);
    }
}
