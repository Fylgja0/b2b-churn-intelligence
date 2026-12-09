namespace ChurnIntelligence.Domain.Interventions;

public sealed record TopKPredictionCandidate(
    Guid PredictionId,
    decimal ChurnProbability,
    int RankPosition);

public enum TopKSelectionFailureReason
{
    None = 0,
    InvalidCapacity = 1,
    EmptyScoredRun = 2,
    PredictionCountMismatch = 3,
    InconsistentRankSequence = 4
}

public sealed record TopKSelectionResult(
    bool Succeeded,
    TopKSelectionFailureReason FailureReason,
    string? ErrorMessage,
    int CapacityPct,
    string? RuleCode,
    int TotalScored,
    int SelectedCount,
    decimal CutoffProbability,
    IReadOnlyList<TopKPredictionCandidate> SelectedPredictions);

public static class TopKDecisionEngine
{
    public static int CalculateTargetCount(int totalScored, int capacityPct)
    {
        if (totalScored <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(totalScored),
                totalScored,
                "Total scored must be greater than zero.");
        }

        if (!InterventionRecommendationRuleCodes.IsSupportedTopKCapacity(capacityPct))
        {
            throw new ArgumentOutOfRangeException(
                nameof(capacityPct),
                capacityPct,
                "Capacity percentage must be one of: 5, 10, 15, 20.");
        }

        var floored = (int)((long)totalScored * capacityPct / 100L);
        return Math.Max(1, floored);
    }

    public static TopKSelectionResult Select(
        int totalScored,
        int capacityPct,
        IReadOnlyList<TopKPredictionCandidate> predictions)
    {
        ArgumentNullException.ThrowIfNull(predictions);

        if (!InterventionRecommendationRuleCodes.IsSupportedTopKCapacity(capacityPct))
        {
            return new TopKSelectionResult(
                Succeeded: false,
                FailureReason: TopKSelectionFailureReason.InvalidCapacity,
                ErrorMessage: "Capacity percentage must be one of: 5, 10, 15, 20.",
                CapacityPct: capacityPct,
                RuleCode: null,
                TotalScored: totalScored,
                SelectedCount: 0,
                CutoffProbability: 0m,
                SelectedPredictions: []);
        }

        if (totalScored <= 0)
        {
            return new TopKSelectionResult(
                Succeeded: false,
                FailureReason: TopKSelectionFailureReason.EmptyScoredRun,
                ErrorMessage: "Cannot generate recommendations for a prediction run with zero scored predictions.",
                CapacityPct: capacityPct,
                RuleCode: null,
                TotalScored: totalScored,
                SelectedCount: 0,
                CutoffProbability: 0m,
                SelectedPredictions: []);
        }

        if (predictions.Count != totalScored)
        {
            return new TopKSelectionResult(
                Succeeded: false,
                FailureReason: TopKSelectionFailureReason.PredictionCountMismatch,
                ErrorMessage: $"Prediction count mismatch: run reports {totalScored} scored predictions, but found {predictions.Count}.",
                CapacityPct: capacityPct,
                RuleCode: null,
                TotalScored: totalScored,
                SelectedCount: 0,
                CutoffProbability: 0m,
                SelectedPredictions: []);
        }

        var ordered = predictions
            .OrderBy(p => p.RankPosition)
            .ThenBy(p => p.PredictionId)
            .ToList();

        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].RankPosition != i + 1)
            {
                return new TopKSelectionResult(
                    Succeeded: false,
                    FailureReason: TopKSelectionFailureReason.InconsistentRankSequence,
                    ErrorMessage: "Prediction rank positions must be positive and form a contiguous sequence starting at 1.",
                    CapacityPct: capacityPct,
                    RuleCode: null,
                    TotalScored: totalScored,
                    SelectedCount: 0,
                    CutoffProbability: 0m,
                    SelectedPredictions: []);
            }
        }

        var k = CalculateTargetCount(totalScored, capacityPct);
        var selected = ordered.GetRange(0, k);
        var cutoffProbability = selected[^1].ChurnProbability;
        var ruleCode = InterventionRecommendationRuleCodes.ForTopKCapacity(capacityPct);

        return new TopKSelectionResult(
            Succeeded: true,
            FailureReason: TopKSelectionFailureReason.None,
            ErrorMessage: null,
            CapacityPct: capacityPct,
            RuleCode: ruleCode,
            TotalScored: totalScored,
            SelectedCount: selected.Count,
            CutoffProbability: cutoffProbability,
            SelectedPredictions: selected);
    }
}
