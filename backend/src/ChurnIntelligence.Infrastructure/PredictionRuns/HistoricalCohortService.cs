using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Modeling;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChurnIntelligence.Infrastructure.PredictionRuns;

public sealed class HistoricalCohortService(
    AppDbContext dbContext,
    ITenantContext tenantContext) : IHistoricalCohortService
{
    private const int MaxCategoricalFeatureLength = 64;

    public async Task<HistoricalCohortPreparationResult> PrepareHistoricalCohortAsync(
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var activeModels = await dbContext.ModelVersions
            .AsNoTracking()
            .Where(mv => mv.IsActive)
            .Select(mv => new
            {
                mv.Id,
                mv.Version,
                mv.ArtifactSha256,
                mv.ObservationDate,
                mv.DatasetCutoffDate
            })
            .ToListAsync(cancellationToken);

        if (activeModels.Count == 0)
        {
            return new HistoricalCohortPreparationResult(
                Succeeded: false,
                FailureReason: HistoricalCohortFailureReason.ActiveModelNotFound,
                ErrorMessage: "No active model version was found.",
                ModelVersionId: null,
                Summary: null,
                Records: []);
        }

        if (activeModels.Count > 1)
        {
            return new HistoricalCohortPreparationResult(
                Succeeded: false,
                FailureReason: HistoricalCohortFailureReason.MultipleActiveModelsFound,
                ErrorMessage: $"Expected a single active model version, but found {activeModels.Count}.",
                ModelVersionId: null,
                Summary: null,
                Records: []);
        }

        var activeModel = activeModels[0];
        if (!ArtifactSha256Validator.IsValid(activeModel.ArtifactSha256))
        {
            throw new InvalidOperationException(
                $"Active model version '{activeModel.Version}' does not have a valid lowercase 64-character SHA-256 artifact digest.");
        }

        var observationDate = activeModel.ObservationDate;

        var subscriptionsQuery = dbContext.Subscriptions.AsNoTracking();

        var totalSubscriptions = await subscriptionsQuery.CountAsync(cancellationToken);

        var excludedStartedAfterObservationDate = await subscriptionsQuery.CountAsync(
            s => s.SubscriptionStartDate > observationDate,
            cancellationToken);

        var excludedEndedOnOrBeforeObservationDate = await subscriptionsQuery.CountAsync(
            s => s.SubscriptionStartDate <= observationDate
                 && s.SubscriptionEndDate != null
                 && s.SubscriptionEndDate <= observationDate,
            cancellationToken);

        var eligibleSubscriptions = await subscriptionsQuery.CountAsync(
            s => s.SubscriptionStartDate <= observationDate
                 && (s.SubscriptionEndDate == null || s.SubscriptionEndDate > observationDate),
            cancellationToken);

        var partitionedTotal = eligibleSubscriptions
                               + excludedStartedAfterObservationDate
                               + excludedEndedOnOrBeforeObservationDate;

        if (partitionedTotal != totalSubscriptions)
        {
            throw new InvalidOperationException(
                $"Cohort partition mismatch: total={totalSubscriptions}, partitioned={partitionedTotal}.");
        }

        var joinedRows = await (
                from sub in subscriptionsQuery
                join acc in dbContext.Accounts.AsNoTracking()
                    on sub.AccountId equals acc.Id
                where sub.SubscriptionStartDate <= observationDate
                      && (sub.SubscriptionEndDate == null || sub.SubscriptionEndDate > observationDate)
                orderby sub.Id ascending
                select new
                {
                    SubscriptionId = sub.Id,
                    acc.Segment,
                    acc.AcquisitionChannel,
                    acc.AccountCreatedDate,
                    sub.SubscriptionStartDate,
                    sub.PlanName
                })
            .ToListAsync(cancellationToken);

        if (joinedRows.Count != eligibleSubscriptions)
        {
            throw new InvalidOperationException(
                $"Account join record loss detected: expected {eligibleSubscriptions} eligible subscriptions, but joined {joinedRows.Count}.");
        }

        var records = new List<HistoricalCohortFeatureRecord>(joinedRows.Count);

        foreach (var row in joinedRows)
        {
            var accountAgeDaysAtT0 = observationDate.DayNumber - row.AccountCreatedDate.DayNumber;
            if (accountAgeDaysAtT0 < 0)
            {
                throw new InvalidOperationException(
                    $"Negative account age at T0 ({accountAgeDaysAtT0} days) for subscription '{row.SubscriptionId}'.");
            }

            var subscriptionTenureDaysAtT0 = observationDate.DayNumber - row.SubscriptionStartDate.DayNumber;
            if (subscriptionTenureDaysAtT0 < 0)
            {
                throw new InvalidOperationException(
                    $"Negative subscription tenure at T0 ({subscriptionTenureDaysAtT0} days) for subscription '{row.SubscriptionId}'.");
            }

            ValidateCategoricalFeature(row.Segment, "segment", row.SubscriptionId);
            ValidateCategoricalFeature(row.AcquisitionChannel, "acquisition_channel", row.SubscriptionId);
            ValidateCategoricalFeature(row.PlanName, "plan_name", row.SubscriptionId);

            records.Add(new HistoricalCohortFeatureRecord(
                SubscriptionId: row.SubscriptionId,
                Segment: row.Segment,
                AcquisitionChannel: row.AcquisitionChannel,
                AccountAgeDaysAtT0: accountAgeDaysAtT0,
                SubscriptionTenureDaysAtT0: subscriptionTenureDaysAtT0,
                SubscriptionStartMonth: row.SubscriptionStartDate.Month,
                PlanName: row.PlanName));
        }

        var summary = new HistoricalCohortSummaryDto(
            ModelVersion: activeModel.Version,
            ArtifactSha256: activeModel.ArtifactSha256,
            ObservationDate: observationDate,
            DatasetCutoffDate: activeModel.DatasetCutoffDate,
            TotalSubscriptions: totalSubscriptions,
            EligibleSubscriptions: eligibleSubscriptions,
            ExcludedStartedAfterObservationDate: excludedStartedAfterObservationDate,
            ExcludedEndedOnOrBeforeObservationDate: excludedEndedOnOrBeforeObservationDate,
            PreparedRecordCount: records.Count);

        return new HistoricalCohortPreparationResult(
            Succeeded: true,
            FailureReason: HistoricalCohortFailureReason.None,
            ErrorMessage: null,
            ModelVersionId: activeModel.Id,
            Summary: summary,
            Records: records);
    }

    private static void ValidateCategoricalFeature(
        string value,
        string featureName,
        Guid subscriptionId)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"Categorical feature '{featureName}' is empty or whitespace for subscription '{subscriptionId}'.");
        }

        if (value.Length > MaxCategoricalFeatureLength)
        {
            throw new InvalidOperationException(
                $"Categorical feature '{featureName}' exceeds {MaxCategoricalFeatureLength} characters for subscription '{subscriptionId}'.");
        }
    }

    private void EnsureActiveTenant()
    {
        if (tenantContext.TenantId is not Guid tenantId || tenantId == Guid.Empty)
        {
            throw new InvalidOperationException("An active tenant context is required.");
        }
    }
}
