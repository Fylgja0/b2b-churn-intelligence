using ChurnIntelligence.Application.Abstractions.ChurnPredictions;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChurnIntelligence.Infrastructure.ChurnPredictions;

public sealed class ChurnPredictionService(
    AppDbContext dbContext,
    ITenantContext tenantContext) : IChurnPredictionService
{
    public async Task<PagedResult<ChurnPredictionDto>?> ListByRunAsync(
        ListChurnPredictionsQuery query,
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

        var predictionsQuery = dbContext.ChurnPredictions
            .AsNoTracking()
            .Where(p => p.PredictionRunId == query.PredictionRunId);

        var totalCount = await predictionsQuery.CountAsync(cancellationToken);
        var offset = (long)(page - 1) * pageSize;

        if (offset >= totalCount)
        {
            return new PagedResult<ChurnPredictionDto>([], page, pageSize, totalCount);
        }

        var items = await (
                from p in predictionsQuery
                join s in dbContext.Subscriptions.AsNoTracking()
                    on new { p.TenantId, p.SubscriptionId }
                    equals new { s.TenantId, SubscriptionId = s.Id }
                join a in dbContext.Accounts.AsNoTracking()
                    on new { s.TenantId, s.AccountId }
                    equals new { a.TenantId, AccountId = a.Id }
                orderby p.RankPosition ascending, p.Id ascending
                select new ChurnPredictionDto(
                    p.Id,
                    p.TenantId,
                    p.PredictionRunId,
                    p.SubscriptionId,
                    p.ChurnProbability,
                    p.RankPosition,
                    p.ScoredAt,
                    p.CreatedAt,
                    new ChurnPredictionSubscriptionSummaryDto(
                        s.Id,
                        s.ExternalSubscriptionId,
                        s.PlanName,
                        s.Status,
                        s.MrrAmount,
                        s.Seats,
                        s.SubscriptionStartDate,
                        s.SubscriptionEndDate,
                        new ChurnPredictionAccountSummaryDto(
                            a.Id,
                            a.ExternalAccountId,
                            a.AccountName,
                            a.Segment,
                            a.Region))))
            .Skip((int)offset)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<ChurnPredictionDto>(items, page, pageSize, totalCount);
    }

    public async Task<ChurnPredictionDto?> GetByIdAsync(
        Guid predictionRunId,
        Guid predictionId,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        return await (
                from p in dbContext.ChurnPredictions.AsNoTracking()
                join s in dbContext.Subscriptions.AsNoTracking()
                    on new { p.TenantId, p.SubscriptionId }
                    equals new { s.TenantId, SubscriptionId = s.Id }
                join a in dbContext.Accounts.AsNoTracking()
                    on new { s.TenantId, s.AccountId }
                    equals new { a.TenantId, AccountId = a.Id }
                where p.PredictionRunId == predictionRunId && p.Id == predictionId
                select new ChurnPredictionDto(
                    p.Id,
                    p.TenantId,
                    p.PredictionRunId,
                    p.SubscriptionId,
                    p.ChurnProbability,
                    p.RankPosition,
                    p.ScoredAt,
                    p.CreatedAt,
                    new ChurnPredictionSubscriptionSummaryDto(
                        s.Id,
                        s.ExternalSubscriptionId,
                        s.PlanName,
                        s.Status,
                        s.MrrAmount,
                        s.Seats,
                        s.SubscriptionStartDate,
                        s.SubscriptionEndDate,
                        new ChurnPredictionAccountSummaryDto(
                            a.Id,
                            a.ExternalAccountId,
                            a.AccountName,
                            a.Segment,
                            a.Region))))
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
