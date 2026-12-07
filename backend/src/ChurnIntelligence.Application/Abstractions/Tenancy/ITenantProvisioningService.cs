namespace ChurnIntelligence.Application.Abstractions.Tenancy;

public sealed record CreateTenantCommand(
    Guid OwnerUserId,
    string Name,
    string Slug);

public sealed record ProvisionedTenant(
    Guid TenantId,
    string Name,
    string Slug,
    string Role,
    DateTimeOffset CreatedAt);

public sealed record CreateTenantResult(
    bool Succeeded,
    bool IsDuplicateSlug,
    ProvisionedTenant? Tenant)
{
    public static CreateTenantResult Success(ProvisionedTenant tenant) =>
        new(true, false, tenant);

    public static CreateTenantResult DuplicateSlug() =>
        new(false, true, null);
}

public interface ITenantProvisioningService
{
    Task<CreateTenantResult> CreateTenantAsync(
        CreateTenantCommand command,
        CancellationToken cancellationToken = default);
}
