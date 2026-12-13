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

        var joinedQuery =
            from p in dbContext.ChurnPredictions.AsNoTracking()
            join s in dbContext.Subscriptions.AsNoTracking()
                on new { p.TenantId, p.SubscriptionId }
                equals new { s.TenantId, SubscriptionId = s.Id }
            join a in dbContext.Accounts.AsNoTracking()
                on new { s.TenantId, s.AccountId }
                equals new { a.TenantId, AccountId = a.Id }
            where p.PredictionRunId == query.PredictionRunId
            select new { Prediction = p, Subscription = s, Account = a };

        if (query.MinProbability.HasValue)
        {
            var minProbability = query.MinProbability.Value;
            joinedQuery = joinedQuery.Where(x => x.Prediction.ChurnProbability >= minProbability);
        }

        if (query.MaxProbability.HasValue)
        {
            var maxProbability = query.MaxProbability.Value;
            joinedQuery = joinedQuery.Where(x => x.Prediction.ChurnProbability <= maxProbability);
        }

        var normalizedSearch = string.IsNullOrWhiteSpace(query.Search)
            ? null
            : query.Search.Trim().ToLowerInvariant();

        if (normalizedSearch is not null)
        {
            joinedQuery = joinedQuery.Where(x =>
                x.Account.ExternalAccountId.ToLower().Contains(normalizedSearch) ||
                (x.Account.AccountName != null && x.Account.AccountName.ToLower().Contains(normalizedSearch)) ||
                x.Account.Segment.ToLower().Contains(normalizedSearch) ||
                (x.Account.Region != null && x.Account.Region.ToLower().Contains(normalizedSearch)) ||
                x.Subscription.ExternalSubscriptionId.ToLower().Contains(normalizedSearch) ||
                x.Subscription.PlanName.ToLower().Contains(normalizedSearch) ||
                x.Subscription.Status.ToLower().Contains(normalizedSearch));
        }

        var totalCount = await joinedQuery.CountAsync(cancellationToken);
        var offset = (long)(page - 1) * pageSize;

        if (offset >= totalCount)
        {
            return new PagedResult<ChurnPredictionDto>([], page, pageSize, totalCount);
        }

        var sortBy = string.IsNullOrWhiteSpace(query.SortBy)
            ? ChurnPredictionSortFields.Rank
            : query.SortBy.Trim();

        var sortDirection = string.IsNullOrWhiteSpace(query.SortDirection)
            ? GetDefaultSortDirection(sortBy)
            : query.SortDirection.Trim();

        var isDescending = string.Equals(
            sortDirection,
            ChurnPredictionSortDirections.Desc,
            StringComparison.Ordinal);

        var orderedQuery = sortBy switch
        {
            ChurnPredictionSortFields.ChurnProbability => isDescending
                ? joinedQuery
                    .OrderByDescending(x => x.Prediction.ChurnProbability)
                    .ThenBy(x => x.Prediction.RankPosition)
                    .ThenBy(x => x.Prediction.Id)
                : joinedQuery
                    .OrderBy(x => x.Prediction.ChurnProbability)
                    .ThenBy(x => x.Prediction.RankPosition)
                    .ThenBy(x => x.Prediction.Id),
            ChurnPredictionSortFields.Mrr => isDescending
                ? joinedQuery
                    .OrderByDescending(x => x.Subscription.MrrAmount)
                    .ThenBy(x => x.Prediction.RankPosition)
                    .ThenBy(x => x.Prediction.Id)
                : joinedQuery
                    .OrderBy(x => x.Subscription.MrrAmount)
                    .ThenBy(x => x.Prediction.RankPosition)
                    .ThenBy(x => x.Prediction.Id),
            ChurnPredictionSortFields.ScoredAt => isDescending
                ? joinedQuery
                    .OrderByDescending(x => x.Prediction.ScoredAt)
                    .ThenBy(x => x.Prediction.RankPosition)
                    .ThenBy(x => x.Prediction.Id)
                : joinedQuery
                    .OrderBy(x => x.Prediction.ScoredAt)
                    .ThenBy(x => x.Prediction.RankPosition)
                    .ThenBy(x => x.Prediction.Id),
            _ => isDescending
                ? joinedQuery
                    .OrderByDescending(x => x.Prediction.RankPosition)
                    .ThenBy(x => x.Prediction.Id)
                : joinedQuery
                    .OrderBy(x => x.Prediction.RankPosition)
                    .ThenBy(x => x.Prediction.Id)
        };

        var items = await orderedQuery
            .Select(x => new ChurnPredictionDto(
                x.Prediction.Id,
                x.Prediction.TenantId,
                x.Prediction.PredictionRunId,
                x.Prediction.SubscriptionId,
                x.Prediction.ChurnProbability,
                x.Prediction.RankPosition,
                x.Prediction.ScoredAt,
                x.Prediction.CreatedAt,
                new ChurnPredictionSubscriptionSummaryDto(
                    x.Subscription.Id,
                    x.Subscription.ExternalSubscriptionId,
                    x.Subscription.PlanName,
                    x.Subscription.Status,
                    x.Subscription.MrrAmount,
                    x.Subscription.Seats,
                    x.Subscription.SubscriptionStartDate,
                    x.Subscription.SubscriptionEndDate,
                    new ChurnPredictionAccountSummaryDto(
                        x.Account.Id,
                        x.Account.ExternalAccountId,
                        x.Account.AccountName,
                        x.Account.Segment,
                        x.Account.Region))))
            .Skip((int)offset)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<ChurnPredictionDto>(items, page, pageSize, totalCount);
    }

    private static string GetDefaultSortDirection(string sortBy) => sortBy switch
    {
        ChurnPredictionSortFields.ChurnProbability => ChurnPredictionSortDirections.Desc,
        ChurnPredictionSortFields.Mrr => ChurnPredictionSortDirections.Desc,
        ChurnPredictionSortFields.ScoredAt => ChurnPredictionSortDirections.Desc,
        _ => ChurnPredictionSortDirections.Asc
    };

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
