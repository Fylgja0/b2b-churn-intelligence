namespace ChurnIntelligence.Domain.Interventions;

public static class InterventionRecommendationRuleCodes
{
    public const string TopKPolicyName = "top_k";
    public const string TopKPolicyVersion = "1.0";

    public static readonly IReadOnlyList<int> SupportedTopKCapacities = [5, 10, 15, 20];

    public static bool IsSupportedTopKCapacity(int capacityPct) =>
        capacityPct is 5 or 10 or 15 or 20;

    public static string ForTopKCapacity(int capacityPct)
    {
        if (!IsSupportedTopKCapacity(capacityPct))
        {
            throw new ArgumentOutOfRangeException(
                nameof(capacityPct),
                capacityPct,
                "Capacity percentage must be one of: 5, 10, 15, 20.");
        }

        return $"TOP_K_{capacityPct}_PERCENT";
    }
}
