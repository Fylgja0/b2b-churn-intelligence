using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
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

        var runExists = await dbContext.PredictionRuns
            .AsNoTracking()
            .AnyAsync(r => r.Id == query.PredictionRunId, cancellationToken);

        if (!runExists)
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

        var items = await (
                from x in baseQuery
                join s in dbContext.Subscriptions.AsNoTracking()
                    on new { x.Prediction.TenantId, x.Prediction.SubscriptionId }
                    equals new { s.TenantId, SubscriptionId = s.Id }
                join a in dbContext.Accounts.AsNoTracking()
                    on new { s.TenantId, s.AccountId }
                    equals new { a.TenantId, AccountId = a.Id }
                orderby x.Recommendation.PriorityRank ascending, x.Recommendation.Id ascending
                select new InterventionRecommendationDto(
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
                    new InterventionRecommendationPredictionSummaryDto(
                        x.Prediction.Id,
                        x.Prediction.PredictionRunId,
                        x.Prediction.ChurnProbability,
                        x.Prediction.RankPosition,
                        new InterventionRecommendationSubscriptionSummaryDto(
                            s.Id,
                            s.ExternalSubscriptionId,
                            s.PlanName,
                            s.Status,
                            s.MrrAmount,
                            s.Seats,
                            s.SubscriptionStartDate,
                            s.SubscriptionEndDate,
                            new InterventionRecommendationAccountSummaryDto(
                                a.Id,
                                a.ExternalAccountId,
                                a.AccountName,
                                a.Segment,
                                a.Region)))))
            .Skip((int)offset)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<InterventionRecommendationDto>(items, page, pageSize, totalCount);
    }

    public async Task<InterventionRecommendationDto?> GetByIdAsync(
        Guid predictionRunId,
        Guid recommendationId,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        return await (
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
                select new InterventionRecommendationDto(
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
                    new InterventionRecommendationPredictionSummaryDto(
                        p.Id,
                        p.PredictionRunId,
                        p.ChurnProbability,
                        p.RankPosition,
                        new InterventionRecommendationSubscriptionSummaryDto(
                            s.Id,
                            s.ExternalSubscriptionId,
                            s.PlanName,
                            s.Status,
                            s.MrrAmount,
                            s.Seats,
                            s.SubscriptionStartDate,
                            s.SubscriptionEndDate,
                            new InterventionRecommendationAccountSummaryDto(
                                a.Id,
                                a.ExternalAccountId,
                                a.AccountName,
                                a.Segment,
                                a.Region)))))
            .SingleOrDefaultAsync(cancellationToken);
    }

    private void EnsureActiveTenant()
    {
        if (tenantContext.TenantId is not Guid tenantId || tenantId == Guid.Empty)
        {
            throw new InvalidOperationException("An active tenant context is required.");
        }
    }
}
