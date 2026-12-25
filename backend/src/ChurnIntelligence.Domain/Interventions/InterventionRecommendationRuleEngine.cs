using System.Globalization;

namespace ChurnIntelligence.Domain.Interventions;

public sealed record InterventionRecommendationInput(
    decimal ChurnProbability,
    string? Segment,
    decimal MrrAmount,
    string? PlanName,
    int? Seats,
    string? Region,
    int? SubscriptionTenureDays);

public sealed record InterventionRecommendationSignals(
    decimal ChurnProbability,
    string? Segment,
    decimal MrrAmount,
    string? PlanName,
    int? Seats,
    string? Region,
    int? SubscriptionTenureDays);

public sealed record InterventionRecommendationDecision(
    string RecommendationType,
    string MatchedRuleCode,
    string PriorityLevel,
    string TitleTr,
    string ReasonTr,
    string SuggestedActionTr,
    string RuleEngineVersion,
    InterventionRecommendationSignals EvaluatedSignals);

/// <summary>
/// Deterministic, pure domain rule engine that maps a Top-K selected prediction's
/// verified account and subscription attributes to an explainable intervention recommendation.
/// </summary>
public static class InterventionRecommendationRuleEngine
{
    public const string EngineVersion = "1.0";

    public const string StrategicExecutiveRuleCode = "RULE_STRATEGIC_EXEC";
    public const string CommercialCsmRuleCode = "RULE_COMMERCIAL_CSM";
    public const string EarlyTenureRuleCode = "RULE_EARLY_TENURE";
    public const string HighRiskPlanRuleCode = "RULE_HIGH_RISK_PLAN";
    public const string DefaultRetentionRuleCode = "RULE_DEFAULT_RETENTION";
    public const string LegacyFallbackRuleCode = "RULE_LEGACY_FALLBACK";

    // Thresholds anchored to the verified cohort distributions:
    // - Base 365-day churn rate: 14.65%
    // - MRR distribution: Starter=$49, Growth=$199 (median), Scale=$799 (p90), Enterprise=$2,499
    // - Seats distribution: median=8, p75=23 (>=25 represents top-quartile multi-seat teams)
    // - Subscription tenure: p10=56d, p25=141d, median=311d (<=180d represents early-tenure cohort)
    public const decimal StrategicMrrThreshold = 799m;
    public const decimal CommercialMrrThreshold = 199m;
    public const int CommercialSeatsThreshold = 25;
    public const int EarlyTenureMaxDays = 180;

    public const decimal StrategicMinProbability = 0.25m;
    public const decimal StrategicCriticalProbability = 0.40m;
    public const decimal CommercialMinProbability = 0.20m;
    public const decimal CommercialHighProbability = 0.35m;
    public const decimal EarlyTenureMinProbability = 0.25m;
    public const decimal EarlyTenureHighProbability = 0.40m;
    public const decimal HighRiskPlanMinProbability = 0.30m;
    public const decimal HighRiskPlanHighProbability = 0.45m;
    public const decimal DefaultMediumProbability = 0.25m;

    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");

    public static int? ComputeTenureDays(DateOnly observationDate, DateOnly subscriptionStartDate)
    {
        var days = observationDate.DayNumber - subscriptionStartDate.DayNumber;
        return days >= 0 ? days : null;
    }

    public static InterventionRecommendationDecision Evaluate(InterventionRecommendationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var probability = Math.Clamp(input.ChurnProbability, 0m, 1m);
        var normalizedSegment = NormalizeOptional(input.Segment);
        var normalizedPlan = NormalizeOptional(input.PlanName);
        var normalizedRegion = NormalizeOptional(input.Region);
        var mrr = Math.Max(0m, input.MrrAmount);
        var seats = input.Seats is > 0 ? input.Seats : null;
        var tenureDays = input.SubscriptionTenureDays is >= 0 ? input.SubscriptionTenureDays : null;

        var signals = new InterventionRecommendationSignals(
            ChurnProbability: probability,
            Segment: normalizedSegment,
            MrrAmount: mrr,
            PlanName: normalizedPlan,
            Seats: seats,
            Region: normalizedRegion,
            SubscriptionTenureDays: tenureDays);

        var isEnterpriseSegment = EqualsIgnoreCase(normalizedSegment, "enterprise");
        var isMidMarketSegment = EqualsIgnoreCase(normalizedSegment, "mid_market");
        var isEnterprisePlan = EqualsIgnoreCase(normalizedPlan, "Enterprise");
        var isScalePlan = EqualsIgnoreCase(normalizedPlan, "Scale");

        var pctText = FormatPercent(probability);
        var mrrText = FormatCurrency(mrr);
        var regionSuffix = BuildRegionCoordinationSuffix(normalizedRegion);

        // Rule 1: Strategic / high-MRR accounts with elevated churn risk -> executive_outreach
        if ((isEnterpriseSegment || isEnterprisePlan || mrr >= StrategicMrrThreshold)
            && probability >= StrategicMinProbability)
        {
            var priority = probability >= StrategicCriticalProbability
                ? InterventionRecommendationPriorityLevels.Critical
                : InterventionRecommendationPriorityLevels.High;

            var profileLabel = BuildCommercialProfileLabel(normalizedSegment, normalizedPlan, mrrText);
            var reason =
                $"{profileLabel} kapsamındaki stratejik abonelikte kayıp olasılığı {pctText} ile yüksek risk eşiğini (%25) aşmaktadır.";
            var action =
                $"Hesap yöneticisi ve üst düzey yönetici katılımıyla 48 saat içinde yenileme ve stratejik değer hizalama görüşmesi planlayın{regionSuffix}.";

            return new InterventionRecommendationDecision(
                RecommendationType: InterventionRecommendationTypes.ExecutiveOutreach,
                MatchedRuleCode: StrategicExecutiveRuleCode,
                PriorityLevel: priority,
                TitleTr: "Yönetici Seviyesinde İletişim",
                ReasonTr: reason,
                SuggestedActionTr: action,
                RuleEngineVersion: EngineVersion,
                EvaluatedSignals: signals);
        }

        // Rule 2: Commercial / mid-market / multi-seat accounts with elevated churn risk -> csm_check_in
        if ((isMidMarketSegment
                || isEnterpriseSegment
                || isScalePlan
                || isEnterprisePlan
                || mrr >= CommercialMrrThreshold
                || (seats.HasValue && seats.Value >= CommercialSeatsThreshold))
            && probability >= CommercialMinProbability)
        {
            var priority = probability >= CommercialHighProbability
                ? InterventionRecommendationPriorityLevels.High
                : InterventionRecommendationPriorityLevels.Medium;

            var seatsFragment = seats.HasValue && seats.Value >= CommercialSeatsThreshold
                ? $" ve {seats.Value} koltuk ölçeğiyle"
                : string.Empty;
            var profileLabel = BuildCommercialProfileLabel(normalizedSegment, normalizedPlan, mrrText);
            var reason =
                $"{profileLabel}{seatsFragment} ticari öneme sahip abonelikte kayıp olasılığı {pctText} ile CSM müdahale eşiğini (%20) aşmaktadır.";
            var action =
                $"Müşteri Başarı (CSM) sorumlusu üzerinden 3 iş günü içinde durum değerlendirme ve elde tutma görüşmesi başlatın{regionSuffix}.";

            return new InterventionRecommendationDecision(
                RecommendationType: InterventionRecommendationTypes.CsmCheckIn,
                MatchedRuleCode: CommercialCsmRuleCode,
                PriorityLevel: priority,
                TitleTr: "Müşteri Başarı (CSM) Görüşmesi",
                ReasonTr: reason,
                SuggestedActionTr: action,
                RuleEngineVersion: EngineVersion,
                EvaluatedSignals: signals);
        }

        // Rule 3: Early-tenure subscriptions (<= 180 days) under elevated churn risk -> onboarding_check_in
        if (tenureDays is >= 0 and <= EarlyTenureMaxDays && probability >= EarlyTenureMinProbability)
        {
            var priority = probability >= EarlyTenureHighProbability
                ? InterventionRecommendationPriorityLevels.High
                : InterventionRecommendationPriorityLevels.Medium;

            var reason =
                $"Abonelik süresi {tenureDays.Value} gün ile erken dönem (≤180 gün) aralığındadır ve kayıp olasılığı {pctText} ile %25 eşiğini aşmaktadır.";
            var action =
                $"Erken dönem uyum ve kurulum destek görüşmesi planlayarak abonelikten beklenen ilk değerin karşılandığını doğrulayın{regionSuffix}.";

            return new InterventionRecommendationDecision(
                RecommendationType: InterventionRecommendationTypes.OnboardingCheckIn,
                MatchedRuleCode: EarlyTenureRuleCode,
                PriorityLevel: priority,
                TitleTr: "Erken Dönem Uyum Görüşmesi",
                ReasonTr: reason,
                SuggestedActionTr: action,
                RuleEngineVersion: EngineVersion,
                EvaluatedSignals: signals);
        }

        // Rule 4: High-risk SMB / lower-MRR accounts -> plan_value_review
        if (probability >= HighRiskPlanMinProbability)
        {
            var priority = probability >= HighRiskPlanHighProbability
                ? InterventionRecommendationPriorityLevels.High
                : InterventionRecommendationPriorityLevels.Medium;

            var planLabel = string.IsNullOrWhiteSpace(normalizedPlan) ? "mevcut" : normalizedPlan;
            var reason =
                $"{planLabel} planında ({mrrText} MRR) kayıp olasılığı {pctText} ile yüksek risk eşiğini (%30) aşmaktadır.";
            var action =
                $"Mevcut paket kapsamı ve yenileme koşullarını gözden geçirerek müşteri ölçeğine uygun değer önerisi sunun{regionSuffix}.";

            return new InterventionRecommendationDecision(
                RecommendationType: InterventionRecommendationTypes.PlanValueReview,
                MatchedRuleCode: HighRiskPlanRuleCode,
                PriorityLevel: priority,
                TitleTr: "Plan ve Değer Gözden Geçirmesi",
                ReasonTr: reason,
                SuggestedActionTr: action,
                RuleEngineVersion: EngineVersion,
                EvaluatedSignals: signals);
        }

        // Rule 5: Deterministic fallback -> retention_review
        var fallbackPriority = probability >= DefaultMediumProbability
            ? InterventionRecommendationPriorityLevels.Medium
            : InterventionRecommendationPriorityLevels.Standard;

        var fallbackReason =
            $"Abonelik Top-K kapasite politikası kapsamında seçilmiş olup kayıp olasılığı {pctText} ({mrrText} MRR) düzeyindedir.";
        var fallbackAction =
            $"Standart elde tutma kontrol listesini uygulayarak hesap durumunu ve yaklaşan yenileme takvimini inceleyin{regionSuffix}.";

        return new InterventionRecommendationDecision(
            RecommendationType: InterventionRecommendationTypes.RetentionReview,
            MatchedRuleCode: DefaultRetentionRuleCode,
            PriorityLevel: fallbackPriority,
            TitleTr: "Elde Tutma İncelemesi",
            ReasonTr: fallbackReason,
            SuggestedActionTr: fallbackAction,
            RuleEngineVersion: EngineVersion,
            EvaluatedSignals: signals);
    }

    /// <summary>
    /// Backward-compatible explanation fallback for historical recommendations persisted before
    /// the explainable rule engine was introduced.
    /// </summary>
    public static InterventionRecommendationDecision BuildLegacyFallback(
        string recommendationType,
        InterventionRecommendationInput input)
    {
        var probability = Math.Clamp(input.ChurnProbability, 0m, 1m);
        var pctText = FormatPercent(probability);
        var mrrText = FormatCurrency(Math.Max(0m, input.MrrAmount));
        var regionSuffix = BuildRegionCoordinationSuffix(NormalizeOptional(input.Region));

        var (titleTr, reasonTr, actionTr, priority) = recommendationType switch
        {
            InterventionRecommendationTypes.ExecutiveOutreach => (
                "Yönetici Seviyesinde İletişim",
                $"Kayıp olasılığı {pctText} ve {mrrText} MRR ile üst düzey yönetici iletişimi olarak sınıflandırılmıştır.",
                $"Hesap yöneticisi ve üst düzey yönetici ile yenileme görüşmesi planlayın{regionSuffix}.",
                probability >= StrategicCriticalProbability
                    ? InterventionRecommendationPriorityLevels.Critical
                    : InterventionRecommendationPriorityLevels.High),
            InterventionRecommendationTypes.CsmCheckIn => (
                "Müşteri Başarı (CSM) Görüşmesi",
                $"Kayıp olasılığı {pctText} ve {mrrText} MRR ile CSM değerlendirme görüşmesi olarak sınıflandırılmıştır.",
                $"Müşteri Başarı (CSM) sorumlusu üzerinden değerlendirme görüşmesi başlatın{regionSuffix}.",
                probability >= CommercialHighProbability
                    ? InterventionRecommendationPriorityLevels.High
                    : InterventionRecommendationPriorityLevels.Medium),
            InterventionRecommendationTypes.OnboardingCheckIn => (
                "Erken Dönem Uyum Görüşmesi",
                $"Kayıp olasılığı {pctText} ile erken dönem uyum görüşmesi olarak sınıflandırılmıştır.",
                $"Erken dönem uyum ve kurulum destek görüşmesi planlayın{regionSuffix}.",
                probability >= EarlyTenureHighProbability
                    ? InterventionRecommendationPriorityLevels.High
                    : InterventionRecommendationPriorityLevels.Medium),
            InterventionRecommendationTypes.PlanValueReview => (
                "Plan ve Değer Gözden Geçirmesi",
                $"Kayıp olasılığı {pctText} ve {mrrText} MRR ile plan ve değer gözden geçirmesi olarak sınıflandırılmıştır.",
                $"Paket kapsamı ve yenileme koşullarını gözden geçirin{regionSuffix}.",
                probability >= HighRiskPlanHighProbability
                    ? InterventionRecommendationPriorityLevels.High
                    : InterventionRecommendationPriorityLevels.Medium),
            _ => (
                "Elde Tutma İncelemesi",
                $"Kayıp olasılığı {pctText} ({mrrText} MRR) ile Top-K elde tutma incelemesi kapsamında oluşturulmuştur.",
                $"Standart elde tutma kontrol listesini uygulayarak hesap durumunu inceleyin{regionSuffix}.",
                probability >= DefaultMediumProbability
                    ? InterventionRecommendationPriorityLevels.Medium
                    : InterventionRecommendationPriorityLevels.Standard)
        };

        return new InterventionRecommendationDecision(
            RecommendationType: string.IsNullOrWhiteSpace(recommendationType)
                ? InterventionRecommendationTypes.RetentionReview
                : recommendationType,
            MatchedRuleCode: LegacyFallbackRuleCode,
            PriorityLevel: priority,
            TitleTr: titleTr,
            ReasonTr: reasonTr,
            SuggestedActionTr: actionTr,
            RuleEngineVersion: "legacy",
            EvaluatedSignals: new InterventionRecommendationSignals(
                ChurnProbability: probability,
                Segment: NormalizeOptional(input.Segment),
                MrrAmount: Math.Max(0m, input.MrrAmount),
                PlanName: NormalizeOptional(input.PlanName),
                Seats: input.Seats is > 0 ? input.Seats : null,
                Region: NormalizeOptional(input.Region),
                SubscriptionTenureDays: input.SubscriptionTenureDays is >= 0 ? input.SubscriptionTenureDays : null));
    }

    private static string BuildCommercialProfileLabel(string? segment, string? planName, string mrrText)
    {
        var segmentPart = string.IsNullOrWhiteSpace(segment) ? null : $"{segment} segmenti";
        var planPart = string.IsNullOrWhiteSpace(planName) ? null : $"{planName} planı";

        return (segmentPart, planPart) switch
        {
            (not null, not null) => $"{segmentPart} / {planPart} ({mrrText} MRR)",
            (not null, null) => $"{segmentPart} ({mrrText} MRR)",
            (null, not null) => $"{planPart} ({mrrText} MRR)",
            _ => $"{mrrText} MRR"
        };
    }

    private static string BuildRegionCoordinationSuffix(string? region) =>
        string.IsNullOrWhiteSpace(region)
            ? string.Empty
            : $" ({region} bölgesi hesap ekibiyle koordineli)";

    private static string FormatPercent(decimal probability) =>
        $"%{(probability * 100m).ToString("0.0", TurkishCulture)}";

    private static string FormatCurrency(decimal mrr) =>
        $"${mrr.ToString("N0", TurkishCulture)}";

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool EqualsIgnoreCase(string? left, string right) =>
        !string.IsNullOrWhiteSpace(left)
        && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
