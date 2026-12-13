using System.Text.Json;
using System.Text.Json.Serialization;
using ChurnIntelligence.Application.Abstractions.MlInference;
using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Modeling;
using ChurnIntelligence.Infrastructure.MlInference;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChurnIntelligence.Infrastructure.PredictionRuns;

public sealed class PredictionRunExecutionService(
    AppDbContext dbContext,
    ITenantContext tenantContext,
    IHistoricalCohortService historicalCohortService,
    IChurnInferenceClient churnInferenceClient,
    TimeProvider timeProvider,
    ILogger<PredictionRunExecutionService> logger) : IPredictionRunExecutionService
{
    public const string HistoricalSimulationRunType = "historical_simulation";
    public const string HistoricalDemoRunType = "historical_demo";
    public const string RunningStatus = "running";
    public const string CompletedStatus = "completed";
    public const string FailedStatus = "failed";

    private const int ProbabilityScale = 6;
    private const int MaxErrorMessageLength = 500;
    private static readonly TimeSpan CancellationCleanupTimeout = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = false
    };

    public Task<HistoricalSimulationExecutionResult> ExecuteHistoricalSimulationAsync(
        ExecuteHistoricalSimulationCommand command,
        CancellationToken cancellationToken = default) =>
        ExecuteCohortRunAsync(
            command,
            HistoricalSimulationRunType,
            historicalCohortService.PrepareHistoricalCohortAsync,
            cancellationToken);

    public Task<HistoricalSimulationExecutionResult> ExecuteHistoricalDemoAsync(
        ExecuteHistoricalSimulationCommand command,
        CancellationToken cancellationToken = default) =>
        ExecuteCohortRunAsync(
            command,
            HistoricalDemoRunType,
            historicalCohortService.PrepareHistoricalDemoCohortAsync,
            cancellationToken);

    private async Task<HistoricalSimulationExecutionResult> ExecuteCohortRunAsync(
        ExecuteHistoricalSimulationCommand command,
        string runType,
        Func<CancellationToken, Task<HistoricalCohortPreparationResult>> prepareCohortAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var tenantId = EnsureActiveTenant();

        if (command.InitiatedByUserId == Guid.Empty)
        {
            throw new ArgumentException("InitiatedByUserId must be a non-empty GUID.", nameof(command));
        }

        var preparation = await prepareCohortAsync(cancellationToken);

        if (!preparation.Succeeded)
        {
            return new HistoricalSimulationExecutionResult(
                RunCreated: false,
                PredictionRunId: null,
                Status: null,
                TotalScored: 0,
                PreparationFailureReason: preparation.FailureReason,
                ErrorMessage: preparation.ErrorMessage);
        }

        if (preparation.ModelVersionId is not Guid modelVersionId || modelVersionId == Guid.Empty)
        {
            throw new InvalidOperationException("Prepared historical cohort is missing a valid ModelVersionId.");
        }

        if (preparation.Summary is null)
        {
            throw new InvalidOperationException("Prepared historical cohort is missing summary metadata.");
        }

        var summary = preparation.Summary;
        if (!ArtifactSha256Validator.IsValid(summary.ArtifactSha256))
        {
            throw new InvalidOperationException(
                "Prepared historical cohort is missing a valid lowercase 64-character SHA-256 ArtifactSha256.");
        }

        var startedAt = timeProvider.GetUtcNow();

        var runConfig = new HistoricalSimulationRunConfig(
            BatchSize: ChurnInferenceHttpClient.MaxBatchSize,
            PreparedRecordCount: summary.PreparedRecordCount,
            EligibleSubscriptions: summary.EligibleSubscriptions,
            ExcludedStartedAfterObservationDate: summary.ExcludedStartedAfterObservationDate,
            ExcludedEndedOnOrBeforeObservationDate: summary.ExcludedEndedOnOrBeforeObservationDate,
            ModelVersion: summary.ModelVersion,
            ObservationDate: summary.ObservationDate,
            DatasetCutoffDate: summary.DatasetCutoffDate,
            ValidationStatus: summary.ValidationStatus,
            IsDemo: string.Equals(runType, HistoricalDemoRunType, StringComparison.Ordinal));

        var run = new PredictionRun
        {
            TenantId = tenantId,
            ModelVersionId = modelVersionId,
            InitiatedByUserId = command.InitiatedByUserId,
            RunType = runType,
            ObservationDate = summary.ObservationDate,
            Status = RunningStatus,
            TotalScored = 0,
            RunConfig = JsonSerializer.Serialize(runConfig, SerializerOptions),
            ErrorMessage = null,
            StartedAt = startedAt,
            CompletedAt = null,
            CreatedAt = startedAt
        };

        dbContext.PredictionRuns.Add(run);
        await dbContext.SaveChangesAsync(cancellationToken);

        var isPersistingFinalResults = false;

        try
        {
            if (preparation.Records.Count == 0)
            {
                run.Status = CompletedStatus;
                run.TotalScored = 0;
                run.CompletedAt = GetCompletedAt(startedAt);
                run.ErrorMessage = null;

                isPersistingFinalResults = true;
                await dbContext.SaveChangesAsync(cancellationToken);

                return new HistoricalSimulationExecutionResult(
                    RunCreated: true,
                    PredictionRunId: run.Id,
                    Status: CompletedStatus,
                    TotalScored: 0,
                    PreparationFailureReason: HistoricalCohortFailureReason.None,
                    ErrorMessage: null);
            }

            var scoredItems = await ScoreCohortSequentiallyAsync(
                preparation.Records,
                summary.ModelVersion,
                summary.ArtifactSha256,
                cancellationToken);

            var rankedItems = scoredItems
                .OrderByDescending(x => x.ChurnProbability)
                .ThenBy(x => x.SubscriptionId)
                .ToList();

            var scoredAt = timeProvider.GetUtcNow();
            var predictions = new List<ChurnPrediction>(rankedItems.Count);

            for (var i = 0; i < rankedItems.Count; i++)
            {
                var item = rankedItems[i];
                predictions.Add(new ChurnPrediction
                {
                    TenantId = tenantId,
                    PredictionRunId = run.Id,
                    SubscriptionId = item.SubscriptionId,
                    ChurnProbability = item.ChurnProbability,
                    RankPosition = i + 1,
                    InputFeatures = JsonSerializer.Serialize(item.InferenceRecord, SerializerOptions),
                    ScoredAt = scoredAt,
                    CreatedAt = scoredAt
                });
            }

            dbContext.ChurnPredictions.AddRange(predictions);
            run.Status = CompletedStatus;
            run.TotalScored = predictions.Count;
            run.CompletedAt = GetCompletedAt(startedAt);
            run.ErrorMessage = null;

            isPersistingFinalResults = true;
            await dbContext.SaveChangesAsync(cancellationToken);

            return new HistoricalSimulationExecutionResult(
                RunCreated: true,
                PredictionRunId: run.Id,
                Status: CompletedStatus,
                TotalScored: predictions.Count,
                PreparationFailureReason: HistoricalCohortFailureReason.None,
                ErrorMessage: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "Prediction run {PredictionRunId} for tenant {TenantId} was cancelled before completion.",
                run.Id,
                tenantId);

            DetachPendingPredictions();
            ApplyFailedState(run, startedAt, "Prediction run was cancelled before completion.");

            try
            {
                using var cleanupCts = new CancellationTokenSource(CancellationCleanupTimeout);
                await dbContext.SaveChangesAsync(cleanupCts.Token);
            }
            catch (Exception cleanupEx)
            {
                logger.LogError(
                    cleanupEx,
                    "Failed to persist cancelled status for prediction run {PredictionRunId} (tenant {TenantId}).",
                    run.Id,
                    tenantId);
            }

            throw;
        }
        catch (ChurnInferenceException ex)
        {
            logger.LogWarning(
                ex,
                "ML inference failed during prediction run {PredictionRunId} for tenant {TenantId}.",
                run.Id,
                tenantId);

            var safeMessage = SanitizeErrorMessage(
                ex.Message,
                "ML inference failed during prediction run execution.");

            return await PersistFailureAsync(run, startedAt, safeMessage);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Prediction run {PredictionRunId} for tenant {TenantId} failed unexpectedly.",
                run.Id,
                tenantId);

            var safeMessage = isPersistingFinalResults
                ? "Prediction run failed while persisting prediction results."
                : "Prediction run failed due to an unexpected error.";

            return await PersistFailureAsync(run, startedAt, safeMessage);
        }
    }

    private async Task<List<ScoredCohortItem>> ScoreCohortSequentiallyAsync(
        IReadOnlyList<HistoricalCohortFeatureRecord> records,
        string expectedModelVersion,
        string expectedArtifactSha256,
        CancellationToken cancellationToken)
    {
        const int batchSize = ChurnInferenceHttpClient.MaxBatchSize;
        var scoredItems = new List<ScoredCohortItem>(records.Count);
        var seenSubscriptionIds = new HashSet<Guid>(records.Count);

        for (var offset = 0; offset < records.Count; offset += batchSize)
        {
            var count = Math.Min(batchSize, records.Count - offset);
            var batchRecords = new List<HistoricalCohortFeatureRecord>(count);
            var inferenceRecords = new List<ChurnInferenceRecord>(count);

            for (var i = 0; i < count; i++)
            {
                var record = records[offset + i];
                if (!seenSubscriptionIds.Add(record.SubscriptionId))
                {
                    throw new InvalidOperationException(
                        $"Duplicate subscription '{record.SubscriptionId}' detected in prepared cohort.");
                }

                batchRecords.Add(record);
                inferenceRecords.Add(new ChurnInferenceRecord(
                    Segment: record.Segment,
                    AcquisitionChannel: record.AcquisitionChannel,
                    AccountAgeDaysAtT0: record.AccountAgeDaysAtT0,
                    SubscriptionTenureDaysAtT0: record.SubscriptionTenureDaysAtT0,
                    SubscriptionStartMonth: record.SubscriptionStartMonth,
                    PlanName: record.PlanName));
            }

            var response = await churnInferenceClient.PredictAsync(inferenceRecords, cancellationToken);

            ValidateInferenceResponse(response, expectedModelVersion, expectedArtifactSha256, count);

            for (var i = 0; i < count; i++)
            {
                var rawProbability = response.Predictions[i].ChurnProbability;
                var roundedProbability = RoundProbability(rawProbability);

                scoredItems.Add(new ScoredCohortItem(
                    SubscriptionId: batchRecords[i].SubscriptionId,
                    InferenceRecord: inferenceRecords[i],
                    ChurnProbability: roundedProbability));
            }
        }

        return scoredItems;
    }

    private static void ValidateInferenceResponse(
        ChurnInferenceResponse? response,
        string expectedModelVersion,
        string expectedArtifactSha256,
        int expectedCount)
    {
        if (response is null)
        {
            throw new ChurnInferenceException("ML inference service returned an empty response.");
        }

        if (string.IsNullOrWhiteSpace(response.ModelVersion))
        {
            throw new ChurnInferenceException("ML inference response is missing a valid model_version.");
        }

        if (!string.Equals(response.ModelVersion, expectedModelVersion, StringComparison.Ordinal))
        {
            throw new ChurnInferenceException(
                $"ML inference model_version mismatch: expected '{expectedModelVersion}', received '{response.ModelVersion}'.");
        }

        if (!ArtifactSha256Validator.IsValid(response.ArtifactSha256))
        {
            throw new ChurnInferenceException("ML inference response is missing a valid artifact_sha256.");
        }

        if (!string.Equals(response.ArtifactSha256, expectedArtifactSha256, StringComparison.Ordinal))
        {
            throw new ChurnInferenceException(
                "ML inference artifact_sha256 mismatch: inference artifact digest does not match the active model version.");
        }

        if (response.Predictions is null)
        {
            throw new ChurnInferenceException("ML inference response is missing predictions.");
        }

        if (response.Predictions.Count != expectedCount)
        {
            throw new ChurnInferenceException(
                $"ML inference prediction count mismatch: expected {expectedCount}, received {response.Predictions.Count}.");
        }

        for (var i = 0; i < response.Predictions.Count; i++)
        {
            var prediction = response.Predictions[i];
            if (prediction is null)
            {
                throw new ChurnInferenceException("ML inference response contains a null prediction item.");
            }

            var probability = prediction.ChurnProbability;
            if (double.IsNaN(probability) || double.IsInfinity(probability) || probability < 0.0 || probability > 1.0)
            {
                throw new ChurnInferenceException(
                    "ML inference response contains an invalid churn_probability value.");
            }
        }
    }

    private static decimal RoundProbability(double probability)
    {
        var decimalValue = Convert.ToDecimal(probability);
        var rounded = Math.Round(decimalValue, ProbabilityScale, MidpointRounding.AwayFromZero);

        if (rounded < 0m || rounded > 1m)
        {
            throw new ChurnInferenceException(
                "ML inference response contains an out-of-range churn_probability value.");
        }

        return rounded;
    }

    private async Task<HistoricalSimulationExecutionResult> PersistFailureAsync(
        PredictionRun run,
        DateTimeOffset startedAt,
        string safeMessage)
    {
        DetachPendingPredictions();
        ApplyFailedState(run, startedAt, safeMessage);

        try
        {
            using var cleanupCts = new CancellationTokenSource(CancellationCleanupTimeout);
            await dbContext.SaveChangesAsync(cleanupCts.Token);
        }
        catch (Exception fallbackEx)
        {
            logger.LogError(
                fallbackEx,
                "Failed to persist failed status for prediction run {PredictionRunId} (tenant {TenantId}).",
                run.Id,
                run.TenantId);
            throw;
        }

        return new HistoricalSimulationExecutionResult(
            RunCreated: true,
            PredictionRunId: run.Id,
            Status: FailedStatus,
            TotalScored: 0,
            PreparationFailureReason: HistoricalCohortFailureReason.None,
            ErrorMessage: safeMessage);
    }

    private void DetachPendingPredictions()
    {
        var pendingPredictions = dbContext.ChangeTracker
            .Entries<ChurnPrediction>()
            .Where(e => e.State == EntityState.Added)
            .ToList();

        foreach (var entry in pendingPredictions)
        {
            entry.State = EntityState.Detached;
        }
    }

    private void ApplyFailedState(PredictionRun run, DateTimeOffset startedAt, string safeMessage)
    {
        run.Status = FailedStatus;
        run.TotalScored = 0;
        run.CompletedAt = GetCompletedAt(startedAt);
        run.ErrorMessage = safeMessage;
    }

    private DateTimeOffset GetCompletedAt(DateTimeOffset startedAt)
    {
        var now = timeProvider.GetUtcNow();
        return now < startedAt ? startedAt : now;
    }

    private static string SanitizeErrorMessage(string? message, string fallback)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return fallback;
        }

        var singleLine = message
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(singleLine))
        {
            return fallback;
        }

        return singleLine.Length <= MaxErrorMessageLength
            ? singleLine
            : singleLine[..MaxErrorMessageLength];
    }

    private Guid EnsureActiveTenant()
    {
        if (tenantContext.TenantId is not Guid tenantId || tenantId == Guid.Empty)
        {
            throw new InvalidOperationException("An active tenant context is required.");
        }

        return tenantId;
    }

    private sealed record ScoredCohortItem(
        Guid SubscriptionId,
        ChurnInferenceRecord InferenceRecord,
        decimal ChurnProbability);

    private sealed record HistoricalSimulationRunConfig(
        [property: JsonPropertyName("batch_size")] int BatchSize,
        [property: JsonPropertyName("prepared_record_count")] int PreparedRecordCount,
        [property: JsonPropertyName("eligible_subscriptions")] int EligibleSubscriptions,
        [property: JsonPropertyName("excluded_started_after_observation_date")] int ExcludedStartedAfterObservationDate,
        [property: JsonPropertyName("excluded_ended_on_or_before_observation_date")] int ExcludedEndedOnOrBeforeObservationDate,
        [property: JsonPropertyName("model_version")] string ModelVersion,
        [property: JsonPropertyName("observation_date")] DateOnly ObservationDate,
        [property: JsonPropertyName("dataset_cutoff_date")] DateOnly DatasetCutoffDate,
        [property: JsonPropertyName("validation_status")] string ValidationStatus,
        [property: JsonPropertyName("is_demo")] bool IsDemo);
}
