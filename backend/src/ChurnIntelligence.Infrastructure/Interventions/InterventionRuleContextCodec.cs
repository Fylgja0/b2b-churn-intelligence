using System.Text.Json;
using System.Text.Json.Serialization;
using ChurnIntelligence.Domain.Interventions;

namespace ChurnIntelligence.Infrastructure.Interventions;

internal static class InterventionRuleContextCodec
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = false
    };

    public static string Serialize(
        TopKSelectionResult selection,
        InterventionRecommendationDecision decision)
    {
        var snapshot = new EnrichedTopKRuleContextSnapshot(
            Policy: InterventionRecommendationRuleCodes.TopKPolicyName,
            PolicyVersion: InterventionRecommendationRuleCodes.TopKPolicyVersion,
            CapacityPct: selection.CapacityPct,
            TotalScored: selection.TotalScored,
            SelectedCount: selection.SelectedCount,
            CutoffProbability: selection.CutoffProbability,
            RecommendationEngineVersion: decision.RuleEngineVersion,
            MatchedRuleCode: decision.MatchedRuleCode,
            PriorityLevel: decision.PriorityLevel,
            TitleTr: decision.TitleTr,
            ReasonTr: decision.ReasonTr,
            SuggestedActionTr: decision.SuggestedActionTr,
            Signals: new RuleContextSignalsSnapshot(
                ChurnProbability: decision.EvaluatedSignals.ChurnProbability,
                Segment: decision.EvaluatedSignals.Segment,
                MrrAmount: decision.EvaluatedSignals.MrrAmount,
                PlanName: decision.EvaluatedSignals.PlanName,
                Seats: decision.EvaluatedSignals.Seats,
                Region: decision.EvaluatedSignals.Region,
                SubscriptionTenureDays: decision.EvaluatedSignals.SubscriptionTenureDays));

        return JsonSerializer.Serialize(snapshot, SerializerOptions);
    }

    public static ParsedExplanation ResolveExplanation(
        string? ruleContextJson,
        string recommendationType,
        InterventionRecommendationInput fallbackInput)
    {
        if (!string.IsNullOrWhiteSpace(ruleContextJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(ruleContextJson);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var matchedRuleCode = TryReadNonEmptyString(root, "matched_rule_code");
                    var priorityLevel = TryReadNonEmptyString(root, "priority_level");
                    var titleTr = TryReadNonEmptyString(root, "title_tr");
                    var reasonTr = TryReadNonEmptyString(root, "reason_tr");
                    var suggestedActionTr = TryReadNonEmptyString(root, "suggested_action_tr");

                    if (matchedRuleCode is not null
                        && priorityLevel is not null
                        && titleTr is not null
                        && reasonTr is not null
                        && suggestedActionTr is not null)
                    {
                        return new ParsedExplanation(
                            MatchedRuleCode: matchedRuleCode,
                            PriorityLevel: priorityLevel,
                            TitleTr: titleTr,
                            ReasonTr: reasonTr,
                            SuggestedActionTr: suggestedActionTr);
                    }
                }
            }
            catch (JsonException)
            {
                // Fall back cleanly for legacy or malformed JSON records.
            }
        }

        var fallback = InterventionRecommendationRuleEngine.BuildLegacyFallback(
            recommendationType,
            fallbackInput);

        return new ParsedExplanation(
            MatchedRuleCode: fallback.MatchedRuleCode,
            PriorityLevel: fallback.PriorityLevel,
            TitleTr: fallback.TitleTr,
            ReasonTr: fallback.ReasonTr,
            SuggestedActionTr: fallback.SuggestedActionTr);
    }

    private static string? TryReadNonEmptyString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = prop.GetString()?.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    internal sealed record ParsedExplanation(
        string MatchedRuleCode,
        string PriorityLevel,
        string TitleTr,
        string ReasonTr,
        string SuggestedActionTr);

    private sealed record RuleContextSignalsSnapshot(
        [property: JsonPropertyName("churn_probability")] decimal ChurnProbability,
        [property: JsonPropertyName("segment")] string? Segment,
        [property: JsonPropertyName("mrr_amount")] decimal MrrAmount,
        [property: JsonPropertyName("plan_name")] string? PlanName,
        [property: JsonPropertyName("seats")] int? Seats,
        [property: JsonPropertyName("region")] string? Region,
        [property: JsonPropertyName("subscription_tenure_days")] int? SubscriptionTenureDays);

    private sealed record EnrichedTopKRuleContextSnapshot(
        [property: JsonPropertyName("policy")] string Policy,
        [property: JsonPropertyName("policy_version")] string PolicyVersion,
        [property: JsonPropertyName("capacity_pct")] int CapacityPct,
        [property: JsonPropertyName("total_scored")] int TotalScored,
        [property: JsonPropertyName("selected_count")] int SelectedCount,
        [property: JsonPropertyName("cutoff_probability")] decimal CutoffProbability,
        [property: JsonPropertyName("recommendation_engine_version")] string RecommendationEngineVersion,
        [property: JsonPropertyName("matched_rule_code")] string MatchedRuleCode,
        [property: JsonPropertyName("priority_level")] string PriorityLevel,
        [property: JsonPropertyName("title_tr")] string TitleTr,
        [property: JsonPropertyName("reason_tr")] string ReasonTr,
        [property: JsonPropertyName("suggested_action_tr")] string SuggestedActionTr,
        [property: JsonPropertyName("signals")] RuleContextSignalsSnapshot Signals);
}
