namespace ChurnIntelligence.Domain.Interventions;

public static class InterventionRecommendationTypes
{
    public const string ExecutiveOutreach = "executive_outreach";
    public const string CsmCheckIn = "csm_check_in";
    public const string OnboardingCheckIn = "onboarding_check_in";
    public const string PlanValueReview = "plan_value_review";
    public const string RetentionReview = "retention_review";

    /// <summary>
    /// Summary marker returned at preview-envelope level when items span multiple recommendation types.
    /// </summary>
    public const string RuleBasedMixed = "rule_based_mixed";

    public static IReadOnlyList<string> All { get; } =
    [
        ExecutiveOutreach,
        CsmCheckIn,
        OnboardingCheckIn,
        PlanValueReview,
        RetentionReview
    ];

    public static bool IsValid(string? recommendationType) =>
        !string.IsNullOrWhiteSpace(recommendationType)
        && All.Contains(recommendationType, StringComparer.Ordinal);
}
