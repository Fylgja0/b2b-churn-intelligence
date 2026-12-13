using System.Net;
using System.Text.Json;
using ChurnIntelligence.Application.Abstractions.MlInference;
using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.MlInference;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.PredictionRuns;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ChurnIntelligence.Tests.PredictionRuns;

public sealed class PredictionRunExecutionServiceTests
{
    private static readonly DateOnly ObservationDate = new(2024, 12, 31);
    private static readonly DateOnly DatasetCutoffDate = new(2025, 12, 31);
    private const string DefaultModelVersion = "1.0.0-prototype";
    private static readonly string DefaultArtifactSha256 = new('a', 64);

    private sealed class FixedTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class StubHistoricalCohortService(HistoricalCohortPreparationResult result) : IHistoricalCohortService
    {
        public int CallCount { get; private set; }

        public Task<HistoricalCohortPreparationResult> PrepareHistoricalCohortAsync(
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(result);
        }

        public Task<HistoricalCohortPreparationResult> PrepareHistoricalDemoCohortAsync(
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(result);
        }
    }

    private sealed class FakeChurnInferenceClient(
        Func<IReadOnlyList<ChurnInferenceRecord>, int, CancellationToken, Task<ChurnInferenceResponse>> handler)
        : IChurnInferenceClient
    {
        private int _activeCalls;
        public int CallCount { get; private set; }
        public int MaxObservedConcurrency { get; private set; }
        public List<IReadOnlyList<ChurnInferenceRecord>> ReceivedBatches { get; } = [];

        public async Task<ChurnInferenceResponse> PredictAsync(
            IReadOnlyList<ChurnInferenceRecord> records,
            CancellationToken cancellationToken = default)
        {
            var currentConcurrency = Interlocked.Increment(ref _activeCalls);
            if (currentConcurrency > MaxObservedConcurrency)
            {
                MaxObservedConcurrency = currentConcurrency;
            }

            try
            {
                CallCount++;
                ReceivedBatches.Add(records.ToList());
                return await handler(records, CallCount, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _activeCalls);
            }
        }
    }

    private sealed class FailingSaveChangesInterceptor(Func<int, Exception?> failureFactory) : SaveChangesInterceptor
    {
        public int SaveAttempts { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            SaveAttempts++;
            var exception = failureFactory(SaveAttempts);
            if (exception is not null)
            {
                throw exception;
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private static AppDbContext CreateInMemoryDb(
        TenantContext tenantContext,
        string? dbName = null,
        params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(dbName ?? $"exec-unit-{Guid.NewGuid():N}");

        if (interceptors.Length > 0)
        {
            builder.AddInterceptors(interceptors);
        }

        return new AppDbContext(builder.Options, tenantContext);
    }

    private static TenantContext CreateTenantContext(Guid tenantId)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, TenantRoles.Owner);
        return ctx;
    }

    private static HistoricalCohortPreparationResult CreatePreparedCohort(
        Guid modelVersionId,
        IReadOnlyList<HistoricalCohortFeatureRecord> records,
        string modelVersion = DefaultModelVersion,
        string? artifactSha256 = null,
        int excludedAfter = 2,
        int excludedEnded = 3)
    {
        var summary = new HistoricalCohortSummaryDto(
            ModelVersion: modelVersion,
            ArtifactSha256: artifactSha256 ?? DefaultArtifactSha256,
            ObservationDate: ObservationDate,
            DatasetCutoffDate: DatasetCutoffDate,
            TotalSubscriptions: records.Count + excludedAfter + excludedEnded,
            EligibleSubscriptions: records.Count,
            ExcludedStartedAfterObservationDate: excludedAfter,
            ExcludedEndedOnOrBeforeObservationDate: excludedEnded,
            PreparedRecordCount: records.Count);

        return new HistoricalCohortPreparationResult(
            Succeeded: true,
            FailureReason: HistoricalCohortFailureReason.None,
            ErrorMessage: null,
            ModelVersionId: modelVersionId,
            Summary: summary,
            Records: records);
    }

    private static HistoricalCohortFeatureRecord CreateFeatureRecord(
        Guid? subscriptionId = null,
        string segment = "enterprise",
        string acquisitionChannel = "referral",
        int accountAgeDays = 730,
        int subscriptionTenureDays = 450,
        int startMonth = 3,
        string planName = "Growth") =>
        new(
            SubscriptionId: subscriptionId ?? Guid.CreateVersion7(),
            Segment: segment,
            AcquisitionChannel: acquisitionChannel,
            AccountAgeDaysAtT0: accountAgeDays,
            SubscriptionTenureDaysAtT0: subscriptionTenureDays,
            SubscriptionStartMonth: startMonth,
            PlanName: planName);

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldCompleteSingleBatch_PersistPredictions_AndPreserveExactFeatures()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();
        var sub1 = Guid.Parse("00000000-0000-0000-0000-000000000010");
        var sub2 = Guid.Parse("00000000-0000-0000-0000-000000000020");

        var records = new[]
        {
            CreateFeatureRecord(sub1, segment: "SMB", acquisitionChannel: "organic", accountAgeDays: 100, subscriptionTenureDays: 50, startMonth: 11, planName: "Starter"),
            CreateFeatureRecord(sub2, segment: "enterprise", acquisitionChannel: "paid_search", accountAgeDays: 500, subscriptionTenureDays: 300, startMonth: 3, planName: "Scale")
        };

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(new DateTimeOffset(2025, 3, 1, 10, 0, 0, TimeSpan.Zero));
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, records));
        var inference = new FakeChurnInferenceClient((batch, _, _) =>
        {
            time.Advance(TimeSpan.FromSeconds(2));
            return Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                DefaultArtifactSha256,
                [
                    new ChurnInferencePrediction(0.25),
                    new ChurnInferencePrediction(0.85)
                ]));
        });

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.True(result.RunCreated);
        Assert.NotNull(result.PredictionRunId);
        Assert.Equal("completed", result.Status);
        Assert.Equal(2, result.TotalScored);
        Assert.Equal(HistoricalCohortFailureReason.None, result.PreparationFailureReason);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(1, inference.CallCount);

        // Exact categorical values preserved
        Assert.Equal("SMB", inference.ReceivedBatches[0][0].Segment);
        Assert.Equal("Starter", inference.ReceivedBatches[0][0].PlanName);
        Assert.Equal("enterprise", inference.ReceivedBatches[0][1].Segment);
        Assert.Equal("paid_search", inference.ReceivedBatches[0][1].AcquisitionChannel);

        var persistedRun = await db.PredictionRuns.SingleAsync(r => r.Id == result.PredictionRunId);
        Assert.Equal(tenantId, persistedRun.TenantId);
        Assert.Equal(modelVersionId, persistedRun.ModelVersionId);
        Assert.Equal(userId, persistedRun.InitiatedByUserId);
        Assert.Equal("historical_simulation", persistedRun.RunType);
        Assert.Equal(ObservationDate, persistedRun.ObservationDate);
        Assert.Equal("completed", persistedRun.Status);
        Assert.Equal(2, persistedRun.TotalScored);
        Assert.Null(persistedRun.ErrorMessage);
        Assert.NotNull(persistedRun.StartedAt);
        Assert.NotNull(persistedRun.CompletedAt);
        Assert.True(persistedRun.CompletedAt >= persistedRun.StartedAt);

        // Verify RunConfig JSON metadata
        Assert.NotNull(persistedRun.RunConfig);
        using (var configDoc = JsonDocument.Parse(persistedRun.RunConfig))
        {
            var root = configDoc.RootElement;
            Assert.Equal(ChurnInferenceHttpClient.MaxBatchSize, root.GetProperty("batch_size").GetInt32());
            Assert.Equal(2, root.GetProperty("prepared_record_count").GetInt32());
            Assert.Equal(2, root.GetProperty("eligible_subscriptions").GetInt32());
            Assert.Equal(2, root.GetProperty("excluded_started_after_observation_date").GetInt32());
            Assert.Equal(3, root.GetProperty("excluded_ended_on_or_before_observation_date").GetInt32());
            Assert.Equal(DefaultModelVersion, root.GetProperty("model_version").GetString());
            Assert.Equal("2024-12-31", root.GetProperty("observation_date").GetString());
            Assert.Equal("2025-12-31", root.GetProperty("dataset_cutoff_date").GetString());
        }

        // Verify persisted predictions ranked descending by probability
        var predictions = await db.ChurnPredictions
            .OrderBy(p => p.RankPosition)
            .ToListAsync();

        Assert.Equal(2, predictions.Count);
        Assert.Equal(sub2, predictions[0].SubscriptionId);
        Assert.Equal(1, predictions[0].RankPosition);
        Assert.Equal(0.850000m, predictions[0].ChurnProbability);

        Assert.Equal(sub1, predictions[1].SubscriptionId);
        Assert.Equal(2, predictions[1].RankPosition);
        Assert.Equal(0.250000m, predictions[1].ChurnProbability);

        // Verify InputFeatures JSON matches 6-field snake_case schema
        using var featDoc = JsonDocument.Parse(predictions[1].InputFeatures);
        var featRoot = featDoc.RootElement;
        Assert.Equal("SMB", featRoot.GetProperty("segment").GetString());
        Assert.Equal("organic", featRoot.GetProperty("acquisition_channel").GetString());
        Assert.Equal(100, featRoot.GetProperty("account_age_days_at_t0").GetInt32());
        Assert.Equal(50, featRoot.GetProperty("subscription_tenure_days_at_t0").GetInt32());
        Assert.Equal(11, featRoot.GetProperty("subscription_start_month").GetInt32());
        Assert.Equal("Starter", featRoot.GetProperty("plan_name").GetString());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldSendTwoSequentialBatches_For1242Records_AndPreserveBatchOrder()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        const int totalRecords = 1242;
        var records = Enumerable.Range(0, totalRecords)
            .Select(i => CreateFeatureRecord(
                subscriptionId: Guid.Parse($"00000000-0000-0000-0000-{i + 1:D12}"),
                accountAgeDays: i + 10,
                subscriptionTenureDays: i + 5,
                startMonth: (i % 12) + 1))
            .ToList();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(new DateTimeOffset(2025, 3, 1, 10, 0, 0, TimeSpan.Zero));
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, records));

        var inference = new FakeChurnInferenceClient(async (batch, _, _) =>
        {
            await Task.Yield();
            var preds = batch
                .Select(r => new ChurnInferencePrediction(r.AccountAgeDaysAtT0 / 2000.0))
                .ToList();
            return new ChurnInferenceResponse(DefaultModelVersion, DefaultArtifactSha256, preds);
        });

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.True(result.RunCreated);
        Assert.Equal("completed", result.Status);
        Assert.Equal(totalRecords, result.TotalScored);

        // Two sequential batches: 1000 then 242
        Assert.Equal(2, inference.CallCount);
        Assert.Equal(1, inference.MaxObservedConcurrency);
        Assert.Equal(1000, inference.ReceivedBatches[0].Count);
        Assert.Equal(242, inference.ReceivedBatches[1].Count);

        // Batch order preserved (accountAgeDays goes 10..1009 in batch 1, 1010..1251 in batch 2)
        Assert.Equal(10, inference.ReceivedBatches[0][0].AccountAgeDaysAtT0);
        Assert.Equal(1009, inference.ReceivedBatches[0][999].AccountAgeDaysAtT0);
        Assert.Equal(1010, inference.ReceivedBatches[1][0].AccountAgeDaysAtT0);
        Assert.Equal(1251, inference.ReceivedBatches[1][241].AccountAgeDaysAtT0);

        var persistedPredictions = await db.ChurnPredictions
            .OrderBy(p => p.RankPosition)
            .ToListAsync();

        Assert.Equal(totalRecords, persistedPredictions.Count);
        Assert.Equal(1, persistedPredictions[0].RankPosition);
        Assert.Equal(totalRecords, persistedPredictions[^1].RankPosition);
        // Highest accountAgeDays (index 1241) had highest probability
        Assert.Equal(records[^1].SubscriptionId, persistedPredictions[0].SubscriptionId);
        Assert.Equal(records[0].SubscriptionId, persistedPredictions[^1].SubscriptionId);
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldFailRunWithoutPersistingPredictions_WhenModelVersionMismatchesCaseSensitively()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(new DateTimeOffset(2025, 3, 1, 10, 0, 0, TimeSpan.Zero));
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, [CreateFeatureRecord()]));

        // Case-only difference must be rejected
        var inference = new FakeChurnInferenceClient((_, _, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                "1.0.0-PROTOTYPE",
                DefaultArtifactSha256,
                [new ChurnInferencePrediction(0.5)])));

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.True(result.RunCreated);
        Assert.NotNull(result.PredictionRunId);
        Assert.Equal("failed", result.Status);
        Assert.Equal(0, result.TotalScored);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("model_version", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var persistedRun = await db.PredictionRuns.SingleAsync();
        Assert.Equal("failed", persistedRun.Status);
        Assert.Equal(0, persistedRun.TotalScored);
        Assert.NotNull(persistedRun.CompletedAt);
        Assert.Empty(await db.ChurnPredictions.ToListAsync());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldFailRun_WhenPredictionCountMismatchesBatchSize()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(
            modelVersionId,
            [CreateFeatureRecord(), CreateFeatureRecord()]));

        var inference = new FakeChurnInferenceClient((_, _, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                DefaultArtifactSha256,
                [new ChurnInferencePrediction(0.5)])));

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.True(result.RunCreated);
        Assert.Equal("failed", result.Status);
        Assert.Equal(0, result.TotalScored);
        Assert.Contains("mismatch", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await db.ChurnPredictions.ToListAsync());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-0.000001)]
    [InlineData(1.000001)]
    public async Task ExecuteHistoricalSimulationAsync_ShouldFailRun_WhenProbabilityIsInvalid(double invalidProb)
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, [CreateFeatureRecord()]));

        var inference = new FakeChurnInferenceClient((_, _, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                DefaultArtifactSha256,
                [new ChurnInferencePrediction(invalidProb)])));

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.True(result.RunCreated);
        Assert.Equal("failed", result.Status);
        Assert.Equal(0, result.TotalScored);
        Assert.Contains("churn_probability", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await db.ChurnPredictions.ToListAsync());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldRoundAwayFromZeroTo6Decimals_AndBreakTiesBySubscriptionIdAscending()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var subLow = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var subMid = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var subHigh = Guid.Parse("00000000-0000-0000-0000-000000000003");
        var subTop = Guid.Parse("00000000-0000-0000-0000-000000000004");

        // Deliberately pass in non-sorted SubscriptionId order
        var records = new[]
        {
            CreateFeatureRecord(subHigh),
            CreateFeatureRecord(subLow),
            CreateFeatureRecord(subTop),
            CreateFeatureRecord(subMid)
        };

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, records));

        // subHigh: 0.5000004 -> rounds to 0.500000
        // subLow:  0.5000001 -> rounds to 0.500000 (ties with subHigh & subMid after rounding!)
        // subTop:  0.5000005 -> rounds away from zero to 0.500001 (ranks #1!)
        // subMid:  0.4999995 -> rounds away from zero to 0.500000 (ties with subLow & subHigh!)
        var inference = new FakeChurnInferenceClient((_, _, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                DefaultArtifactSha256,
                [
                    new ChurnInferencePrediction(0.5000004),
                    new ChurnInferencePrediction(0.5000001),
                    new ChurnInferencePrediction(0.5000005),
                    new ChurnInferencePrediction(0.4999995)
                ])));

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.Equal("completed", result.Status);
        Assert.Equal(4, result.TotalScored);

        var predictions = await db.ChurnPredictions
            .OrderBy(p => p.RankPosition)
            .ToListAsync();

        Assert.Equal([subTop, subLow, subMid, subHigh], predictions.Select(p => p.SubscriptionId).ToArray());
        Assert.Equal([1, 2, 3, 4], predictions.Select(p => p.RankPosition).ToArray());
        Assert.Equal(0.500001m, predictions[0].ChurnProbability);
        Assert.Equal(0.500000m, predictions[1].ChurnProbability);
        Assert.Equal(0.500000m, predictions[2].ChurnProbability);
        Assert.Equal(0.500000m, predictions[3].ChurnProbability);
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldCompleteWithZeroHttpCalls_WhenCohortIsEmpty()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(new DateTimeOffset(2025, 3, 1, 10, 0, 0, TimeSpan.Zero));
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, []));
        var inference = new FakeChurnInferenceClient((_, _, _) =>
            throw new InvalidOperationException("Inference client must not be called for empty cohort."));

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.True(result.RunCreated);
        Assert.NotNull(result.PredictionRunId);
        Assert.Equal("completed", result.Status);
        Assert.Equal(0, result.TotalScored);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(0, inference.CallCount);

        var persistedRun = await db.PredictionRuns.SingleAsync();
        Assert.Equal("completed", persistedRun.Status);
        Assert.Equal(0, persistedRun.TotalScored);
        Assert.NotNull(persistedRun.CompletedAt);
        Assert.Empty(await db.ChurnPredictions.ToListAsync());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldPersistZeroPredictions_WhenSecondBatchFails()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var records = Enumerable.Range(0, 1050)
            .Select(_ => CreateFeatureRecord())
            .ToList();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, records));

        var inference = new FakeChurnInferenceClient((batch, callNumber, _) =>
        {
            if (callNumber == 2)
            {
                throw new ChurnInferenceException(
                    "ML inference service returned HTTP 503.",
                    HttpStatusCode.ServiceUnavailable);
            }

            return Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                DefaultArtifactSha256,
                batch.Select(_ => new ChurnInferencePrediction(0.3)).ToList()));
        });

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.True(result.RunCreated);
        Assert.NotNull(result.PredictionRunId);
        Assert.Equal("failed", result.Status);
        Assert.Equal(0, result.TotalScored);
        Assert.Equal("ML inference service returned HTTP 503.", result.ErrorMessage);
        Assert.Equal(2, inference.CallCount);

        var persistedRun = await db.PredictionRuns.SingleAsync();
        Assert.Equal("failed", persistedRun.Status);
        Assert.Equal(0, persistedRun.TotalScored);
        Assert.NotNull(persistedRun.CompletedAt);
        Assert.Empty(await db.ChurnPredictions.ToListAsync());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldAttemptFailedCleanup_AndRethrow_WhenCancelled()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, [CreateFeatureRecord()]));

        using var cts = new CancellationTokenSource();
        var inference = new FakeChurnInferenceClient((_, _, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ChurnInferenceResponse(DefaultModelVersion, DefaultArtifactSha256, []));
        });

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId), cts.Token));

        var persistedRun = await db.PredictionRuns.SingleAsync();
        Assert.Equal("failed", persistedRun.Status);
        Assert.Equal(0, persistedRun.TotalScored);
        Assert.NotNull(persistedRun.CompletedAt);
        Assert.Contains("cancelled", persistedRun.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await db.ChurnPredictions.ToListAsync());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldPersistFailedRun_WhenCancellationRacesWithInferenceFailure()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, [CreateFeatureRecord()]));

        using var cts = new CancellationTokenSource();
        var inference = new FakeChurnInferenceClient((_, _, _) =>
        {
            cts.Cancel();
            throw new ChurnInferenceException(
                "ML inference service returned HTTP 503.",
                HttpStatusCode.ServiceUnavailable);
        });

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(
            new ExecuteHistoricalSimulationCommand(userId),
            cts.Token);

        Assert.True(result.RunCreated);
        Assert.NotNull(result.PredictionRunId);
        Assert.Equal("failed", result.Status);
        Assert.Equal(0, result.TotalScored);
        Assert.Equal("ML inference service returned HTTP 503.", result.ErrorMessage);

        var persistedRun = await db.PredictionRuns.SingleAsync(r => r.Id == result.PredictionRunId);
        Assert.Equal("failed", persistedRun.Status);
        Assert.Equal(0, persistedRun.TotalScored);
        Assert.NotNull(persistedRun.CompletedAt);
        Assert.Equal("ML inference service returned HTTP 503.", persistedRun.ErrorMessage);
        Assert.Empty(await db.ChurnPredictions.ToListAsync());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldPropagateException_WhenInitialRunCreationFails()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var interceptor = new FailingSaveChangesInterceptor(attempt =>
            attempt == 1 ? new DbUpdateException("Simulated run insert failure") : null);

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext, interceptors: interceptor);
        var time = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, [CreateFeatureRecord()]));
        var inference = new FakeChurnInferenceClient((_, _, _) =>
            throw new InvalidOperationException("Inference must not be called when run creation fails."));

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        await Assert.ThrowsAsync<DbUpdateException>(
            () => service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId)));

        Assert.Equal(1, interceptor.SaveAttempts);
        Assert.Equal(0, inference.CallCount);
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldDetachPendingPredictions_AndMarkRunFailed_WhenFinalPersistenceFails()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        // Attempt 1 (create running run): succeeds
        // Attempt 2 (save predictions + completed run): fails
        // Attempt 3 (fallback save failed run): succeeds
        var interceptor = new FailingSaveChangesInterceptor(attempt =>
            attempt == 2 ? new DbUpdateException("Simulated final persistence failure with secret_connection_string") : null);

        var tenantContext = CreateTenantContext(tenantId);
        var dbName = $"exec-final-fail-{Guid.NewGuid():N}";
        await using var db = CreateInMemoryDb(tenantContext, dbName, interceptor);
        var time = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(
            modelVersionId,
            [CreateFeatureRecord(), CreateFeatureRecord()]));
        var inference = new FakeChurnInferenceClient((batch, _, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                DefaultArtifactSha256,
                batch.Select(_ => new ChurnInferencePrediction(0.6)).ToList())));

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.True(result.RunCreated);
        Assert.Equal("failed", result.Status);
        Assert.Equal(0, result.TotalScored);
        Assert.NotNull(result.ErrorMessage);
        Assert.DoesNotContain("secret_connection_string", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, interceptor.SaveAttempts);

        // Pending Added ChurnPrediction entries must be detached
        Assert.Empty(db.ChangeTracker.Entries<ChurnPrediction>());

        // Verify persisted DB state
        await using var verifyDb = CreateInMemoryDb(tenantContext, dbName);
        var persistedRun = await verifyDb.PredictionRuns.SingleAsync();
        Assert.Equal("failed", persistedRun.Status);
        Assert.Equal(0, persistedRun.TotalScored);
        Assert.NotNull(persistedRun.CompletedAt);
        Assert.Empty(await verifyDb.ChurnPredictions.ToListAsync());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldReturnPreparationFailure_WithoutCreatingRun()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var cohort = new StubHistoricalCohortService(new HistoricalCohortPreparationResult(
            Succeeded: false,
            FailureReason: HistoricalCohortFailureReason.ActiveModelNotFound,
            ErrorMessage: "No active model version was found.",
            ModelVersionId: null,
            Summary: null,
            Records: []));
        var inference = new FakeChurnInferenceClient((_, _, _) =>
            throw new InvalidOperationException("Inference must not be called on preparation failure."));

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.False(result.RunCreated);
        Assert.Null(result.PredictionRunId);
        Assert.Null(result.Status);
        Assert.Equal(HistoricalCohortFailureReason.ActiveModelNotFound, result.PreparationFailureReason);
        Assert.Equal(0, inference.CallCount);
        Assert.Empty(await db.PredictionRuns.ToListAsync());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldFailRunWithoutPersistingPredictions_WhenArtifactSha256Mismatches()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(new DateTimeOffset(2025, 3, 1, 10, 0, 0, TimeSpan.Zero));
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, [CreateFeatureRecord()]));

        var differentValidDigest = new string('b', 64);
        var inference = new FakeChurnInferenceClient((_, _, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                differentValidDigest,
                [new ChurnInferencePrediction(0.5)])));

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.True(result.RunCreated);
        Assert.NotNull(result.PredictionRunId);
        Assert.Equal("failed", result.Status);
        Assert.Equal(0, result.TotalScored);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("artifact_sha256", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var persistedRun = await db.PredictionRuns.SingleAsync();
        Assert.Equal("failed", persistedRun.Status);
        Assert.Equal(0, persistedRun.TotalScored);
        Assert.NotNull(persistedRun.CompletedAt);
        Assert.Empty(await db.ChurnPredictions.ToListAsync());
    }

    [Theory]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
    public async Task ExecuteHistoricalSimulationAsync_ShouldFailRunWithoutPersistingPredictions_WhenArtifactSha256IsUppercaseOrMalformed(
        string invalidDigest)
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, [CreateFeatureRecord()]));

        var inference = new FakeChurnInferenceClient((_, _, _) =>
            Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                invalidDigest,
                [new ChurnInferencePrediction(0.5)])));

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.True(result.RunCreated);
        Assert.Equal("failed", result.Status);
        Assert.Equal(0, result.TotalScored);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("artifact_sha256", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var persistedRun = await db.PredictionRuns.SingleAsync();
        Assert.Equal("failed", persistedRun.Status);
        Assert.Equal(0, persistedRun.TotalScored);
        Assert.Empty(await db.ChurnPredictions.ToListAsync());
    }

    [Fact]
    public async Task ExecuteHistoricalSimulationAsync_ShouldPersistZeroPredictions_WhenSecondBatchReturnsMismatchedArtifactSha256()
    {
        var tenantId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var modelVersionId = Guid.CreateVersion7();

        var records = Enumerable.Range(0, 1050)
            .Select(_ => CreateFeatureRecord())
            .ToList();

        var tenantContext = CreateTenantContext(tenantId);
        await using var db = CreateInMemoryDb(tenantContext);
        var time = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var cohort = new StubHistoricalCohortService(CreatePreparedCohort(modelVersionId, records));

        var differentValidDigest = new string('b', 64);
        var inference = new FakeChurnInferenceClient((batch, callNumber, _) =>
        {
            var digest = callNumber == 1 ? DefaultArtifactSha256 : differentValidDigest;
            return Task.FromResult(new ChurnInferenceResponse(
                DefaultModelVersion,
                digest,
                batch.Select(_ => new ChurnInferencePrediction(0.35)).ToList()));
        });

        var service = new PredictionRunExecutionService(
            db,
            tenantContext,
            cohort,
            inference,
            time,
            NullLogger<PredictionRunExecutionService>.Instance);

        var result = await service.ExecuteHistoricalSimulationAsync(new ExecuteHistoricalSimulationCommand(userId));

        Assert.True(result.RunCreated);
        Assert.NotNull(result.PredictionRunId);
        Assert.Equal("failed", result.Status);
        Assert.Equal(0, result.TotalScored);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("artifact_sha256", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, inference.CallCount);

        var persistedRun = await db.PredictionRuns.SingleAsync();
        Assert.Equal("failed", persistedRun.Status);
        Assert.Equal(0, persistedRun.TotalScored);
        Assert.NotNull(persistedRun.CompletedAt);
        Assert.Empty(await db.ChurnPredictions.ToListAsync());
    }
}
