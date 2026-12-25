using System.Text.Json;
using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Interventions;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class InterventionDecisionWorkflowPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
{
    private PostgreSqlTestDatabase _testDb = null!;

    public async Task InitializeAsync()
    {
        _testDb = await PostgreSqlTestDatabase.CreateAsync(fixture);
    }

    public async Task DisposeAsync()
    {
        await _testDb.DisposeAsync();
    }

    private static TenantContext CreateContext(Guid tenantId, string role = TenantRoles.Owner)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, role);
        return ctx;
    }

    private async Task<(Guid TenantId, Guid UserId, Guid RunId, List<Guid> PredictionIds)> SeedTenantWithRunAsync(
        string email,
        string slug,
        int predictionCount = 10,
        string modelVersion = "1.0.0-pg-wf")
    {
        Guid tenantId;
        Guid userId;
        Guid mvId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, email);
            var tenant = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, slug, slug);
            var existingMv = await setupDb.ModelVersions.FirstOrDefaultAsync(m => m.Version == modelVersion);
            if (existingMv is null)
            {
                existingMv = await PostgreSqlSeedHelper.CreateModelVersionAsync(setupDb, modelVersion);
            }

            tenantId = tenant.TenantId;
            userId = user.Id;
            mvId = existingMv.Id;
        }

        var predictionIds = new List<Guid>(predictionCount);
        Guid runId;

        await using (var db = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var acc = await PostgreSqlSeedHelper.CreateAccountAsync(db, tenantId, $"ACC-{slug}");
            var now = DateTimeOffset.UtcNow;
            var run = new PredictionRun
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                ModelVersionId = mvId,
                InitiatedByUserId = userId,
                RunType = "historical_simulation",
                ObservationDate = new DateOnly(2024, 12, 31),
                Status = "completed",
                TotalScored = predictionCount,
                StartedAt = now.AddSeconds(-5),
                CompletedAt = now,
                CreatedAt = now.AddSeconds(-5)
            };
            db.PredictionRuns.Add(run);
            await db.SaveChangesAsync();
            runId = run.Id;

            for (var i = 1; i <= predictionCount; i++)
            {
                var sub = await PostgreSqlSeedHelper.CreateSubscriptionAsync(
                    db,
                    tenantId,
                    acc.Id,
                    externalSubscriptionId: $"SUB-{slug}-{i}");

                var pred = await PostgreSqlSeedHelper.CreateChurnPredictionAsync(
                    db,
                    tenantId,
                    run.Id,
                    sub.Id,
                    probability: Math.Round(1.0m - (i * 0.05m), 6),
                    rankPosition: i);
                predictionIds.Add(pred.Id);
            }
        }

        return (tenantId, userId, runId, predictionIds);
    }

    [Fact]
    public async Task Generation_Idempotency_DifferentPolicies_Lifecycle_AndStatusChangedMigration_ShouldWorkOnPostgreSql()
    {
        var (tenantAId, userAId, runAId, predAIds) = await SeedTenantWithRunAsync("wf-a@acme.io", "wf-tenant-a", 10);
        var (tenantBId, userBId, _, _) = await SeedTenantWithRunAsync("wf-b@beta.io", "wf-tenant-b", 5);

        // 1) Generate Top-20% (2 recommendations + 2 created events)
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var decision = new InterventionDecisionService(
                db,
                CreateContext(tenantAId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            var first = await decision.GenerateTopKAsync(new GenerateTopKRecommendationsCommand(runAId, 20, userAId));
            Assert.True(first.Succeeded);
            Assert.NotNull(first.Response);
            Assert.False(first.Response.AlreadyGenerated);
            Assert.Equal(2, first.Response.CreatedCount);
            Assert.Equal(2, first.Response.SelectedCount);
            Assert.Equal("TOP_K_20_PERCENT", first.Response.RuleCode);

            // Repeat same policy -> idempotent, no duplicates
            var repeat = await decision.GenerateTopKAsync(new GenerateTopKRecommendationsCommand(runAId, 20, userAId));
            Assert.True(repeat.Succeeded);
            Assert.NotNull(repeat.Response);
            Assert.True(repeat.Response.AlreadyGenerated);
            Assert.Equal(0, repeat.Response.CreatedCount);

            // Different policy (Top-10% -> 1 recommendation) creates separate set
            var top10 = await decision.GenerateTopKAsync(new GenerateTopKRecommendationsCommand(runAId, 10, userAId));
            Assert.True(top10.Succeeded);
            Assert.NotNull(top10.Response);
            Assert.False(top10.Response.AlreadyGenerated);
            Assert.Equal(1, top10.Response.CreatedCount);
            Assert.Equal("TOP_K_10_PERCENT", top10.Response.RuleCode);
        }

        // Verify persisted recommendations and RuleContext JSONB on PostgreSQL
        Guid targetRecId;
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var recs = await db.InterventionRecommendations
                .OrderBy(r => r.RuleCode)
                .ThenBy(r => r.PriorityRank)
                .ToListAsync();
            Assert.Equal(3, recs.Count); // 1 for 10% + 2 for 20%

            var top20Recs = recs.Where(r => r.RuleCode == "TOP_K_20_PERCENT").ToList();
            Assert.Equal([predAIds[0], predAIds[1]], top20Recs.Select(r => r.ChurnPredictionId).ToArray());
            Assert.All(top20Recs, r =>
            {
                Assert.True(InterventionRecommendationTypes.IsValid(r.RecommendationType));
                Assert.Equal(20m, r.TopKCutoffPct);
                Assert.NotNull(r.RuleContext);
                using var doc = JsonDocument.Parse(r.RuleContext!);
                Assert.Equal("top_k", doc.RootElement.GetProperty("policy").GetString());
                Assert.Equal(20, doc.RootElement.GetProperty("capacity_pct").GetInt32());
                Assert.Equal(10, doc.RootElement.GetProperty("total_scored").GetInt32());
                Assert.Equal(2, doc.RootElement.GetProperty("selected_count").GetInt32());
                Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("matched_rule_code").GetString()));
                Assert.True(InterventionRecommendationPriorityLevels.IsValid(doc.RootElement.GetProperty("priority_level").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("title_tr").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("reason_tr").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("suggested_action_tr").GetString()));
            });

            targetRecId = top20Recs[0].Id;

            var createdEvents = await db.InterventionEvents
                .Where(e => e.RecommendationId == targetRecId)
                .ToListAsync();
            Assert.Single(createdEvents);
            Assert.Equal(InterventionEventTypes.Created, createdEvents[0].EventType);
            Assert.Equal(InterventionEventChannels.System, createdEvents[0].Channel);
            Assert.Null(createdEvents[0].SubscriptionId);
        }

        // 2) Cross-tenant assignee rejected at service level AND PostgreSQL FK level
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var decision = new InterventionDecisionService(
                db,
                CreateContext(tenantAId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            var badAssign = await decision.UpdateAssigneeAsync(
                new UpdateRecommendationAssigneeCommand(runAId, targetRecId, userBId, userAId));
            Assert.False(badAssign.Succeeded);
            Assert.Equal(UpdateRecommendationFailureReason.InvalidAssignee, badAssign.FailureReason);
        }

        await using (var fkDb = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var rec = await fkDb.InterventionRecommendations.SingleAsync(r => r.Id == targetRecId);
            rec.AssignedToUserId = userBId;
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => fkDb.SaveChangesAsync(),
                PostgresErrorCodes.ForeignKeyViolation,
                "fk_recommendations_assignee");
        }

        // 3) Valid status transition pending -> in_progress exercises new status_changed DB check constraint
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var decision = new InterventionDecisionService(
                db,
                CreateContext(tenantAId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            var statusResult = await decision.UpdateStatusAsync(
                new UpdateRecommendationStatusCommand(runAId, targetRecId, InterventionRecommendationStatuses.InProgress, "Investigating", userAId));
            Assert.True(statusResult.Succeeded);

            var eventService = new InterventionEventService(db, CreateContext(tenantAId), TimeProvider.System);
            var contacted = await eventService.CreateAsync(new CreateInterventionEventCommand(
                runAId,
                targetRecId,
                InterventionEventTypes.Contacted,
                InterventionEventChannels.Call,
                "Spoke with VP Ops",
                """{"outcome":"follow_up"}""",
                userAId));
            Assert.True(contacted.Succeeded);

            var events = await eventService.ListByRecommendationAsync(new ListInterventionEventsQuery(runAId, targetRecId));
            Assert.NotNull(events);
            Assert.Equal(3, events.TotalCount);
            Assert.Equal(
                [InterventionEventTypes.Created, InterventionEventTypes.StatusChanged, InterventionEventTypes.Contacted],
                events.Items.Select(e => e.EventType).ToArray());
        }

        // 4) InterventionEvent append-only guard blocks update and delete
        await using (var guardDb = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var ev = await guardDb.InterventionEvents.FirstAsync(e => e.RecommendationId == targetRecId);
            ev.Notes = "Tampered";
            await Assert.ThrowsAsync<InvalidOperationException>(() => guardDb.SaveChangesAsync());
        }

        await using (var delDb = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var ev = await delDb.InterventionEvents.FirstAsync(e => e.RecommendationId == targetRecId);
            delDb.InterventionEvents.Remove(ev);
            await Assert.ThrowsAsync<InvalidOperationException>(() => delDb.SaveChangesAsync());
        }

        // 5) Tenant B isolation
        await using (var dbB = _testDb.CreateDbContext(CreateContext(tenantBId)))
        {
            var eventServiceB = new InterventionEventService(dbB, CreateContext(tenantBId), TimeProvider.System);
            Assert.Null(await eventServiceB.ListByRecommendationAsync(new ListInterventionEventsQuery(runAId, targetRecId)));
        }
    }

    [Fact]
    public async Task ConcurrentGenerateTopK_ShouldNotCreateDuplicates_AndHandleUniqueConstraintRaceOnPostgreSql()
    {
        var (tenantId, userId, runId, _) = await SeedTenantWithRunAsync("race@acme.io", "race-tenant", 10, "1.0.0-pg-race");

        var startBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<GenerateTopKRecommendationsResult> RunConcurrentAsync()
        {
            await startBarrier.Task;
            await using var db = _testDb.CreateDbContext(CreateContext(tenantId));
            var service = new InterventionDecisionService(
                db,
                CreateContext(tenantId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            return await service.GenerateTopKAsync(new GenerateTopKRecommendationsCommand(runId, 20, userId));
        }

        var task1 = RunConcurrentAsync();
        var task2 = RunConcurrentAsync();
        startBarrier.SetResult();

        var results = await Task.WhenAll(task1, task2);

        Assert.All(results, r => Assert.True(r.Succeeded));
        Assert.Equal(1, results.Count(r => !r.Response!.AlreadyGenerated && r.Response.CreatedCount == 2));
        Assert.Equal(1, results.Count(r => r.Response!.AlreadyGenerated && r.Response.CreatedCount == 0));

        await using var verifyDb = _testDb.CreateDbContext(CreateContext(tenantId));
        var recs = await verifyDb.InterventionRecommendations.ToListAsync();
        var events = await verifyDb.InterventionEvents.ToListAsync();
        Assert.Equal(2, recs.Count);
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public async Task AtomicRollback_ShouldRollBackRecommendationAndStatusChanges_WhenEventWriteFailsOnPostgreSql()
    {
        var (tenantId, userId, runId, predIds) = await SeedTenantWithRunAsync("atomic@acme.io", "atomic-wf-tenant", 10, "1.0.0-pg-atom");

        // 1) Generate with non-existent ActorUserId -> fk_intervention_events_actor fails on event insert,
        //    so PostgreSQL rolls back BOTH InterventionRecommendations AND InterventionEvents atomically!
        var nonExistentActorId = Guid.CreateVersion7();
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var decision = new InterventionDecisionService(
                db,
                CreateContext(tenantId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => decision.GenerateTopKAsync(new GenerateTopKRecommendationsCommand(runId, 20, nonExistentActorId)),
                PostgresErrorCodes.ForeignKeyViolation,
                "fk_intervention_events_actor");
        }

        await using (var verifyDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            Assert.Empty(await verifyDb.InterventionRecommendations.ToListAsync());
            Assert.Empty(await verifyDb.InterventionEvents.ToListAsync());
        }

        // 2) Now generate validly, then attempt status update with non-existent ActorUserId ->
        //    event FK fails and PostgreSQL rolls back the status change too!
        Guid recId;
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var decision = new InterventionDecisionService(
                db,
                CreateContext(tenantId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            var gen = await decision.GenerateTopKAsync(new GenerateTopKRecommendationsCommand(runId, 10, userId));
            Assert.True(gen.Succeeded);
            recId = (await db.InterventionRecommendations.SingleAsync(r => r.ChurnPredictionId == predIds[0])).Id;
        }

        await using (var failStatusDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var decision = new InterventionDecisionService(
                failStatusDb,
                CreateContext(tenantId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => decision.UpdateStatusAsync(new UpdateRecommendationStatusCommand(
                    runId,
                    recId,
                    InterventionRecommendationStatuses.InProgress,
                    "Should rollback",
                    nonExistentActorId)),
                PostgresErrorCodes.ForeignKeyViolation,
                "fk_intervention_events_actor");
        }

        await using (var verifyStatusDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var rec = await verifyStatusDb.InterventionRecommendations.SingleAsync(r => r.Id == recId);
            Assert.Equal(InterventionRecommendationStatuses.Pending, rec.Status);
            var events = await verifyStatusDb.InterventionEvents.Where(e => e.RecommendationId == recId).ToListAsync();
            Assert.Single(events); // Only original 'created' event remains
        }
    }

    [Fact]
    public async Task StaleStatusAndAssigneeUpdates_ShouldEnforceOptimisticConcurrency_AndAvoidLostUpdatesOnPostgreSql()
    {
        var (tenantId, ownerUserId, runId, predIds) = await SeedTenantWithRunAsync("conc@acme.io", "conc-tenant", 10, "1.0.0-pg-conc");

        Guid secondUserId;
        await using (var setupDb = _testDb.CreateDbContext())
        {
            var secondUser = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "analyst-conc@acme.io");
            secondUserId = secondUser.Id;
            await using var memberDb = _testDb.CreateDbContext(CreateContext(tenantId));
            memberDb.TenantMembers.Add(new TenantMember
            {
                TenantId = tenantId,
                UserId = secondUserId,
                Role = TenantRoles.Analyst,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await memberDb.SaveChangesAsync();
        }

        Guid recId;
        await using (var genDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var decision = new InterventionDecisionService(
                genDb,
                CreateContext(tenantId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            var gen = await decision.GenerateTopKAsync(new GenerateTopKRecommendationsCommand(runId, 10, ownerUserId));
            Assert.True(gen.Succeeded);
            recId = (await genDb.InterventionRecommendations.SingleAsync(r => r.ChurnPredictionId == predIds[0])).Id;
        }

        // 1) No-op unassign (already null) must NOT increment ConcurrencyVersion or create an event
        await using (var noopDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var decision = new InterventionDecisionService(
                noopDb,
                CreateContext(tenantId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            var noopResult = await decision.UpdateAssigneeAsync(
                new UpdateRecommendationAssigneeCommand(runId, recId, null, ownerUserId));
            Assert.True(noopResult.Succeeded);

            var recAfterNoop = await noopDb.InterventionRecommendations.AsNoTracking().SingleAsync(r => r.Id == recId);
            Assert.Equal(1L, recAfterNoop.ConcurrencyVersion);
        }

        // 2a) Two separate DbContexts load the SAME recommendation (ConcurrencyVersion == 1).
        //     Context A commits status change -> succeeds (ConcurrencyVersion == 2).
        //     Context B (which already loaded ConcurrencyVersion == 1) attempts status change -> fails with ConcurrencyConflict.
        await using (var ctxA = _testDb.CreateDbContext(CreateContext(tenantId)))
        await using (var ctxB = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var recInA = await ctxA.InterventionRecommendations.SingleAsync(r => r.Id == recId);
            var recInB = await ctxB.InterventionRecommendations.SingleAsync(r => r.Id == recId);
            var unrelatedInB = await ctxB.Accounts.FirstAsync();
            Assert.Equal(1L, recInA.ConcurrencyVersion);
            Assert.Equal(1L, recInB.ConcurrencyVersion);

            var svcA = new InterventionDecisionService(ctxA, CreateContext(tenantId), TimeProvider.System, NullLogger<InterventionDecisionService>.Instance);
            var svcB = new InterventionDecisionService(ctxB, CreateContext(tenantId), TimeProvider.System, NullLogger<InterventionDecisionService>.Instance);

            var resA = await svcA.UpdateStatusAsync(new UpdateRecommendationStatusCommand(
                runId, recId, InterventionRecommendationStatuses.InProgress, "Ctx A won", ownerUserId));
            Assert.True(resA.Succeeded);

            // svcB calls FindTrackedRecommendationAsync which returns the already-tracked recInB (ConcurrencyVersion == 1)
            var resB = await svcB.UpdateStatusAsync(new UpdateRecommendationStatusCommand(
                runId, recId, InterventionRecommendationStatuses.Dismissed, "Ctx B stale", ownerUserId));
            Assert.False(resB.Succeeded);
            Assert.Equal(UpdateRecommendationFailureReason.ConcurrencyConflict, resB.FailureReason);

            // Failed entities detached in ctxB, unrelated entity still tracked
            Assert.Equal(EntityState.Detached, ctxB.Entry(recInB).State);
            Assert.Empty(ctxB.ChangeTracker.Entries<InterventionEvent>());
            Assert.Equal(EntityState.Unchanged, ctxB.Entry(unrelatedInB).State);
        }

        // Verify DB state after stale status update: only 'created' and 'status_changed' (no 'dismissed'), version == 2
        await using (var verifyDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var rec = await verifyDb.InterventionRecommendations.SingleAsync(r => r.Id == recId);
            Assert.Equal(InterventionRecommendationStatuses.InProgress, rec.Status);
            Assert.Equal(2L, rec.ConcurrencyVersion);

            var events = await verifyDb.InterventionEvents
                .Where(e => e.RecommendationId == recId)
                .OrderBy(e => e.OccurredAt)
                .ThenBy(e => e.Id)
                .ToListAsync();
            Assert.Equal(2, events.Count);
            Assert.Equal([InterventionEventTypes.Created, InterventionEventTypes.StatusChanged], events.Select(e => e.EventType).ToArray());
        }

        // 2b) Concurrent/stale assignee updates on two separate DbContexts (both read ConcurrencyVersion == 2).
        //     Context A assigns to ownerUserId -> succeeds (version == 3).
        //     Context B (stale version == 2) assigns to secondUserId -> fails with ConcurrencyConflict, no lost update.
        await using (var assignCtxA = _testDb.CreateDbContext(CreateContext(tenantId)))
        await using (var assignCtxB = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var recInA = await assignCtxA.InterventionRecommendations.SingleAsync(r => r.Id == recId);
            var recInB = await assignCtxB.InterventionRecommendations.SingleAsync(r => r.Id == recId);
            Assert.Equal(2L, recInA.ConcurrencyVersion);
            Assert.Equal(2L, recInB.ConcurrencyVersion);

            var svcA = new InterventionDecisionService(assignCtxA, CreateContext(tenantId), TimeProvider.System, NullLogger<InterventionDecisionService>.Instance);
            var svcB = new InterventionDecisionService(assignCtxB, CreateContext(tenantId), TimeProvider.System, NullLogger<InterventionDecisionService>.Instance);

            var resA = await svcA.UpdateAssigneeAsync(new UpdateRecommendationAssigneeCommand(runId, recId, ownerUserId, ownerUserId));
            Assert.True(resA.Succeeded);

            var resB = await svcB.UpdateAssigneeAsync(new UpdateRecommendationAssigneeCommand(runId, recId, secondUserId, ownerUserId));
            Assert.False(resB.Succeeded);
            Assert.Equal(UpdateRecommendationFailureReason.ConcurrencyConflict, resB.FailureReason);
        }

        // Verify no lost update and no failed 'assigned' event persisted
        await using (var verifyAssignDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var rec = await verifyAssignDb.InterventionRecommendations.SingleAsync(r => r.Id == recId);
            Assert.Equal(ownerUserId, rec.AssignedToUserId);
            Assert.Equal(3L, rec.ConcurrencyVersion);

            var assignedEvents = await verifyAssignDb.InterventionEvents
                .Where(e => e.RecommendationId == recId && e.EventType == InterventionEventTypes.Assigned)
                .ToListAsync();
            Assert.Single(assignedEvents);
        }
    }

    [Fact]
    public async Task CreateEvent_ShouldAllowPendingAndInProgress_AndRejectTerminalRecommendations_OnPostgreSql()
    {
        var (tenantId, userId, runId, predIds) = await SeedTenantWithRunAsync("term-pg@acme.io", "term-pg-tenant", 10, "1.0.0-pg-term");

        Guid recCompletedId;
        Guid recDismissedId;

        await using (var db = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var decision = new InterventionDecisionService(
                db,
                CreateContext(tenantId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            var gen = await decision.GenerateTopKAsync(new GenerateTopKRecommendationsCommand(runId, 20, userId));
            Assert.True(gen.Succeeded);

            var recs = await db.InterventionRecommendations
                .OrderBy(r => r.PriorityRank)
                .ToListAsync();
            recCompletedId = recs[0].Id;
            recDismissedId = recs[1].Id;

            var eventService = new InterventionEventService(db, CreateContext(tenantId), TimeProvider.System);

            // Pending allows contacted
            var pendingEv = await eventService.CreateAsync(new CreateInterventionEventCommand(
                runId, recCompletedId, InterventionEventTypes.Contacted, InterventionEventChannels.Email, "Pending contact", null, userId));
            Assert.True(pendingEv.Succeeded);

            // Transition to in_progress -> allows contacted & offer_sent
            Assert.True((await decision.UpdateStatusAsync(
                new UpdateRecommendationStatusCommand(runId, recCompletedId, InterventionRecommendationStatuses.InProgress, null, userId))).Succeeded);

            Assert.True((await eventService.CreateAsync(new CreateInterventionEventCommand(
                runId, recCompletedId, InterventionEventTypes.Contacted, InterventionEventChannels.Call, null, null, userId))).Succeeded);
            Assert.True((await eventService.CreateAsync(new CreateInterventionEventCommand(
                runId, recCompletedId, InterventionEventTypes.OfferSent, InterventionEventChannels.Meeting, null, null, userId))).Succeeded);

            // Transition recCompletedId -> completed, recDismissedId -> dismissed
            Assert.True((await decision.UpdateStatusAsync(
                new UpdateRecommendationStatusCommand(runId, recCompletedId, InterventionRecommendationStatuses.Completed, null, userId))).Succeeded);
            Assert.True((await decision.UpdateStatusAsync(
                new UpdateRecommendationStatusCommand(runId, recDismissedId, InterventionRecommendationStatuses.Dismissed, null, userId))).Succeeded);

            // Terminal states reject both contacted and offer_sent
            foreach (var recId in new[] { recCompletedId, recDismissedId })
            {
                foreach (var eventType in new[] { InterventionEventTypes.Contacted, InterventionEventTypes.OfferSent })
                {
                    var rejected = await eventService.CreateAsync(new CreateInterventionEventCommand(
                        runId, recId, eventType, InterventionEventChannels.Email, "Should not persist", null, userId));
                    Assert.False(rejected.Succeeded);
                    Assert.Equal(CreateInterventionEventFailureReason.TerminalRecommendation, rejected.FailureReason);
                }
            }
        }

        // Verify persisted PostgreSQL event counts (no rejected events saved)
        await using var verifyDb = _testDb.CreateDbContext(CreateContext(tenantId));
        var completedRecEvents = await verifyDb.InterventionEvents
            .Where(e => e.RecommendationId == recCompletedId)
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Id)
            .Select(e => e.EventType)
            .ToListAsync();
        Assert.Equal(
            [
                InterventionEventTypes.Created,
                InterventionEventTypes.Contacted,
                InterventionEventTypes.StatusChanged,
                InterventionEventTypes.Contacted,
                InterventionEventTypes.OfferSent,
                InterventionEventTypes.Completed
            ],
            completedRecEvents);

        var dismissedRecEvents = await verifyDb.InterventionEvents
            .Where(e => e.RecommendationId == recDismissedId)
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Id)
            .Select(e => e.EventType)
            .ToListAsync();
        Assert.Equal([InterventionEventTypes.Created, InterventionEventTypes.Dismissed], dismissedRecEvents);
    }

    [Fact]
    public async Task CreateEvent_ShouldSerializeWithConcurrentStatusTransitions_ViaPostgreSqlRowLock()
    {
        var (tenantId, userId, runId, predIds) = await SeedTenantWithRunAsync("lock-pg@acme.io", "lock-pg-tenant", 10, "1.0.0-pg-lock");

        Guid rec1Id;
        Guid rec2Id;
        await using (var genDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var decision = new InterventionDecisionService(
                genDb,
                CreateContext(tenantId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            Assert.True((await decision.GenerateTopKAsync(new GenerateTopKRecommendationsCommand(runId, 20, userId))).Succeeded);
            var recs = await genDb.InterventionRecommendations.OrderBy(r => r.PriorityRank).ToListAsync();
            rec1Id = recs[0].Id;
            rec2Id = recs[1].Id;
        }

        // Scenario 1: Event acquires FOR UPDATE lock first -> concurrent status update must wait until event commits,
        //             resulting in chronological order: created -> contacted -> status_changed
        var pauseInterceptor = new PauseSavingChangesInterceptor();
        var eventDbOptions = new DbContextOptionsBuilder<ChurnIntelligence.Infrastructure.Persistence.AppDbContext>()
            .UseNpgsql(_testDb.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(pauseInterceptor)
            .Options;

        await using (var eventDb = new ChurnIntelligence.Infrastructure.Persistence.AppDbContext(eventDbOptions, CreateContext(tenantId)))
        await using (var statusDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var eventService = new InterventionEventService(eventDb, CreateContext(tenantId), TimeProvider.System);
            var decisionService = new InterventionDecisionService(
                statusDb,
                CreateContext(tenantId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            // Start CreateEvent; it acquires SELECT ... FOR UPDATE OF r and pauses in SavingChangesAsync
            var eventTask = eventService.CreateAsync(new CreateInterventionEventCommand(
                runId,
                rec1Id,
                InterventionEventTypes.Contacted,
                InterventionEventChannels.Email,
                "Event acquired lock first",
                null,
                userId));

            await pauseInterceptor.EnteredSaving.WaitAsync(TimeSpan.FromSeconds(5));

            // Start concurrent status transition while row lock is held by eventDb
            var statusTask = decisionService.UpdateStatusAsync(new UpdateRecommendationStatusCommand(
                runId,
                rec1Id,
                InterventionRecommendationStatuses.InProgress,
                "Waited for event lock",
                userId));

            // Status update must block on PostgreSQL row lock while FOR UPDATE lock is held
            await WaitForPostgreSqlLockWaitAsync("intervention_", statusTask);
            Assert.False(statusTask.IsCompleted);

            // Release eventDb to commit -> statusTask unblocks and completes
            pauseInterceptor.Release();

            var eventResult = await eventTask;
            var statusResult = await statusTask;

            Assert.True(eventResult.Succeeded);
            Assert.True(statusResult.Succeeded);
        }

        await using (var verifyDb1 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var events = await verifyDb1.InterventionEvents
                .Where(e => e.RecommendationId == rec1Id)
                .OrderBy(e => e.OccurredAt)
                .ThenBy(e => e.Id)
                .Select(e => e.EventType)
                .ToListAsync();
            Assert.Equal(
                [InterventionEventTypes.Created, InterventionEventTypes.Contacted, InterventionEventTypes.StatusChanged],
                events);
        }

        // Scenario 2: Status transition to terminal ('completed') acquires lock first ->
        //             concurrent event request blocks until commit, then observes terminal status and rejects.
        await using (var setupInProgDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var dec = new InterventionDecisionService(
                setupInProgDb,
                CreateContext(tenantId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);
            Assert.True((await dec.UpdateStatusAsync(new UpdateRecommendationStatusCommand(
                runId, rec2Id, InterventionRecommendationStatuses.InProgress, null, userId))).Succeeded);
        }

        await using (var statusTxDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        await using (var blockedEventDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            await using var tx = await statusTxDb.Database.BeginTransactionAsync();
            var decisionService = new InterventionDecisionService(
                statusTxDb,
                CreateContext(tenantId),
                TimeProvider.System,
                NullLogger<InterventionDecisionService>.Instance);

            var completeResult = await decisionService.UpdateStatusAsync(new UpdateRecommendationStatusCommand(
                runId,
                rec2Id,
                InterventionRecommendationStatuses.Completed,
                "Terminal lock held",
                userId));
            Assert.True(completeResult.Succeeded);

            // Start concurrent CreateEvent while statusTxDb holds the row lock before COMMIT
            var eventService = new InterventionEventService(blockedEventDb, CreateContext(tenantId), TimeProvider.System);
            var blockedEventTask = eventService.CreateAsync(new CreateInterventionEventCommand(
                runId,
                rec2Id,
                InterventionEventTypes.OfferSent,
                InterventionEventChannels.Email,
                "Should be rejected after commit",
                null,
                userId));

            // Event request must block on SELECT ... FOR UPDATE OF r
            await WaitForPostgreSqlLockWaitAsync("FOR UPDATE OF r", blockedEventTask);
            Assert.False(blockedEventTask.IsCompleted);

            await tx.CommitAsync();

            var eventResult = await blockedEventTask;
            Assert.False(eventResult.Succeeded);
            Assert.Equal(CreateInterventionEventFailureReason.TerminalRecommendation, eventResult.FailureReason);
        }

        await using (var verifyDb2 = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var events = await verifyDb2.InterventionEvents
                .Where(e => e.RecommendationId == rec2Id)
                .OrderBy(e => e.OccurredAt)
                .ThenBy(e => e.Id)
                .Select(e => e.EventType)
                .ToListAsync();
            Assert.Equal(
                [InterventionEventTypes.Created, InterventionEventTypes.StatusChanged, InterventionEventTypes.Completed],
                events);
        }
    }

    private async Task WaitForPostgreSqlLockWaitAsync(string querySubstring, Task blockedTask)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        await using var conn = new NpgsqlConnection(_testDb.ConnectionString);
        await conn.OpenAsync();

        while (DateTime.UtcNow < deadline)
        {
            if (blockedTask.IsCompleted)
            {
                Assert.Fail("Expected concurrent operation to block on PostgreSQL row lock, but it completed early.");
            }

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT COUNT(*)
                FROM pg_stat_activity
                WHERE datname = current_database()
                  AND pid <> pg_backend_pid()
                  AND state = 'active'
                  AND wait_event_type = 'Lock'
                  AND query ILIKE @pattern;
                """;
            cmd.Parameters.AddWithValue("pattern", $"%{querySubstring}%");

            var count = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            if (count > 0)
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.Fail($"Timed out waiting for PostgreSQL Lock contention matching '{querySubstring}'.");
    }

    private sealed class PauseSavingChangesInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task EnteredSaving => _entered.Task;

        public void Release() => _release.TrySetResult();

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            _entered.TrySetResult();
            await _release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
