using ChurnIntelligence.Domain.Interventions;
using Xunit;

namespace ChurnIntelligence.Tests.Interventions;

public sealed class InterventionRecommendationRuleEngineTests
{
    [Fact]
    public void Evaluate_EnterpriseHighRisk_ReturnsExecutiveOutreachWithCriticalPriority()
    {
        var decision = InterventionRecommendationRuleEngine.Evaluate(new InterventionRecommendationInput(
            ChurnProbability: 0.45m,
            Segment: "enterprise",
            MrrAmount: 2499m,
            PlanName: "Enterprise",
            Seats: 120,
            Region: "EMEA",
            SubscriptionTenureDays: 365));

        Assert.Equal(InterventionRecommendationTypes.ExecutiveOutreach, decision.RecommendationType);
        Assert.Equal(InterventionRecommendationRuleEngine.StrategicExecutiveRuleCode, decision.MatchedRuleCode);
        Assert.Equal(InterventionRecommendationPriorityLevels.Critical, decision.PriorityLevel);
        Assert.Equal("Yönetici Seviyesinde İletişim", decision.TitleTr);
        Assert.Contains("EMEA", decision.SuggestedActionTr, StringComparison.Ordinal);
        Assert.Contains("45,0", decision.ReasonTr, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_HighMrrScaleAccountAtStrategicThreshold_ReturnsExecutiveOutreachHighPriority()
    {
        var decision = InterventionRecommendationRuleEngine.Evaluate(new InterventionRecommendationInput(
            ChurnProbability: 0.25m,
            Segment: "mid_market",
            MrrAmount: 799m,
            PlanName: "Scale",
            Seats: 30,
            Region: null,
            SubscriptionTenureDays: 400));

        Assert.Equal(InterventionRecommendationTypes.ExecutiveOutreach, decision.RecommendationType);
        Assert.Equal(InterventionRecommendationPriorityLevels.High, decision.PriorityLevel);
        Assert.DoesNotContain("bölgesi", decision.SuggestedActionTr, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_MidMarketGrowthAccountWithElevatedRisk_ReturnsCsmCheckIn()
    {
        var decision = InterventionRecommendationRuleEngine.Evaluate(new InterventionRecommendationInput(
            ChurnProbability: 0.28m,
            Segment: "mid_market",
            MrrAmount: 239m,
            PlanName: "Growth",
            Seats: 15,
            Region: "APAC",
            SubscriptionTenureDays: 310));

        Assert.Equal(InterventionRecommendationTypes.CsmCheckIn, decision.RecommendationType);
        Assert.Equal(InterventionRecommendationRuleEngine.CommercialCsmRuleCode, decision.MatchedRuleCode);
        Assert.Equal(InterventionRecommendationPriorityLevels.Medium, decision.PriorityLevel);
        Assert.Equal("Müşteri Başarı (CSM) Görüşmesi", decision.TitleTr);
        Assert.Contains("APAC", decision.SuggestedActionTr, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_SmbMultiSeatAccount_ReturnsCsmCheckIn()
    {
        var decision = InterventionRecommendationRuleEngine.Evaluate(new InterventionRecommendationInput(
            ChurnProbability: 0.36m,
            Segment: "SMB",
            MrrAmount: 99m,
            PlanName: "Starter",
            Seats: 25,
            Region: "NA",
            SubscriptionTenureDays: 240));

        Assert.Equal(InterventionRecommendationTypes.CsmCheckIn, decision.RecommendationType);
        Assert.Equal(InterventionRecommendationPriorityLevels.High, decision.PriorityLevel);
        Assert.Contains("25 koltuk", decision.ReasonTr, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_EarlyTenureSmbAccount_ReturnsOnboardingCheckIn()
    {
        var decision = InterventionRecommendationRuleEngine.Evaluate(new InterventionRecommendationInput(
            ChurnProbability: 0.29m,
            Segment: "SMB",
            MrrAmount: 49m,
            PlanName: "Starter",
            Seats: 4,
            Region: "LATAM",
            SubscriptionTenureDays: 90));

        Assert.Equal(InterventionRecommendationTypes.OnboardingCheckIn, decision.RecommendationType);
        Assert.Equal(InterventionRecommendationRuleEngine.EarlyTenureRuleCode, decision.MatchedRuleCode);
        Assert.Equal(InterventionRecommendationPriorityLevels.Medium, decision.PriorityLevel);
        Assert.Equal("Erken Dönem Uyum Görüşmesi", decision.TitleTr);
        Assert.Contains("90 gün", decision.ReasonTr, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_HighRiskMatureSmbAccount_ReturnsPlanValueReview()
    {
        var decision = InterventionRecommendationRuleEngine.Evaluate(new InterventionRecommendationInput(
            ChurnProbability: 0.34m,
            Segment: "SMB",
            MrrAmount: 49m,
            PlanName: "Starter",
            Seats: 5,
            Region: null,
            SubscriptionTenureDays: 350));

        Assert.Equal(InterventionRecommendationTypes.PlanValueReview, decision.RecommendationType);
        Assert.Equal(InterventionRecommendationRuleEngine.HighRiskPlanRuleCode, decision.MatchedRuleCode);
        Assert.Equal(InterventionRecommendationPriorityLevels.Medium, decision.PriorityLevel);
        Assert.Equal("Plan ve Değer Gözden Geçirmesi", decision.TitleTr);
    }

    [Fact]
    public void Evaluate_ModerateRiskMatureSmbAccount_ReturnsRetentionReviewFallback()
    {
        var decision = InterventionRecommendationRuleEngine.Evaluate(new InterventionRecommendationInput(
            ChurnProbability: 0.18m,
            Segment: "SMB",
            MrrAmount: 49m,
            PlanName: "Starter",
            Seats: 3,
            Region: null,
            SubscriptionTenureDays: 420));

        Assert.Equal(InterventionRecommendationTypes.RetentionReview, decision.RecommendationType);
        Assert.Equal(InterventionRecommendationRuleEngine.DefaultRetentionRuleCode, decision.MatchedRuleCode);
        Assert.Equal(InterventionRecommendationPriorityLevels.Standard, decision.PriorityLevel);
        Assert.Equal("Elde Tutma İncelemesi", decision.TitleTr);
    }

    [Fact]
    public void Evaluate_IsCompletelyDeterministicAcrossRepeatedCallsAndCaseInsensitiveInputs()
    {
        var inputA = new InterventionRecommendationInput(
            ChurnProbability: 0.41m,
            Segment: "ENTERPRISE",
            MrrAmount: 2499m,
            PlanName: "enterprise",
            Seats: 80,
            Region: "EMEA",
            SubscriptionTenureDays: 300);

        var inputB = new InterventionRecommendationInput(
            ChurnProbability: 0.41m,
            Segment: "enterprise",
            MrrAmount: 2499m,
            PlanName: "Enterprise",
            Seats: 80,
            Region: "EMEA",
            SubscriptionTenureDays: 300);

        var first = InterventionRecommendationRuleEngine.Evaluate(inputA);
        for (var i = 0; i < 50; i++)
        {
            var next = InterventionRecommendationRuleEngine.Evaluate(inputA);
            Assert.Equal(first, next);
        }

        var normalized = InterventionRecommendationRuleEngine.Evaluate(inputB);
        Assert.Equal(first.RecommendationType, normalized.RecommendationType);
        Assert.Equal(first.MatchedRuleCode, normalized.MatchedRuleCode);
        Assert.Equal(first.PriorityLevel, normalized.PriorityLevel);
        Assert.Equal(first.TitleTr, normalized.TitleTr);
        Assert.Equal(first.SuggestedActionTr, normalized.SuggestedActionTr);
    }

    [Fact]
    public void BuildLegacyFallback_ProducesConsistentExplanationForLegacyRetentionReview()
    {
        var legacy = InterventionRecommendationRuleEngine.BuildLegacyFallback(
            InterventionRecommendationTypes.RetentionReview,
            new InterventionRecommendationInput(
                ChurnProbability: 0.22m,
                Segment: "SMB",
                MrrAmount: 49m,
                PlanName: "Starter",
                Seats: 4,
                Region: null,
                SubscriptionTenureDays: null));

        Assert.Equal(InterventionRecommendationTypes.RetentionReview, legacy.RecommendationType);
        Assert.Equal(InterventionRecommendationRuleEngine.LegacyFallbackRuleCode, legacy.MatchedRuleCode);
        Assert.Equal(InterventionRecommendationPriorityLevels.Standard, legacy.PriorityLevel);
        Assert.Equal("Elde Tutma İncelemesi", legacy.TitleTr);
        Assert.False(string.IsNullOrWhiteSpace(legacy.ReasonTr));
        Assert.False(string.IsNullOrWhiteSpace(legacy.SuggestedActionTr));
    }

    [Fact]
    public void ComputeTenureDays_ReturnsNullWhenStartDateIsAfterObservationDate()
    {
        Assert.Null(InterventionRecommendationRuleEngine.ComputeTenureDays(
            new DateOnly(2024, 12, 31),
            new DateOnly(2025, 1, 15)));

        Assert.Equal(180, InterventionRecommendationRuleEngine.ComputeTenureDays(
            new DateOnly(2024, 12, 31),
            new DateOnly(2024, 7, 4)));
    }
}
