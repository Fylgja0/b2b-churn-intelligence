using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ChurnIntelligence.Api.Tenancy;

public sealed class TenantResolutionMiddleware(RequestDelegate next)
{
    public const string TenantHeaderName = "X-Tenant-Id";

    public async Task InvokeAsync(
        HttpContext context,
        AppDbContext dbContext,
        ITenantContextSetter tenantContextSetter)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<RequireTenantAttribute>() is null)
        {
            await next(context);
            return;
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }

        var subjectClaim = context.User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        if (!Guid.TryParse(subjectClaim, out var userId) || userId == Guid.Empty)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!context.Request.Headers.TryGetValue(TenantHeaderName, out var headerValues) ||
            headerValues.Count == 0)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status400BadRequest,
                "Missing tenant header.",
                $"The '{TenantHeaderName}' header is required.");
            return;
        }

        if (headerValues.Count > 1)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status400BadRequest,
                "Invalid tenant header.",
                $"Multiple '{TenantHeaderName}' header values are not allowed.");
            return;
        }

        var rawTenantId = headerValues[0];
        if (string.IsNullOrWhiteSpace(rawTenantId) ||
            !Guid.TryParse(rawTenantId.Trim(), out var tenantId) ||
            tenantId == Guid.Empty)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status400BadRequest,
                "Invalid tenant header.",
                $"The '{TenantHeaderName}' header must be a valid non-empty GUID.");
            return;
        }

        // TenantContext is still unset here, so query filters must be bypassed and all isolation predicates applied explicitly.
        var membership = await dbContext.TenantMembers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Join(
                dbContext.Tenants.IgnoreQueryFilters().AsNoTracking(),
                member => member.TenantId,
                tenant => tenant.Id,
                (member, tenant) => new { member, tenant })
            .Where(x =>
                x.member.TenantId == tenantId &&
                x.member.UserId == userId &&
                x.member.Status == "active" &&
                x.tenant.Id == tenantId &&
                x.tenant.Status == "active")
            .Select(x => new { x.member.TenantId, x.member.Role })
            .SingleOrDefaultAsync(context.RequestAborted);

        if (membership is null)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status404NotFound,
                "Tenant not found.",
                "The requested tenant was not found or is not accessible.");
            return;
        }

        tenantContextSetter.SetTenant(membership.TenantId, membership.Role);

        await next(context);
    }

    private static Task WriteProblemAsync(
        HttpContext context,
        int statusCode,
        string title,
        string detail)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail
        });
    }
}
