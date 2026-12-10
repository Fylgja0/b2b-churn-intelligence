namespace ChurnIntelligence.Application.Abstractions.ModelVersions;

public enum ModelVersionPromotionStatus
{
    Promoted,
    AlreadyActive,
    NotFound,
    NotEligible
}

public sealed record ModelVersionPromotionResult(
    ModelVersionPromotionStatus Status,
    string TargetVersion,
    string? PreviousActiveVersion = null,
    string? TargetValidationStatus = null,
    string? Message = null);

public interface IModelVersionPromotionService
{
    Task<ModelVersionPromotionResult> PromoteByVersionAsync(
        string version,
        CancellationToken cancellationToken = default);
}
