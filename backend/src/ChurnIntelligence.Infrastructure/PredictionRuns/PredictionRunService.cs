using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChurnIntelligence.Infrastructure.PredictionRuns;

public sealed class PredictionRunService(
    AppDbContext dbContext,
    ITenantContext tenantContext) : IPredictionRunService
{
    public async Task<PagedResult<PredictionRunDto>> ListAsync(
        ListPredictionRunsQuery query,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var runsQuery = dbContext.PredictionRuns.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var status = query.Status.Trim();
            runsQuery = runsQuery.Where(r => r.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(query.RunType))
        {
            var runType = query.RunType.Trim();
            runsQuery = runsQuery.Where(r => r.RunType == runType);
        }

        if (query.ModelVersionId is Guid modelVersionId && modelVersionId != Guid.Empty)
        {
            runsQuery = runsQuery.Where(r => r.ModelVersionId == modelVersionId);
        }

        var totalCount = await runsQuery.CountAsync(cancellationToken);
        var offset = (long)(page - 1) * pageSize;

        if (offset >= totalCount)
        {
            return new PagedResult<PredictionRunDto>([], page, pageSize, totalCount);
        }

        var items = await (
                from run in runsQuery
                join mv in dbContext.ModelVersions.AsNoTracking()
                    on run.ModelVersionId equals mv.Id
                orderby run.CreatedAt descending, run.Id ascending
                select new PredictionRunDto(
                    run.Id,
                    run.TenantId,
                    run.ModelVersionId,
                    new PredictionRunModelVersionSummaryDto(
                        mv.Version,
                        mv.ModelName,
                        mv.ConfigurationKey,
                        mv.TargetName,
                        mv.CalibrationMethod,
                        mv.Scenario,
                        mv.ValidationStatus,
                        mv.IsActive),
                    run.RunType,
                    run.ObservationDate,
                    run.Status,
                    run.TotalScored,
                    run.ErrorMessage,
                    run.StartedAt,
                    run.CompletedAt,
                    run.CreatedAt))
            .Skip((int)offset)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<PredictionRunDto>(items, page, pageSize, totalCount);
    }

    public async Task<PredictionRunDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        return await (
                from run in dbContext.PredictionRuns.AsNoTracking()
                join mv in dbContext.ModelVersions.AsNoTracking()
                    on run.ModelVersionId equals mv.Id
                where run.Id == id
                select new PredictionRunDto(
                    run.Id,
                    run.TenantId,
                    run.ModelVersionId,
                    new PredictionRunModelVersionSummaryDto(
                        mv.Version,
                        mv.ModelName,
                        mv.ConfigurationKey,
                        mv.TargetName,
                        mv.CalibrationMethod,
                        mv.Scenario,
                        mv.ValidationStatus,
                        mv.IsActive),
                    run.RunType,
                    run.ObservationDate,
                    run.Status,
                    run.TotalScored,
                    run.ErrorMessage,
                    run.StartedAt,
                    run.CompletedAt,
                    run.CreatedAt))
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
