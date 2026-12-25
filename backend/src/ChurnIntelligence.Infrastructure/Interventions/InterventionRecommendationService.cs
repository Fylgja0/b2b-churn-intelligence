using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChurnIntelligence.Infrastructure.Interventions;

public sealed class InterventionRecommendationService(
    AppDbContext dbContext,
    ITenantContext tenantContext) : IInterventionRecommendationService
{
    public async Task<PagedResult<InterventionRecommendationDto>?> ListByRunAsync(
        ListInterventionRecommendationsQuery query,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var runInfo = await dbContext.PredictionRuns
            .AsNoTracking()
            .Where(r => r.Id == query.PredictionRunId)
            .Select(r => new { r.Id, r.ObservationDate })
            .SingleOrDefaultAsync(cancellationToken);

        if (runInfo is null)
        {
            return null;
        }

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var baseQuery =
            from r in dbContext.InterventionRecommendations.AsNoTracking()
            join p in dbContext.ChurnPredictions.AsNoTracking()
                on new { r.TenantId, r.ChurnPredictionId }
                equals new { p.TenantId, ChurnPredictionId = p.Id }
            where p.PredictionRunId == query.PredictionRunId
            select new { Recommendation = r, Prediction = p };

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var status = query.Status.Trim();
            baseQuery = baseQuery.Where(x => x.Recommendation.Status == status);
        }

        var totalCount = await baseQuery.CountAsync(cancellationToken);
        var offset = (long)(page - 1) * pageSize;

        if (offset >= totalCount)
        {
            return new PagedResult<InterventionRecommendationDto>([], page, pageSize, totalCount);
        }

        var rows = await (
                from x in baseQuery
                join s in dbContext.Subscriptions.AsNoTracking()
                    on new { x.Prediction.TenantId, x.Prediction.SubscriptionId }
                    equals new { s.TenantId, SubscriptionId = s.Id }
                join a in dbContext.Accounts.AsNoTracking()
                    on new { s.TenantId, s.AccountId }
                    equals new { a.TenantId, AccountId = a.Id }
                orderby x.Recommendation.PriorityRank ascending, x.Recommendation.Id ascending
                select new RecommendationProjectionRow(
                    x.Recommendation.Id,
                    x.Recommendation.TenantId,
                    x.Recommendation.ChurnPredictionId,
                    x.Recommendation.AssignedToUserId,
                    x.Recommendation.RecommendationType,
                    x.Recommendation.RuleCode,
                    x.Recommendation.PriorityRank,
                    x.Recommendation.TopKCutoffPct,
                    x.Recommendation.Status,
                    x.Recommendation.RuleContext,
                    x.Recommendation.RecommendedAt,
                    x.Recommendation.UpdatedAt,
                    x.Prediction.Id,
                    x.Prediction.PredictionRunId,
                    x.Prediction.ChurnProbability,
                    x.Prediction.RankPosition,
                    s.Id,
                    s.ExternalSubscriptionId,
                    s.PlanName,
                    s.Status,
                    s.MrrAmount,
                    s.Seats,
                    s.SubscriptionStartDate,
                    s.SubscriptionEndDate,
                    a.Id,
                    a.ExternalAccountId,
                    a.AccountName,
                    a.Segment,
                    a.Region))
            .Skip((int)offset)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var items = rows.Select(row => MapToDto(row, runInfo.ObservationDate)).ToList();
        return new PagedResult<InterventionRecommendationDto>(items, page, pageSize, totalCount);
    }

    public async Task<InterventionRecommendationDto?> GetByIdAsync(
        Guid predictionRunId,
        Guid recommendationId,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var runInfo = await dbContext.PredictionRuns
            .AsNoTracking()
            .Where(r => r.Id == predictionRunId)
            .Select(r => new { r.Id, r.ObservationDate })
            .SingleOrDefaultAsync(cancellationToken);

        if (runInfo is null)
        {
            return null;
        }

        var row = await (
                from r in dbContext.InterventionRecommendations.AsNoTracking()
                join p in dbContext.ChurnPredictions.AsNoTracking()
                    on new { r.TenantId, r.ChurnPredictionId }
                    equals new { p.TenantId, ChurnPredictionId = p.Id }
                join s in dbContext.Subscriptions.AsNoTracking()
                    on new { p.TenantId, p.SubscriptionId }
                    equals new { s.TenantId, SubscriptionId = s.Id }
                join a in dbContext.Accounts.AsNoTracking()
                    on new { s.TenantId, s.AccountId }
                    equals new { a.TenantId, AccountId = a.Id }
                where p.PredictionRunId == predictionRunId && r.Id == recommendationId
                select new RecommendationProjectionRow(
                    r.Id,
                    r.TenantId,
                    r.ChurnPredictionId,
                    r.AssignedToUserId,
                    r.RecommendationType,
                    r.RuleCode,
                    r.PriorityRank,
                    r.TopKCutoffPct,
                    r.Status,
                    r.RuleContext,
                    r.RecommendedAt,
                    r.UpdatedAt,
                    p.Id,
                    p.PredictionRunId,
                    p.ChurnProbability,
                    p.RankPosition,
                    s.Id,
                    s.ExternalSubscriptionId,
                    s.PlanName,
                    s.Status,
                    s.MrrAmount,
                    s.Seats,
                    s.SubscriptionStartDate,
                    s.SubscriptionEndDate,
                    a.Id,
                    a.ExternalAccountId,
                    a.AccountName,
                    a.Segment,
                    a.Region))
            .SingleOrDefaultAsync(cancellationToken);

        return row is null ? null : MapToDto(row, runInfo.ObservationDate);
    }

    private static InterventionRecommendationDto MapToDto(
        RecommendationProjectionRow row,
        DateOnly observationDate)
    {
        var tenureDays = observationDate != default
            ? InterventionRecommendationRuleEngine.ComputeTenureDays(observationDate, row.SubscriptionStartDate)
            : null;

        var explanation = InterventionRuleContextCodec.ResolveExplanation(
            row.RuleContext,
            row.RecommendationType,
            new InterventionRecommendationInput(
                ChurnProbability: row.ChurnProbability,
                Segment: row.AccountSegment,
                MrrAmount: row.MrrAmount,
                PlanName: row.PlanName,
                Seats: row.Seats,
                Region: row.AccountRegion,
                SubscriptionTenureDays: tenureDays));

        return new InterventionRecommendationDto(
            Id: row.Id,
            TenantId: row.TenantId,
            ChurnPredictionId: row.ChurnPredictionId,
            AssignedToUserId: row.AssignedToUserId,
            RecommendationType: row.RecommendationType,
            RuleCode: row.RuleCode,
            PriorityRank: row.PriorityRank,
            TopKCutoffPct: row.TopKCutoffPct,
            Status: row.Status,
            RuleContext: row.RuleContext,
            RecommendedAt: row.RecommendedAt,
            UpdatedAt: row.UpdatedAt,
            Prediction: new InterventionRecommendationPredictionSummaryDto(
                row.PredictionId,
                row.PredictionRunId,
                row.ChurnProbability,
                row.RankPosition,
                new InterventionRecommendationSubscriptionSummaryDto(
                    row.SubscriptionId,
                    row.ExternalSubscriptionId,
                    row.PlanName,
                    row.SubscriptionStatus,
                    row.MrrAmount,
                    row.Seats,
                    row.SubscriptionStartDate,
                    row.SubscriptionEndDate,
                    new InterventionRecommendationAccountSummaryDto(
                        row.AccountId,
                        row.ExternalAccountId,
                        row.AccountName,
                        row.AccountSegment,
                        row.AccountRegion))),
            MatchedRuleCode: explanation.MatchedRuleCode,
            PriorityLevel: explanation.PriorityLevel,
            RecommendationTitle: explanation.TitleTr,
            RecommendationReason: explanation.ReasonTr,
            SuggestedAction: explanation.SuggestedActionTr);
    }

    private void EnsureActiveTenant()
    {
        if (tenantContext.TenantId is not Guid tenantId || tenantId == Guid.Empty)
        {
            throw new InvalidOperationException("An active tenant context is required.");
        }
    }

    private sealed record RecommendationProjectionRow(
        Guid Id,
        Guid TenantId,
        Guid ChurnPredictionId,
        Guid? AssignedToUserId,
        string RecommendationType,
        string RuleCode,
        int PriorityRank,
        decimal? TopKCutoffPct,
        string Status,
        string? RuleContext,
        DateTimeOffset RecommendedAt,
        DateTimeOffset UpdatedAt,
        Guid PredictionId,
        Guid PredictionRunId,
        decimal ChurnProbability,
        int RankPosition,
        Guid SubscriptionId,
        string ExternalSubscriptionId,
        string PlanName,
        string SubscriptionStatus,
        decimal MrrAmount,
        int? Seats,
        DateOnly SubscriptionStartDate,
        DateOnly? SubscriptionEndDate,
        Guid AccountId,
        string ExternalAccountId,
        string? AccountName,
        string AccountSegment,
        string? AccountRegion);
}
