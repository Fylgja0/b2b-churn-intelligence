using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Modeling;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure.PredictionRuns;

public sealed class HistoricalCohortService(
    AppDbContext dbContext,
    ITenantContext tenantContext,
    IHostEnvironment? hostEnvironment = null,
    IOptions<PredictionRunOptions>? predictionRunOptions = null) : IHistoricalCohortService
{
    public const string PrototypeHistoricalDemoCandidateStatus = "prototype_historical_demo_candidate";
    private const int MaxCategoricalFeatureLength = 64;

    public async Task<HistoricalCohortPreparationResult> PrepareHistoricalCohortAsync(
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var activeModels = await dbContext.ModelVersions
            .AsNoTracking()
            .Where(mv => mv.IsActive)
            .Select(mv => new SelectedModelVersion(
                mv.Id,
                mv.Version,
                mv.ArtifactSha256,
                mv.ObservationDate,
                mv.DatasetCutoffDate,
                mv.ValidationStatus))
            .ToListAsync(cancellationToken);

        if (activeModels.Count == 0)
        {
            return Failure(
                HistoricalCohortFailureReason.ActiveModelNotFound,
                "No active model version was found.");
        }

        if (activeModels.Count > 1)
        {
            return Failure(
                HistoricalCohortFailureReason.MultipleActiveModelsFound,
                $"Expected a single active model version, but found {activeModels.Count}.");
        }

        var activeModel = activeModels[0];
        if (!ModelValidationStatuses.IsPromotionEligible(activeModel.ValidationStatus))
        {
            return Failure(
                HistoricalCohortFailureReason.ActiveModelNotValidated,
                $"Active model version '{activeModel.Version}' has validation status '{activeModel.ValidationStatus}' and is not validated for historical simulation.");
        }

        return await PrepareCohortFromModelAsync(
            activeModel,
            runType: PredictionRunExecutionService.HistoricalSimulationRunType,
            isDemo: false,
            cancellationToken);
    }

    public async Task<HistoricalCohortPreparationResult> PrepareHistoricalDemoCohortAsync(
        CancellationToken cancellationToken = default)
    {
        EnsureActiveTenant();

        var isAllowedEnvironment =
            hostEnvironment?.IsDevelopment() == true ||
            hostEnvironment?.IsEnvironment("Exhibition") == true;
        var isFlagEnabled = predictionRunOptions?.Value.EnableHistoricalDemo == true;
        if (!isAllowedEnvironment || !isFlagEnabled)
        {
            return Failure(
                HistoricalCohortFailureReason.HistoricalDemoDisabled,
                "Historical prototype demo mode is disabled. It requires Development or Exhibition environment and PredictionRuns:EnableHistoricalDemo=true.");
        }

        var demoCandidates = await dbContext.ModelVersions
            .AsNoTracking()
            .Where(mv => !mv.IsActive && mv.ValidationStatus == PrototypeHistoricalDemoCandidateStatus)
            .Select(mv => new SelectedModelVersion(
                mv.Id,
                mv.Version,
                mv.ArtifactSha256,
                mv.ObservationDate,
                mv.DatasetCutoffDate,
                mv.ValidationStatus))
            .ToListAsync(cancellationToken);

        if (demoCandidates.Count == 0)
        {
            return Failure(
                HistoricalCohortFailureReason.DemoCandidateNotFound,
                "No inactive prototype historical demo candidate model version was found.");
        }

        if (demoCandidates.Count > 1)
        {
            return Failure(
                HistoricalCohortFailureReason.MultipleDemoCandidatesFound,
                $"Expected a single inactive prototype historical demo candidate model version, but found {demoCandidates.Count}.");
        }

        return await PrepareCohortFromModelAsync(
            demoCandidates[0],
            runType: PredictionRunExecutionService.HistoricalDemoRunType,
            isDemo: true,
            cancellationToken);
    }

    private async Task<HistoricalCohortPreparationResult> PrepareCohortFromModelAsync(
        SelectedModelVersion selectedModel,
        string runType,
        bool isDemo,
        CancellationToken cancellationToken)
    {
        if (!ArtifactSha256Validator.IsValid(selectedModel.ArtifactSha256))
        {
            throw new InvalidOperationException(
                $"Model version '{selectedModel.Version}' does not have a valid lowercase 64-character SHA-256 artifact digest.");
        }

        var observationDate = selectedModel.ObservationDate;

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
            ModelVersion: selectedModel.Version,
            ArtifactSha256: selectedModel.ArtifactSha256,
            ObservationDate: observationDate,
            DatasetCutoffDate: selectedModel.DatasetCutoffDate,
            TotalSubscriptions: totalSubscriptions,
            EligibleSubscriptions: eligibleSubscriptions,
            ExcludedStartedAfterObservationDate: excludedStartedAfterObservationDate,
            ExcludedEndedOnOrBeforeObservationDate: excludedEndedOnOrBeforeObservationDate,
            PreparedRecordCount: records.Count,
            ValidationStatus: selectedModel.ValidationStatus,
            RunType: runType,
            IsDemo: isDemo);

        return new HistoricalCohortPreparationResult(
            Succeeded: true,
            FailureReason: HistoricalCohortFailureReason.None,
            ErrorMessage: null,
            ModelVersionId: selectedModel.Id,
            Summary: summary,
            Records: records);
    }

    private static HistoricalCohortPreparationResult Failure(
        HistoricalCohortFailureReason reason,
        string errorMessage) =>
        new(
            Succeeded: false,
            FailureReason: reason,
            ErrorMessage: errorMessage,
            ModelVersionId: null,
            Summary: null,
            Records: []);

    private sealed record SelectedModelVersion(
        Guid Id,
        string Version,
        string ArtifactSha256,
        DateOnly ObservationDate,
        DateOnly DatasetCutoffDate,
        string ValidationStatus);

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
