using ChurnIntelligence.Application.Abstractions.Dashboard;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChurnIntelligence.Infrastructure.Dashboard;

public sealed class DashboardService(
    AppDbContext dbContext,
    ITenantContext tenantContext) : IDashboardService
{
    private const int RecentItemsLimit = 5;

    public async Task<DashboardSummaryDto> GetSummaryAsync(
        CancellationToken cancellationToken = default)
    {
        var tenantId = tenantContext.TenantId;
        if (!tenantId.HasValue || tenantId.Value == Guid.Empty)
        {
            throw new InvalidOperationException("Active tenant context is required to load dashboard summary.");
        }

        var totalAccounts = await dbContext.Accounts
            .AsNoTracking()
            .CountAsync(cancellationToken);

        var activeSubscriptions = await dbContext.Subscriptions
            .AsNoTracking()
            .CountAsync(s => s.Status == SubscriptionStatuses.Active, cancellationToken);

        var totalPredictionRuns = await dbContext.PredictionRuns
            .AsNoTracking()
            .CountAsync(cancellationToken);

        var completedPredictionRuns = await dbContext.PredictionRuns
            .AsNoTracking()
            .CountAsync(r => r.Status == "completed", cancellationToken);

        var openInterventions = await dbContext.InterventionRecommendations
            .AsNoTracking()
            .CountAsync(
                r => r.Status == InterventionRecommendationStatuses.Pending ||
                     r.Status == InterventionRecommendationStatuses.InProgress,
                cancellationToken);

        var recentPredictionRuns = await (
            from run in dbContext.PredictionRuns.AsNoTracking()
            join model in dbContext.ModelVersions.AsNoTracking()
                on run.ModelVersionId equals model.Id
            orderby run.CreatedAt descending, run.Id descending
            select new DashboardRecentRunDto(
                run.Id,
                run.RunType,
                run.ObservationDate,
                run.Status,
                run.TotalScored,
                model.Version,
                model.ModelName,
                run.CreatedAt,
                run.CompletedAt))
            .Take(RecentItemsLimit)
            .ToListAsync(cancellationToken);

        var recentOpenInterventions = await (
            from rec in dbContext.InterventionRecommendations.AsNoTracking()
            join pred in dbContext.ChurnPredictions.AsNoTracking()
                on rec.ChurnPredictionId equals pred.Id
            join sub in dbContext.Subscriptions.AsNoTracking()
                on pred.SubscriptionId equals sub.Id
            join account in dbContext.Accounts.AsNoTracking()
                on sub.AccountId equals account.Id
            where rec.Status == InterventionRecommendationStatuses.Pending ||
                  rec.Status == InterventionRecommendationStatuses.InProgress
            orderby rec.RecommendedAt descending, rec.PriorityRank ascending, rec.Id ascending
            select new DashboardOpenInterventionDto(
                rec.Id,
                pred.PredictionRunId,
                account.Id,
                account.AccountName != null && account.AccountName != string.Empty
                    ? account.AccountName
                    : account.ExternalAccountId,
                account.Segment,
                rec.RecommendationType,
                rec.RuleCode,
                rec.PriorityRank,
                rec.Status,
                rec.RecommendedAt))
            .Take(RecentItemsLimit)
            .ToListAsync(cancellationToken);

        return new DashboardSummaryDto(
            TenantId: tenantId.Value,
            TotalAccounts: totalAccounts,
            ActiveSubscriptions: activeSubscriptions,
            TotalPredictionRuns: totalPredictionRuns,
            CompletedPredictionRuns: completedPredictionRuns,
            OpenInterventions: openInterventions,
            RecentPredictionRuns: recentPredictionRuns,
            RecentOpenInterventions: recentOpenInterventions);
    }
}
