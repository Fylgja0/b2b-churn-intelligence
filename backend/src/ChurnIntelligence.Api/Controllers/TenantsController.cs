using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.RegularExpressions;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/tenants")]
public sealed partial class TenantsController(
    AppDbContext dbContext,
    TimeProvider timeProvider) : ControllerBase
{
    private const int MinSlugLength = 2;
    private const int MaxSlugLength = 64;

    [HttpPost]
    [ProducesResponseType<CreateTenantResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateTenant(
        [FromBody] CreateTenantRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetAuthenticatedUserId(out var userId))
        {
            return Unauthorized();
        }

        var name = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            ModelState.AddModelError(nameof(request.Name), "Tenant name cannot be empty.");
        }

        var normalizedSlug = request.Slug?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalizedSlug.Length is < MinSlugLength or > MaxSlugLength ||
            !SlugRegex().IsMatch(normalizedSlug))
        {
            ModelState.AddModelError(
                nameof(request.Slug),
                $"Slug must be {MinSlugLength}-{MaxSlugLength} characters and contain only lowercase letters, digits, and single hyphens without leading or trailing hyphens.");
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        // TenantContext is unset during provisioning, so query filters are bypassed and slug uniqueness is checked globally.
        var slugExists = await dbContext.Tenants
            .IgnoreQueryFilters()
            .AnyAsync(t => t.Slug == normalizedSlug, cancellationToken);

        if (slugExists)
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Tenant creation failed.",
                Detail = "A tenant with this slug already exists."
            });
        }

        var now = timeProvider.GetUtcNow();
        var tenant = new Tenant
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            Slug = normalizedSlug,
            Status = "active",
            CreatedAt = now,
            UpdatedAt = now
        };

        var ownerMembership = new TenantMember
        {
            TenantId = tenant.Id,
            UserId = userId,
            Role = "owner",
            Status = "active",
            JoinedAt = now,
            UpdatedAt = now
        };

        dbContext.Tenants.Add(tenant);
        dbContext.TenantMembers.Add(ownerMembership);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsDuplicateSlugUniqueViolation(ex))
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Tenant creation failed.",
                Detail = "A tenant with this slug already exists."
            });
        }

        var response = new CreateTenantResponse(
            tenant.Id,
            tenant.Name,
            tenant.Slug,
            ownerMembership.Role,
            tenant.CreatedAt);

        return StatusCode(StatusCodes.Status201Created, response);
    }

    [HttpGet]
    [ProducesResponseType<IReadOnlyList<TenantSummaryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetTenants(CancellationToken cancellationToken)
    {
        if (!TryGetAuthenticatedUserId(out var userId))
        {
            return Unauthorized();
        }

        // Discovery runs before tenant selection, so query filters are bypassed and user/status predicates are applied explicitly.
        var tenants = await dbContext.TenantMembers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Join(
                dbContext.Tenants.IgnoreQueryFilters().AsNoTracking(),
                member => member.TenantId,
                tenant => tenant.Id,
                (member, tenant) => new { member, tenant })
            .Where(x =>
                x.member.UserId == userId &&
                x.member.Status == "active" &&
                x.tenant.Status == "active")
            .OrderBy(x => x.tenant.Name)
            .Select(x => new TenantSummaryResponse(
                x.tenant.Id,
                x.tenant.Name,
                x.tenant.Slug,
                x.member.Role))
            .ToListAsync(cancellationToken);

        return Ok(tenants);
    }

    private bool TryGetAuthenticatedUserId(out Guid userId)
    {
        var subjectClaim = User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        return Guid.TryParse(subjectClaim, out userId) && userId != Guid.Empty;
    }

    private static bool IsDuplicateSlugUniqueViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pgException)
            {
                return string.Equals(
                           pgException.SqlState,
                           PostgresErrorCodes.UniqueViolation,
                           StringComparison.Ordinal) &&
                       string.Equals(
                           pgException.ConstraintName,
                           "uq_tenants_slug",
                           StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugRegex();
}

public sealed record CreateTenantRequest(
    [Required] string Name,
    [Required] string Slug);

public sealed record CreateTenantResponse(
    Guid TenantId,
    string Name,
    string Slug,
    string Role,
    DateTimeOffset CreatedAt);

public sealed record TenantSummaryResponse(
    Guid TenantId,
    string Name,
    string Slug,
    string Role);
