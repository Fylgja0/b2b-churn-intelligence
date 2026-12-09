using ChurnIntelligence.Domain.Interventions;
using Xunit;

namespace ChurnIntelligence.Tests.Interventions;

public sealed class TopKDecisionEngineAndLifecycleTests
{
    [Theory]
    [InlineData(5, "TOP_K_5_PERCENT")]
    [InlineData(10, "TOP_K_10_PERCENT")]
    [InlineData(15, "TOP_K_15_PERCENT")]
    [InlineData(20, "TOP_K_20_PERCENT")]
    public void RuleCodes_ShouldSupportValidCapacities_AndGenerateExpectedCodes(int capacityPct, string expectedRuleCode)
    {
        Assert.True(InterventionRecommendationRuleCodes.IsSupportedTopKCapacity(capacityPct));
        Assert.Equal(expectedRuleCode, InterventionRecommendationRuleCodes.ForTopKCapacity(capacityPct));
    }

    [Theory]
    [InlineData(-10)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(12)]
    [InlineData(25)]
    [InlineData(50)]
    [InlineData(100)]
    public void RuleCodes_ShouldRejectUnsupportedCapacities(int invalidCapacity)
    {
        Assert.False(InterventionRecommendationRuleCodes.IsSupportedTopKCapacity(invalidCapacity));
        Assert.Throws<ArgumentOutOfRangeException>(() => InterventionRecommendationRuleCodes.ForTopKCapacity(invalidCapacity));
        Assert.Throws<ArgumentOutOfRangeException>(() => TopKDecisionEngine.CalculateTargetCount(100, invalidCapacity));
    }

    [Theory]
    [InlineData(1, 5, 1)]
    [InlineData(1, 10, 1)]
    [InlineData(2, 5, 1)]
    [InlineData(2, 20, 1)]
    [InlineData(5, 10, 1)]
    [InlineData(19, 5, 1)]
    [InlineData(20, 5, 1)]
    [InlineData(39, 5, 1)]
    [InlineData(40, 5, 2)]
    [InlineData(1242, 5, 62)]
    [InlineData(1242, 10, 124)]
    [InlineData(1242, 15, 186)]
    [InlineData(1242, 20, 248)]
    public void CalculateTargetCount_ShouldApplyFloorWithMinimumOne(int totalScored, int capacityPct, int expectedK)
    {
        Assert.Equal(expectedK, TopKDecisionEngine.CalculateTargetCount(totalScored, capacityPct));
    }

    [Fact]
    public void Select_ShouldOrderDeterministically_PreserveOriginalRank_AndComputeCutoffProbability()
    {
        var id1 = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var id2 = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var id3 = Guid.Parse("00000000-0000-0000-0000-000000000003");
        var id4 = Guid.Parse("00000000-0000-0000-0000-000000000004");
        var id5 = Guid.Parse("00000000-0000-0000-0000-000000000005");
        var id6 = Guid.Parse("00000000-0000-0000-0000-000000000006");
        var id7 = Guid.Parse("00000000-0000-0000-0000-000000000007");
        var id8 = Guid.Parse("00000000-0000-0000-0000-000000000008");
        var id9 = Guid.Parse("00000000-0000-0000-0000-000000000009");
        var id10 = Guid.Parse("00000000-0000-0000-0000-000000000010");

        // Deliberately unsorted input
        TopKPredictionCandidate[] candidates =
        [
            new(id10, 0.10m, 10),
            new(id3, 0.70m, 3),
            new(id1, 0.95m, 1),
            new(id7, 0.40m, 7),
            new(id2, 0.80m, 2),
            new(id5, 0.55m, 5),
            new(id9, 0.20m, 9),
            new(id4, 0.65m, 4),
            new(id8, 0.30m, 8),
            new(id6, 0.50m, 6)
        ];

        var result = TopKDecisionEngine.Select(totalScored: 10, capacityPct: 20, candidates);

        Assert.True(result.Succeeded);
        Assert.Equal(TopKSelectionFailureReason.None, result.FailureReason);
        Assert.Equal("TOP_K_20_PERCENT", result.RuleCode);
        Assert.Equal(10, result.TotalScored);
        Assert.Equal(2, result.SelectedCount);
        Assert.Equal(0.80m, result.CutoffProbability);
        Assert.Equal([id1, id2], result.SelectedPredictions.Select(x => x.PredictionId).ToArray());
        Assert.Equal([1, 2], result.SelectedPredictions.Select(x => x.RankPosition).ToArray());
    }

    [Fact]
    public void Select_ShouldRejectInvalidCapacity_EmptyRun_CountMismatch_AndInconsistentRanks()
    {
        var p1 = new TopKPredictionCandidate(Guid.CreateVersion7(), 0.9m, 1);
        var p2 = new TopKPredictionCandidate(Guid.CreateVersion7(), 0.5m, 2);

        // Unsupported capacity
        var invalidCap = TopKDecisionEngine.Select(2, 12, [p1, p2]);
        Assert.False(invalidCap.Succeeded);
        Assert.Equal(TopKSelectionFailureReason.InvalidCapacity, invalidCap.FailureReason);

        // Empty run
        var emptyRun = TopKDecisionEngine.Select(0, 10, []);
        Assert.False(emptyRun.Succeeded);
        Assert.Equal(TopKSelectionFailureReason.EmptyScoredRun, emptyRun.FailureReason);

        // Count mismatch
        var mismatch = TopKDecisionEngine.Select(3, 10, [p1, p2]);
        Assert.False(mismatch.Succeeded);
        Assert.Equal(TopKSelectionFailureReason.PredictionCountMismatch, mismatch.FailureReason);

        // Rank gap (1, 3)
        var gap = TopKDecisionEngine.Select(2, 10, [p1, new(Guid.CreateVersion7(), 0.4m, 3)]);
        Assert.False(gap.Succeeded);
        Assert.Equal(TopKSelectionFailureReason.InconsistentRankSequence, gap.FailureReason);

        // Duplicate rank (1, 1)
        var duplicateRank = TopKDecisionEngine.Select(2, 10, [p1, new(Guid.CreateVersion7(), 0.4m, 1)]);
        Assert.False(duplicateRank.Succeeded);
        Assert.Equal(TopKSelectionFailureReason.InconsistentRankSequence, duplicateRank.FailureReason);

        // Non-positive rank (0, 1)
        var zeroRank = TopKDecisionEngine.Select(2, 10, [new(Guid.CreateVersion7(), 0.9m, 0), p1]);
        Assert.False(zeroRank.Succeeded);
        Assert.Equal(TopKSelectionFailureReason.InconsistentRankSequence, zeroRank.FailureReason);
    }

    [Theory]
    [InlineData(InterventionRecommendationStatuses.Pending, InterventionRecommendationStatuses.InProgress, true)]
    [InlineData(InterventionRecommendationStatuses.Pending, InterventionRecommendationStatuses.Dismissed, true)]
    [InlineData(InterventionRecommendationStatuses.InProgress, InterventionRecommendationStatuses.Completed, true)]
    [InlineData(InterventionRecommendationStatuses.InProgress, InterventionRecommendationStatuses.Dismissed, true)]
    [InlineData(InterventionRecommendationStatuses.Pending, InterventionRecommendationStatuses.Completed, false)]
    [InlineData(InterventionRecommendationStatuses.Pending, InterventionRecommendationStatuses.Pending, false)]
    [InlineData(InterventionRecommendationStatuses.InProgress, InterventionRecommendationStatuses.Pending, false)]
    [InlineData(InterventionRecommendationStatuses.InProgress, InterventionRecommendationStatuses.InProgress, false)]
    [InlineData(InterventionRecommendationStatuses.Completed, InterventionRecommendationStatuses.Pending, false)]
    [InlineData(InterventionRecommendationStatuses.Completed, InterventionRecommendationStatuses.InProgress, false)]
    [InlineData(InterventionRecommendationStatuses.Completed, InterventionRecommendationStatuses.Dismissed, false)]
    [InlineData(InterventionRecommendationStatuses.Completed, InterventionRecommendationStatuses.Completed, false)]
    [InlineData(InterventionRecommendationStatuses.Dismissed, InterventionRecommendationStatuses.Pending, false)]
    [InlineData(InterventionRecommendationStatuses.Dismissed, InterventionRecommendationStatuses.InProgress, false)]
    [InlineData(InterventionRecommendationStatuses.Dismissed, InterventionRecommendationStatuses.Completed, false)]
    [InlineData(InterventionRecommendationStatuses.Dismissed, InterventionRecommendationStatuses.Dismissed, false)]
    public void StatusTransitions_ShouldEnforceStateMachine(string currentStatus, string targetStatus, bool expectedAllowed)
    {
        Assert.Equal(expectedAllowed, InterventionRecommendationStatuses.CanTransition(currentStatus, targetStatus));
    }

    [Fact]
    public void StatusHelpers_AndEventConstants_ShouldReflectLifecycleRules()
    {
        Assert.True(InterventionRecommendationStatuses.CanAssign(InterventionRecommendationStatuses.Pending));
        Assert.True(InterventionRecommendationStatuses.CanAssign(InterventionRecommendationStatuses.InProgress));
        Assert.False(InterventionRecommendationStatuses.CanAssign(InterventionRecommendationStatuses.Completed));
        Assert.False(InterventionRecommendationStatuses.CanAssign(InterventionRecommendationStatuses.Dismissed));

        Assert.True(InterventionRecommendationStatuses.IsTerminal(InterventionRecommendationStatuses.Completed));
        Assert.True(InterventionRecommendationStatuses.IsTerminal(InterventionRecommendationStatuses.Dismissed));
        Assert.False(InterventionRecommendationStatuses.IsTerminal(InterventionRecommendationStatuses.Pending));
        Assert.False(InterventionRecommendationStatuses.IsTerminal(InterventionRecommendationStatuses.InProgress));

        Assert.Equal(InterventionEventTypes.StatusChanged, InterventionRecommendationStatuses.GetTransitionEventType(InterventionRecommendationStatuses.InProgress));
        Assert.Equal(InterventionEventTypes.Completed, InterventionRecommendationStatuses.GetTransitionEventType(InterventionRecommendationStatuses.Completed));
        Assert.Equal(InterventionEventTypes.Dismissed, InterventionRecommendationStatuses.GetTransitionEventType(InterventionRecommendationStatuses.Dismissed));

        Assert.Contains(InterventionEventTypes.Contacted, InterventionEventTypes.AllowedUserInitiated);
        Assert.Contains(InterventionEventTypes.OfferSent, InterventionEventTypes.AllowedUserInitiated);
        Assert.DoesNotContain(InterventionEventTypes.Created, InterventionEventTypes.AllowedUserInitiated);
        Assert.DoesNotContain(InterventionEventTypes.Assigned, InterventionEventTypes.AllowedUserInitiated);
        Assert.DoesNotContain(InterventionEventTypes.StatusChanged, InterventionEventTypes.AllowedUserInitiated);
        Assert.DoesNotContain(InterventionEventTypes.Completed, InterventionEventTypes.AllowedUserInitiated);
        Assert.DoesNotContain(InterventionEventTypes.Dismissed, InterventionEventTypes.AllowedUserInitiated);

        Assert.DoesNotContain(InterventionEventChannels.System, InterventionEventChannels.AllowedUserInitiated);
        Assert.Equal(4, InterventionEventChannels.AllowedUserInitiated.Count);
    }
}
