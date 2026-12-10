namespace ChurnIntelligence.Domain.Modeling;

public static class ModelValidationStatuses
{
    public const string Validated = "validated";

    public static bool IsPromotionEligible(string? validationStatus) =>
        string.Equals(validationStatus, Validated, StringComparison.Ordinal);
}
