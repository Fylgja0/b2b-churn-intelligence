using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.ModelVersions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChurnIntelligence.Infrastructure.ModelVersions;

public sealed class ModelVersionService(
    AppDbContext dbContext,
    ITenantContext tenantContext) : IModelVersionService
{
    public async Task<PagedResult<ModelVersionDto>> ListAsync(
        ListModelVersionsQuery query,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var modelVersionsQuery = dbContext.ModelVersions.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.ModelName))
        {
            var modelName = query.ModelName.Trim();
            modelVersionsQuery = modelVersionsQuery.Where(m => m.ModelName == modelName);
        }

        if (!string.IsNullOrWhiteSpace(query.ConfigurationKey))
        {
            var configurationKey = query.ConfigurationKey.Trim();
            modelVersionsQuery = modelVersionsQuery.Where(m => m.ConfigurationKey == configurationKey);
        }

        if (query.IsActive is bool isActive)
        {
            modelVersionsQuery = modelVersionsQuery.Where(m => m.IsActive == isActive);
        }

        var totalCount = await modelVersionsQuery.CountAsync(cancellationToken);
        var offset = (long)(page - 1) * pageSize;

        if (offset >= totalCount)
        {
            return new PagedResult<ModelVersionDto>([], page, pageSize, totalCount);
        }

        var items = await modelVersionsQuery
            .OrderByDescending(m => m.CreatedAt)
            .ThenBy(m => m.Id)
            .Skip((int)offset)
            .Take(pageSize)
            .Select(m => new ModelVersionDto(
                m.Id,
                m.Version,
                m.ModelName,
                m.ConfigurationKey,
                m.TargetName,
                m.CalibrationMethod,
                m.Scenario,
                m.ObservationDate,
                m.DatasetCutoffDate,
                m.ValidationStatus,
                m.IsActive,
                m.CreatedAt))
            .ToListAsync(cancellationToken);

        return new PagedResult<ModelVersionDto>(items, page, pageSize, totalCount);
    }

    public async Task<ModelVersionDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        return await dbContext.ModelVersions
            .AsNoTracking()
            .Where(m => m.Id == id)
            .Select(m => new ModelVersionDto(
                m.Id,
                m.Version,
                m.ModelName,
                m.ConfigurationKey,
                m.TargetName,
                m.CalibrationMethod,
                m.Scenario,
                m.ObservationDate,
                m.DatasetCutoffDate,
                m.ValidationStatus,
                m.IsActive,
                m.CreatedAt))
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
