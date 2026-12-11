namespace ChurnIntelligence.Domain.Modeling;

public static class TargetHorizonResolver
{
    public const string TargetChurn90d = "target_churn_90d";
    public const string TargetChurn180d = "target_churn_180d";
    public const string TargetChurn365d = "target_churn_365d";

    private static readonly IReadOnlyDictionary<string, int> SupportedHorizons =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [TargetChurn90d] = 90,
            [TargetChurn180d] = 180,
            [TargetChurn365d] = 365
        };

    public static IReadOnlyCollection<string> SupportedTargets { get; } =
        [TargetChurn90d, TargetChurn180d, TargetChurn365d];

    public static bool TryResolveHorizonDays(string? targetName, out int horizonDays)
    {
        if (string.IsNullOrWhiteSpace(targetName))
        {
            horizonDays = 0;
            return false;
        }

        return SupportedHorizons.TryGetValue(targetName.Trim(), out horizonDays);
    }

    public static int ResolveHorizonDays(string? targetName)
    {
        if (TryResolveHorizonDays(targetName, out var horizonDays))
        {
            return horizonDays;
        }

        throw new ArgumentException(
            $"Unsupported model target '{targetName}'. Supported targets: {string.Join(", ", SupportedTargets)}.",
            nameof(targetName));
    }

    public static bool IsSupported(string? targetName) =>
        TryResolveHorizonDays(targetName, out _);
}
