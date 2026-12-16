import assert from "node:assert/strict";
import { describe, it } from "node:test";
import {
  canAssignRecommendation,
  createInterventionEventRequest,
  createPredictionOutcomeRequest,
  fetchInterventionEventsRequest,
  fetchPredictionOutcomeRequest,
  fetchRecommendationsByRunRequest,
  getAllowedNextRecommendationStatuses,
  isEligibleInterventionRun,
  isTerminalRecommendationStatus,
  resolveInterventionRunsAndSelection,
  selectDefaultInterventionRunId,
  updateRecommendationAssigneeRequest,
  updateRecommendationStatusRequest,
} from "@/features/interventions/lib/intervention-api";
import {
  createInterventionEventRequestSchema,
  createPredictionOutcomeRequestSchema,
  generateTopKRecommendationsRequestSchema,
  listInterventionEventsQuerySchema,
  listInterventionRecommendationsQuerySchema,
  MAX_OUTCOME_SOURCE_LENGTH,
  updateRecommendationAssigneeRequestSchema,
  updateRecommendationStatusRequestSchema,
} from "@/lib/validation/intervention-schemas";

const VALID_RUN_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ab";
const VALID_REC_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ac";
const VALID_PRED_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ad";
const VALID_USER_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ae";
const VALID_TENANT_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789af";
const VALID_SUB_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789b0";
const VALID_ACC_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789b1";
const VALID_OUTCOME_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789b2";
const VALID_EVENT_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789b3";

describe("intervention Zod schemas", () => {
  it("validates recommendation list query parameters and rejects invalid status/page", () => {
    const valid = listInterventionRecommendationsQuerySchema.safeParse({
      page: "2",
      pageSize: "25",
      status: "in_progress",
    });
    assert.equal(valid.success, true);
    assert.deepEqual(valid.data, {
      page: 2,
      pageSize: 25,
      status: "in_progress",
    });

    const invalidStatus = listInterventionRecommendationsQuerySchema.safeParse({
      status: "unknown_status",
    });
    assert.equal(invalidStatus.success, false);

    const invalidPage = listInterventionRecommendationsQuerySchema.safeParse({
      page: "0",
    });
    assert.equal(invalidPage.success, false);
  });

  it("validates Top-K capacity, assignee, status update, and event requests", () => {
    assert.equal(
      generateTopKRecommendationsRequestSchema.safeParse({ capacityPct: 10 })
        .success,
      true
    );
    assert.equal(
      generateTopKRecommendationsRequestSchema.safeParse({ capacityPct: 12 })
        .success,
      false
    );

    assert.equal(
      updateRecommendationAssigneeRequestSchema.safeParse({
        assignedToUserId: VALID_USER_ID,
      }).success,
      true
    );
    assert.equal(
      updateRecommendationAssigneeRequestSchema.safeParse({
        assignedToUserId: null,
      }).success,
      true
    );
    assert.equal(
      updateRecommendationAssigneeRequestSchema.safeParse({
        assignedToUserId: "00000000-0000-0000-0000-000000000000",
      }).success,
      false
    );

    assert.equal(
      updateRecommendationStatusRequestSchema.safeParse({
        status: "completed",
        notes: "  Kapatıldı  ",
      }).success,
      true
    );
    assert.equal(
      updateRecommendationStatusRequestSchema.safeParse({
        status: "invalid",
      }).success,
      false
    );

    assert.equal(
      createInterventionEventRequestSchema.safeParse({
        eventType: "contacted",
        channel: "email",
        notes: "İlk e-posta gönderildi",
      }).success,
      true
    );
    assert.equal(
      createInterventionEventRequestSchema.safeParse({
        eventType: "created",
        channel: "system",
      }).success,
      false
    );

    assert.equal(
      listInterventionEventsQuerySchema.safeParse({
        page: "1",
        pageSize: "20",
      }).success,
      true
    );
  });

  it("enforces PredictionOutcome rules (outcomeDate required when observedChurn=true, null when false)", () => {
    const validPositive = createPredictionOutcomeRequestSchema.safeParse({
      observedChurn: true,
      outcomeDate: "2025-06-15",
      outcomeSource: "crm_sync",
    });
    assert.equal(validPositive.success, true);

    const validNegative = createPredictionOutcomeRequestSchema.safeParse({
      observedChurn: false,
      outcomeDate: null,
      outcomeSource: "manual_review",
    });
    assert.equal(validNegative.success, true);

    const missingDateOnPositive = createPredictionOutcomeRequestSchema.safeParse({
      observedChurn: true,
      outcomeDate: null,
      outcomeSource: "crm_sync",
    });
    assert.equal(missingDateOnPositive.success, false);

    const datePresentOnNegative = createPredictionOutcomeRequestSchema.safeParse({
      observedChurn: false,
      outcomeDate: "2025-06-15",
      outcomeSource: "crm_sync",
    });
    assert.equal(datePresentOnNegative.success, false);

    const tooLongSource = createPredictionOutcomeRequestSchema.safeParse({
      observedChurn: false,
      outcomeDate: null,
      outcomeSource: "s".repeat(MAX_OUTCOME_SOURCE_LENGTH + 1),
    });
    assert.equal(tooLongSource.success, false);
  });
});

describe("recommendation lifecycle transition helpers", () => {
  it("matches backend InterventionRecommendationStatuses transition rules", () => {
    assert.deepEqual(getAllowedNextRecommendationStatuses("pending"), [
      "in_progress",
      "dismissed",
    ]);
    assert.deepEqual(getAllowedNextRecommendationStatuses("in_progress"), [
      "completed",
      "dismissed",
    ]);
    assert.deepEqual(getAllowedNextRecommendationStatuses("completed"), []);
    assert.deepEqual(getAllowedNextRecommendationStatuses("dismissed"), []);

    assert.equal(isTerminalRecommendationStatus("pending"), false);
    assert.equal(isTerminalRecommendationStatus("in_progress"), false);
    assert.equal(isTerminalRecommendationStatus("completed"), true);
    assert.equal(isTerminalRecommendationStatus("dismissed"), true);

    assert.equal(canAssignRecommendation("pending"), true);
    assert.equal(canAssignRecommendation("in_progress"), true);
    assert.equal(canAssignRecommendation("completed"), false);
    assert.equal(canAssignRecommendation("dismissed"), false);
  });
});

describe("intervention & outcome API client functions", () => {
  it("fetches recommendations, updates assignee/status, creates events, and records outcome", async () => {
    const originalFetch = globalThis.fetch;

    const sampleRecommendation = {
      id: VALID_REC_ID,
      tenantId: VALID_TENANT_ID,
      churnPredictionId: VALID_PRED_ID,
      assignedToUserId: VALID_USER_ID,
      recommendationType: "retention_review",
      ruleCode: "TOP_K_10_PERCENT",
      priorityRank: 1,
      topKCutoffPct: 10,
      status: "in_progress",
      ruleContext: null,
      recommendedAt: "2025-02-01T10:00:00Z",
      updatedAt: "2025-02-01T11:00:00Z",
      prediction: {
        id: VALID_PRED_ID,
        predictionRunId: VALID_RUN_ID,
        churnProbability: 0.85,
        rankPosition: 1,
        subscription: {
          id: VALID_SUB_ID,
          externalSubscriptionId: "SUB-001",
          planName: "Scale",
          status: "active",
          mrrAmount: 499,
          seats: 10,
          subscriptionStartDate: "2024-01-01",
          subscriptionEndDate: null,
          account: {
            id: VALID_ACC_ID,
            externalAccountId: "ACC-001",
            accountName: "Acme",
            segment: "Enterprise",
            region: "EU",
          },
        },
      },
    };

    try {
      // List recommendations
      globalThis.fetch = (async () =>
        new Response(
          JSON.stringify({
            items: [sampleRecommendation],
            page: 1,
            pageSize: 20,
            totalCount: 1,
          }),
          { status: 200, headers: { "content-type": "application/json" } }
        )) as typeof fetch;

      const listRes = await fetchRecommendationsByRunRequest(
        VALID_RUN_ID,
        { page: 1, pageSize: 20, status: "in_progress" },
        new AbortController().signal
      );
      assert.equal(listRes.status, "ok");

      // Update assignee
      globalThis.fetch = (async () =>
        new Response(JSON.stringify(sampleRecommendation), {
          status: 200,
          headers: { "content-type": "application/json" },
        })) as typeof fetch;

      const assignRes = await updateRecommendationAssigneeRequest(
        VALID_RUN_ID,
        VALID_REC_ID,
        VALID_USER_ID
      );
      assert.equal(assignRes.status, "ok");

      // Update status conflict (409)
      globalThis.fetch = (async () =>
        new Response(
          JSON.stringify({
            status: 409,
            title: "Recommendation state conflict.",
            detail: "Non-operational prediction run.",
          }),
          { status: 409, headers: { "content-type": "application/json" } }
        )) as typeof fetch;

      const conflictRes = await updateRecommendationStatusRequest(
        VALID_RUN_ID,
        VALID_REC_ID,
        "completed",
        null
      );
      assert.equal(conflictRes.status, "conflict");

      // List & create event
      const sampleEvent = {
        id: VALID_EVENT_ID,
        tenantId: VALID_TENANT_ID,
        recommendationId: VALID_REC_ID,
        actorUserId: VALID_USER_ID,
        eventType: "contacted",
        channel: "email",
        notes: "Not",
        eventPayload: null,
        occurredAt: "2025-02-01T12:00:00Z",
        createdAt: "2025-02-01T12:00:00Z",
      };

      globalThis.fetch = (async () =>
        new Response(
          JSON.stringify({
            items: [sampleEvent],
            page: 1,
            pageSize: 20,
            totalCount: 1,
          }),
          { status: 200, headers: { "content-type": "application/json" } }
        )) as typeof fetch;

      const eventsRes = await fetchInterventionEventsRequest(
        VALID_RUN_ID,
        VALID_REC_ID,
        { page: 1, pageSize: 20 },
        new AbortController().signal
      );
      assert.equal(eventsRes.status, "ok");

      globalThis.fetch = (async () =>
        new Response(JSON.stringify(sampleEvent), {
          status: 201,
          headers: { "content-type": "application/json" },
        })) as typeof fetch;

      const createEvRes = await createInterventionEventRequest(
        VALID_RUN_ID,
        VALID_REC_ID,
        { eventType: "contacted", channel: "email", notes: "Not" }
      );
      assert.equal(createEvRes.status, "ok");

      // Outcome 404 -> not-found, then POST 201 -> ok
      globalThis.fetch = (async () =>
        new Response(JSON.stringify({ status: 404 }), {
          status: 404,
          headers: { "content-type": "application/json" },
        })) as typeof fetch;

      const outcomeNotFound = await fetchPredictionOutcomeRequest(
        VALID_RUN_ID,
        VALID_PRED_ID,
        new AbortController().signal
      );
      assert.equal(outcomeNotFound.status, "not-found");

      globalThis.fetch = (async () =>
        new Response(
          JSON.stringify({
            id: VALID_OUTCOME_ID,
            tenantId: VALID_TENANT_ID,
            churnPredictionId: VALID_PRED_ID,
            observedChurn: true,
            outcomeDate: "2025-06-15",
            observedAt: "2025-06-16T09:00:00Z",
            outcomeSource: "crm_sync",
            createdAt: "2025-06-16T09:00:00Z",
          }),
          { status: 201, headers: { "content-type": "application/json" } }
        )) as typeof fetch;

      const createOutcomeRes = await createPredictionOutcomeRequest(
        VALID_RUN_ID,
        VALID_PRED_ID,
        {
          observedChurn: true,
          outcomeDate: "2025-06-15",
          outcomeSource: "crm_sync",
        }
      );
      assert.equal(createOutcomeRes.status, "ok");
    } finally {
      globalThis.fetch = originalFetch;
    }
  });
});

describe("intervention default run selection", () => {
  const baseRun = {
    tenantId: "0195c7c2-0000-7000-8000-000000000001",
    modelVersionId: "0195c7c2-0000-7000-8000-000000000002",
    initiatedByUserId: "0195c7c2-0000-7000-8000-000000000003",
    runType: "historical_simulation",
    observationDate: "2024-12-31",
    runConfig: null,
    errorMessage: null,
    startedAt: "2025-02-01T09:00:00Z",
    completedAt: "2025-02-01T09:01:00Z",
    createdAt: "2025-02-01T09:00:00Z",
    modelVersion: {
      id: "0195c7c2-0000-7000-8000-000000000002",
      version: "1.0.0",
      modelName: "gradient_boosting",
      configurationKey: "baseline",
      targetName: "target_churn_365d",
      calibrationMethod: "sigmoid",
      scenario: "region_excluded",
      validationStatus: "validated",
      isActive: true,
    },
  };

  it("handles empty list, only failed runs, only demo runs, no eligible runs, newly available eligible run, and manual selection preservation", () => {
    const failedRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000011",
      status: "failed",
      totalScored: 0,
    };
    const runningRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000012",
      status: "running",
      totalScored: 0,
    };
    const demoRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000013",
      runType: "historical_demo",
      status: "completed",
      totalScored: 10,
    };
    const emptyCompletedRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000014",
      status: "completed",
      totalScored: 0,
    };
    const eligibleRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000015",
      status: "completed",
      totalScored: 25,
    };
    const newerEligibleRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000016",
      status: "completed",
      totalScored: 30,
    };

    assert.equal(isEligibleInterventionRun(failedRun), false);
    assert.equal(isEligibleInterventionRun(runningRun), false);
    assert.equal(isEligibleInterventionRun(demoRun), false);
    assert.equal(isEligibleInterventionRun(emptyCompletedRun), false);
    assert.equal(isEligibleInterventionRun(eligibleRun), true);

    // 1. Empty run list
    assert.equal(selectDefaultInterventionRunId([]), "");

    // 2. Only failed runs
    assert.equal(selectDefaultInterventionRunId([failedRun]), "");

    // 3. Only historical-demo runs
    assert.equal(selectDefaultInterventionRunId([demoRun]), "");

    // 4. Runs exist but none are eligible
    assert.equal(
      selectDefaultInterventionRunId([failedRun, runningRun, demoRun, emptyCompletedRun]),
      ""
    );

    // 5. An eligible run becomes available later (previousSelectedRunId was "")
    assert.equal(
      selectDefaultInterventionRunId(
        [eligibleRun, failedRun, runningRun, demoRun, emptyCompletedRun],
        undefined,
        ""
      ),
      eligibleRun.id
    );

    // 6. Manual eligible-run selection remains intact even when a newer eligible run exists
    assert.equal(
      selectDefaultInterventionRunId(
        [newerEligibleRun, eligibleRun, failedRun],
        undefined,
        eligibleRun.id
      ),
      eligibleRun.id
    );

    // Explicit initialRunId is honored
    assert.equal(
      selectDefaultInterventionRunId([failedRun, eligibleRun], VALID_RUN_ID),
      VALID_RUN_ID
    );
  });

  it("rejects unvalidated model runs from automatic eligibility and resolves deep-linked, older, and cancelled runs safely", async () => {
    const unvalidatedRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000021",
      status: "completed",
      totalScored: 25,
      modelVersion: {
        ...baseRun.modelVersion,
        validationStatus: "unvalidated",
      },
    };
    const demoRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000022",
      runType: "historical_demo",
      status: "completed",
      totalScored: 15,
    };
    const olderEligibleRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000023",
      status: "completed",
      totalScored: 40,
    };
    const deepLinkedRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000024",
      status: "completed",
      totalScored: 18,
    };

    // 4. Unvalidated model run is not automatically eligible
    assert.equal(isEligibleInterventionRun(unvalidatedRun), false);

    // 1. Valid initialRunId absent from page 1 is fetched and resolved into runs
    const deepLinkResult = await resolveInterventionRunsAndSelection({
      initialRunId: deepLinkedRun.id,
      signal: new AbortController().signal,
      fetchRuns: async () => ({
        status: "ok",
        data: { items: [unvalidatedRun], page: 1, pageSize: 20, totalCount: 25 },
      }),
      fetchRunDetail: async (id) => {
        assert.equal(id, deepLinkedRun.id);
        return { status: "ok", run: deepLinkedRun };
      },
    });
    assert.equal(deepLinkResult.status, "ready");
    if (deepLinkResult.status === "ready") {
      assert.equal(deepLinkResult.selectedRunId, deepLinkedRun.id);
      assert.equal(
        deepLinkResult.runs.some((r) => r.id === deepLinkedRun.id),
        true
      );
      assert.equal(deepLinkResult.requestedRunError, undefined);
    }

    // 2. Nonexistent or cross-tenant initialRunId returns not-found without selecting another run
    const notFoundResult = await resolveInterventionRunsAndSelection({
      initialRunId: "0195c7c2-0000-7000-8000-000000000099",
      signal: new AbortController().signal,
      fetchRuns: async () => ({
        status: "ok",
        data: { items: [olderEligibleRun], page: 1, pageSize: 20, totalCount: 1 },
      }),
      fetchRunDetail: async () => ({
        status: "not-found",
        message: "Tahmin çalıştırması bulunamadı.",
      }),
    });
    assert.equal(notFoundResult.status, "ready");
    if (notFoundResult.status === "ready") {
      assert.equal(notFoundResult.selectedRunId, "");
      assert.equal(notFoundResult.requestedRunError?.status, "not-found");
    }

    // 3. Valid older eligible run is found via bounded filtered search when page 1 has only ineligible runs
    let filteredQuerySeen: { status?: string; runType?: string } | undefined;
    const olderSearchResult = await resolveInterventionRunsAndSelection({
      signal: new AbortController().signal,
      fetchRuns: async (params) => {
        if (params.status || params.runType) {
          filteredQuerySeen = { status: params.status, runType: params.runType };
          return {
            status: "ok",
            data: { items: [olderEligibleRun], page: 1, pageSize: 100, totalCount: 25 },
          };
        }
        return {
          status: "ok",
          data: { items: [unvalidatedRun, demoRun], page: 1, pageSize: 20, totalCount: 25 },
        };
      },
    });
    assert.deepEqual(filteredQuerySeen, {
      status: "completed",
      runType: "historical_simulation",
    });
    assert.equal(olderSearchResult.status, "ready");
    if (olderSearchResult.status === "ready") {
      assert.equal(olderSearchResult.selectedRunId, olderEligibleRun.id);
      assert.equal(
        olderSearchResult.runs.some((r) => r.id === olderEligibleRun.id),
        true
      );
    }

    // 5. Explicitly requested demo/unvalidated run can be inspected read-only (selected, but not eligible for Top-K)
    const explicitDemoResult = await resolveInterventionRunsAndSelection({
      initialRunId: demoRun.id,
      signal: new AbortController().signal,
      fetchRuns: async () => ({
        status: "ok",
        data: { items: [olderEligibleRun], page: 1, pageSize: 20, totalCount: 2 },
      }),
      fetchRunDetail: async () => ({ status: "ok", run: demoRun }),
    });
    assert.equal(explicitDemoResult.status, "ready");
    if (explicitDemoResult.status === "ready") {
      assert.equal(explicitDemoResult.selectedRunId, demoRun.id);
      assert.equal(isEligibleInterventionRun(demoRun), false);
    }

    // 7. Request cancellation prevents stale detail results from resolving
    const abortController = new AbortController();
    const cancelledResult = await resolveInterventionRunsAndSelection({
      initialRunId: deepLinkedRun.id,
      signal: abortController.signal,
      fetchRuns: async () => ({
        status: "ok",
        data: { items: [], page: 1, pageSize: 20, totalCount: 1 },
      }),
      fetchRunDetail: async () => {
        abortController.abort();
        return { status: "ok", run: deepLinkedRun };
      },
    });
    assert.equal(cancelledResult.status, "error");
  });

  it("sets searchLimitReached accurately across 500-record limit, under-limit, fifth-page hit, early hit, deep-link failure, and abort", async () => {
    const ineligibleSimRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000031",
      status: "completed",
      totalScored: 0,
    };
    const eligibleRun = {
      ...baseRun,
      id: "0195c7c2-0000-7000-8000-000000000032",
      status: "completed",
      totalScored: 12,
    };

    // 1. Exactly 500 matching records (5 pages x 100) with no eligible run and totalCount > 500 -> searchLimitReached: true
    let pagesFetched1 = 0;
    const limitReachedResult = await resolveInterventionRunsAndSelection({
      signal: new AbortController().signal,
      fetchRuns: async (params) => {
        if (!params.status) {
          return {
            status: "ok",
            data: { items: [ineligibleSimRun], page: 1, pageSize: 20, totalCount: 550 },
          };
        }
        pagesFetched1++;
        return {
          status: "ok",
          data: {
            items: Array.from({ length: 100 }, (_, idx) => ({
              ...ineligibleSimRun,
              id: `0195c7c2-0000-7000-8000-00000000${String(pagesFetched1 * 100 + idx).padStart(4, "0")}`,
            })),
            page: params.page ?? 1,
            pageSize: 100,
            totalCount: 550,
          },
        };
      },
    });
    assert.equal(pagesFetched1, 5);
    assert.equal(limitReachedResult.status, "ready");
    if (limitReachedResult.status === "ready") {
      assert.equal(limitReachedResult.selectedRunId, "");
      assert.equal(limitReachedResult.searchLimitReached, true);
    }

    // 2. Fewer than 500 matching records with no eligible run -> searchLimitReached: false
    const underLimitResult = await resolveInterventionRunsAndSelection({
      signal: new AbortController().signal,
      fetchRuns: async (params) => {
        if (!params.status) {
          return {
            status: "ok",
            data: { items: [ineligibleSimRun], page: 1, pageSize: 20, totalCount: 150 },
          };
        }
        return {
          status: "ok",
          data: { items: [ineligibleSimRun], page: params.page ?? 1, pageSize: 100, totalCount: 150 },
        };
      },
    });
    assert.equal(underLimitResult.status, "ready");
    if (underLimitResult.status === "ready") {
      assert.equal(underLimitResult.selectedRunId, "");
      assert.equal(underLimitResult.searchLimitReached, false);
    }

    // 3. Eligible run found on the 5th page -> searchLimitReached: false
    const fifthPageHitResult = await resolveInterventionRunsAndSelection({
      signal: new AbortController().signal,
      fetchRuns: async (params) => {
        if (!params.status) {
          return {
            status: "ok",
            data: { items: [ineligibleSimRun], page: 1, pageSize: 20, totalCount: 550 },
          };
        }
        const p = params.page ?? 1;
        return {
          status: "ok",
          data: {
            items: p === 5 ? [eligibleRun] : [ineligibleSimRun],
            page: p,
            pageSize: 100,
            totalCount: 550,
          },
        };
      },
    });
    assert.equal(fifthPageHitResult.status, "ready");
    if (fifthPageHitResult.status === "ready") {
      assert.equal(fifthPageHitResult.selectedRunId, eligibleRun.id);
      assert.equal(fifthPageHitResult.searchLimitReached, false);
    }

    // 4. Eligible run found earlier (page 2) -> searchLimitReached: false and stops before pages 3..5
    let pagesFetched4 = 0;
    const earlyHitResult = await resolveInterventionRunsAndSelection({
      signal: new AbortController().signal,
      fetchRuns: async (params) => {
        if (!params.status) {
          return {
            status: "ok",
            data: { items: [ineligibleSimRun], page: 1, pageSize: 20, totalCount: 550 },
          };
        }
        pagesFetched4++;
        const p = params.page ?? 1;
        return {
          status: "ok",
          data: {
            items: p === 2 ? [eligibleRun] : [ineligibleSimRun],
            page: p,
            pageSize: 100,
            totalCount: 550,
          },
        };
      },
    });
    assert.equal(pagesFetched4, 2);
    assert.equal(earlyHitResult.status, "ready");
    if (earlyHitResult.status === "ready") {
      assert.equal(earlyHitResult.selectedRunId, eligibleRun.id);
      assert.equal(earlyHitResult.searchLimitReached, false);
    }

    // 5. Deep-link failure behavior remains unchanged (searchLimitReached: false)
    const deepLinkFailResult = await resolveInterventionRunsAndSelection({
      initialRunId: "0195c7c2-0000-7000-8000-000000000098",
      signal: new AbortController().signal,
      fetchRuns: async () => ({
        status: "ok",
        data: { items: [ineligibleSimRun], page: 1, pageSize: 20, totalCount: 550 },
      }),
      fetchRunDetail: async () => ({
        status: "not-found",
        message: "Tahmin çalıştırması bulunamadı.",
      }),
    });
    assert.equal(deepLinkFailResult.status, "ready");
    if (deepLinkFailResult.status === "ready") {
      assert.equal(deepLinkFailResult.selectedRunId, "");
      assert.equal(deepLinkFailResult.searchLimitReached, false);
      assert.equal(deepLinkFailResult.requestedRunError?.status, "not-found");
    }

    // 6. Aborted search does not return a misleading searchLimitReached result
    const abortCtrl = new AbortController();
    const abortedSearchResult = await resolveInterventionRunsAndSelection({
      signal: abortCtrl.signal,
      fetchRuns: async (params) => {
        if (!params.status) {
          return {
            status: "ok",
            data: { items: [ineligibleSimRun], page: 1, pageSize: 20, totalCount: 550 },
          };
        }
        abortCtrl.abort();
        return {
          status: "ok",
          data: { items: [ineligibleSimRun], page: 1, pageSize: 100, totalCount: 550 },
        };
      },
    });
    assert.equal(abortedSearchResult.status, "error");
  });
});
