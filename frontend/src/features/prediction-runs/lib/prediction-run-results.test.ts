import assert from "node:assert/strict";
import { describe, it } from "node:test";
import {
  applyChurnPredictionsFilter,
  applyChurnPredictionsPage,
  applyChurnPredictionsSort,
  buildChurnPredictionsQueryUrl,
  buildDemoInterventionPreviewHref,
  createDefaultChurnPredictionsQueryState,
  fetchChurnPredictionsByRunRequest,
  hasActiveChurnPredictionFilters,
  hasNonDefaultChurnPredictionQuery,
  parseProbabilityPercentInput,
  resetChurnPredictionsQueryState,
  shouldShowDemoInterventionPreviewShortcut,
  validateChurnPredictionFilterDraft,
} from "@/features/prediction-runs/lib/prediction-run-api";
import {
  listChurnPredictionsQuerySchema,
  MAX_CHURN_PREDICTION_SEARCH_LENGTH,
} from "@/lib/validation/prediction-run-schemas";

const VALID_RUN_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ab";
const VALID_TENANT_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ac";
const VALID_SUBSCRIPTION_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ad";
const VALID_ACCOUNT_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ae";
const VALID_PREDICTION_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789af";

describe("listChurnPredictionsQuerySchema (BFF query validation)", () => {
  it("parses defaults when query parameters are omitted or empty", () => {
    const parsed = listChurnPredictionsQuerySchema.safeParse({
      page: null,
      pageSize: null,
      search: "   ",
      minProbability: "",
      maxProbability: null,
      sortBy: "",
      sortDirection: null,
    });

    assert.equal(parsed.success, true);
    assert.deepEqual(parsed.data, {
      page: 1,
      pageSize: 20,
      search: undefined,
      minProbability: undefined,
      maxProbability: undefined,
      sortBy: undefined,
      sortDirection: undefined,
    });
  });

  it("parses valid combined filters, sorting, and pagination", () => {
    const parsed = listChurnPredictionsQuerySchema.safeParse({
      page: "2",
      pageSize: "50",
      search: "  Enterprise  ",
      minProbability: "0.25",
      maxProbability: "0.85",
      sortBy: "mrr",
      sortDirection: "desc",
    });

    assert.equal(parsed.success, true);
    assert.deepEqual(parsed.data, {
      page: 2,
      pageSize: 50,
      search: "Enterprise",
      minProbability: 0.25,
      maxProbability: 0.85,
      sortBy: "mrr",
      sortDirection: "desc",
    });
  });

  it("accepts inclusive boundary probabilities 0 and 1 and equal bounds", () => {
    const parsedZeroOne = listChurnPredictionsQuerySchema.safeParse({
      minProbability: "0",
      maxProbability: "1",
    });
    assert.equal(parsedZeroOne.success, true);
    assert.equal(parsedZeroOne.data.minProbability, 0);
    assert.equal(parsedZeroOne.data.maxProbability, 1);

    const parsedEqual = listChurnPredictionsQuerySchema.safeParse({
      minProbability: "0.5",
      maxProbability: "0.5",
    });
    assert.equal(parsedEqual.success, true);
    assert.equal(parsedEqual.data.minProbability, 0.5);
    assert.equal(parsedEqual.data.maxProbability, 0.5);
  });

  it("rejects invalid pagination, probability bounds, search length, and sort parameters", () => {
    const invalidCases = [
      { page: "0" },
      { page: "-2" },
      { page: "abc" },
      { pageSize: "0" },
      { pageSize: "101" },
      { search: "a".repeat(MAX_CHURN_PREDICTION_SEARCH_LENGTH + 1) },
      { minProbability: "-0.01" },
      { minProbability: "1.01" },
      { minProbability: "abc" },
      { minProbability: "1e-1" },
      { maxProbability: "-0.5" },
      { maxProbability: "1.5" },
      { maxProbability: "NaN" },
      { minProbability: "0.8", maxProbability: "0.2" },
      { sortBy: "invalidField" },
      { sortBy: "RANK" },
      { sortDirection: "up" },
      { sortDirection: "DESC" },
    ];

    for (const input of invalidCases) {
      const parsed = listChurnPredictionsQuerySchema.safeParse(input);
      assert.equal(
        parsed.success,
        false,
        `Expected validation failure for ${JSON.stringify(input)}`
      );
    }
  });
});

describe("parseProbabilityPercentInput & validateChurnPredictionFilterDraft", () => {
  it("converts percentage inputs including Turkish comma decimals to [0, 1]", () => {
    assert.deepEqual(parseProbabilityPercentInput("", "Minimum olasılık"), {
      valid: true,
      value: undefined,
    });
    assert.deepEqual(parseProbabilityPercentInput("0", "Minimum olasılık"), {
      valid: true,
      value: 0,
    });
    assert.deepEqual(parseProbabilityPercentInput("100", "Maksimum olasılık"), {
      valid: true,
      value: 1,
    });
    assert.deepEqual(
      parseProbabilityPercentInput("37,5", "Minimum olasılık"),
      {
        valid: true,
        value: 0.375,
      }
    );
    assert.deepEqual(
      parseProbabilityPercentInput("37,55", "Minimum olasılık"),
      {
        valid: true,
        value: 0.3755,
      }
    );
    assert.deepEqual(
      parseProbabilityPercentInput("37.55", "Maksimum olasılık"),
      {
        valid: true,
        value: 0.3755,
      }
    );
    assert.deepEqual(
      validateChurnPredictionFilterDraft({
        search: "",
        minProbabilityPercent: "37,55",
        maxProbabilityPercent: "37.55",
      }),
      {
        valid: true,
        search: "",
        minProbability: 0.3755,
        maxProbability: 0.3755,
      }
    );
  });

  it("rejects out-of-range, non-numeric, and inverted probability drafts", () => {
    const inverted = validateChurnPredictionFilterDraft({
      search: "acme",
      minProbabilityPercent: "80",
      maxProbabilityPercent: "20",
    });
    assert.equal(inverted.valid, false);

    const negative = validateChurnPredictionFilterDraft({
      search: "",
      minProbabilityPercent: "-5",
      maxProbabilityPercent: "",
    });
    assert.equal(negative.valid, false);

    const overHundred = validateChurnPredictionFilterDraft({
      search: "",
      minProbabilityPercent: "",
      maxProbabilityPercent: "100.1",
    });
    assert.equal(overHundred.valid, false);

    const tooLongSearch = validateChurnPredictionFilterDraft({
      search: "x".repeat(MAX_CHURN_PREDICTION_SEARCH_LENGTH + 1),
      minProbabilityPercent: "",
      maxProbabilityPercent: "",
    });
    assert.equal(tooLongSearch.valid, false);
  });
});

describe("ChurnPredictionsQueryState transitions and URL builder", () => {
  it("resets to page 1 when filters or sorting change, and preserves them across page navigation", () => {
    let state = createDefaultChurnPredictionsQueryState(20);
    assert.equal(hasActiveChurnPredictionFilters(state), false);
    assert.equal(hasNonDefaultChurnPredictionQuery(state), false);

    // Navigate to page 3
    state = applyChurnPredictionsPage(state, 3);
    assert.equal(state.page, 3);

    // Apply filters -> resets to page 1
    state = applyChurnPredictionsFilter(state, {
      search: "Enterprise",
      minProbability: 0.3,
      maxProbability: 0.9,
    });
    assert.equal(state.page, 1);
    assert.equal(state.search, "Enterprise");
    assert.equal(state.minProbability, 0.3);
    assert.equal(state.maxProbability, 0.9);
    assert.equal(hasActiveChurnPredictionFilters(state), true);

    // Navigate to page 2 -> preserves active filters
    state = applyChurnPredictionsPage(state, 2);
    assert.equal(state.page, 2);
    assert.equal(state.search, "Enterprise");
    assert.equal(state.minProbability, 0.3);
    assert.equal(state.maxProbability, 0.9);

    // Change sortBy -> resets to page 1, preserves filters, picks default desc for mrr
    state = applyChurnPredictionsSort(state, "mrr");
    assert.equal(state.page, 1);
    assert.equal(state.sortBy, "mrr");
    assert.equal(state.sortDirection, "desc");
    assert.equal(state.search, "Enterprise");
    assert.equal(state.minProbability, 0.3);
    assert.equal(state.maxProbability, 0.9);

    // Navigate to page 4 -> preserves both filters and sorting
    state = applyChurnPredictionsPage(state, 4);
    assert.equal(state.page, 4);
    assert.equal(state.sortBy, "mrr");
    assert.equal(state.sortDirection, "desc");
    assert.equal(state.search, "Enterprise");

    // Change sortDirection -> resets to page 1, preserves filters and sortBy
    state = applyChurnPredictionsSort(state, state.sortBy, "asc");
    assert.equal(state.page, 1);
    assert.equal(state.sortBy, "mrr");
    assert.equal(state.sortDirection, "asc");
    assert.equal(state.search, "Enterprise");

    // Reset restores defaults
    state = resetChurnPredictionsQueryState(20);
    assert.deepEqual(state, createDefaultChurnPredictionsQueryState(20));
    assert.equal(hasNonDefaultChurnPredictionQuery(state), false);
  });

  it("serializes combined filters, zero probability, sorting, and pagination into query URL", () => {
    const url = buildChurnPredictionsQueryUrl(VALID_RUN_ID, {
      page: 2,
      pageSize: 20,
      search: "Scale",
      minProbability: 0,
      maxProbability: 0.75,
      sortBy: "scoredAt",
      sortDirection: "desc",
    });

    const parsed = new URL(url, "http://localhost");
    assert.equal(
      parsed.pathname,
      `/api/prediction-runs/${VALID_RUN_ID}/predictions`
    );
    assert.equal(parsed.searchParams.get("page"), "2");
    assert.equal(parsed.searchParams.get("pageSize"), "20");
    assert.equal(parsed.searchParams.get("search"), "Scale");
    assert.equal(parsed.searchParams.get("minProbability"), "0");
    assert.equal(parsed.searchParams.get("maxProbability"), "0.75");
    assert.equal(parsed.searchParams.get("sortBy"), "scoredAt");
    assert.equal(parsed.searchParams.get("sortDirection"), "desc");
  });
});

describe("fetchChurnPredictionsByRunRequest", () => {
  it("forwards combined filter, sort, and page parameters and parses valid response", async () => {
    const originalFetch = globalThis.fetch;
    let requestedUrl = "";

    globalThis.fetch = (async (input: RequestInfo | URL) => {
      requestedUrl = String(input);
      return new Response(
        JSON.stringify({
          items: [
            {
              id: VALID_PREDICTION_ID,
              tenantId: VALID_TENANT_ID,
              predictionRunId: VALID_RUN_ID,
              subscriptionId: VALID_SUBSCRIPTION_ID,
              churnProbability: 0.72,
              rankPosition: 1,
              scoredAt: "2025-02-01T10:00:00Z",
              createdAt: "2025-02-01T10:00:01Z",
              subscription: {
                id: VALID_SUBSCRIPTION_ID,
                externalSubscriptionId: "SUB-001",
                planName: "Scale",
                status: "active",
                mrrAmount: 499,
                seats: 10,
                subscriptionStartDate: "2024-01-01",
                subscriptionEndDate: null,
                account: {
                  id: VALID_ACCOUNT_ID,
                  externalAccountId: "ACC-001",
                  accountName: "Acme Corp",
                  segment: "Enterprise",
                  region: "EU",
                },
              },
            },
          ],
          page: 2,
          pageSize: 20,
          totalCount: 25,
        }),
        {
          status: 200,
          headers: { "content-type": "application/json" },
        }
      );
    }) as typeof fetch;

    try {
      const controller = new AbortController();
      const result = await fetchChurnPredictionsByRunRequest(
        VALID_RUN_ID,
        {
          page: 2,
          pageSize: 20,
          search: "Acme",
          minProbability: 0.5,
          maxProbability: 0.9,
          sortBy: "churnProbability",
          sortDirection: "desc",
        },
        controller.signal
      );

      assert.equal(result.status, "ok");
      if (result.status === "ok") {
        assert.equal(result.data.totalCount, 25);
        assert.equal(result.data.page, 2);
        assert.equal(result.data.items.length, 1);
      }

      const parsedUrl = new URL(requestedUrl, "http://localhost");
      assert.equal(parsedUrl.searchParams.get("page"), "2");
      assert.equal(parsedUrl.searchParams.get("search"), "Acme");
      assert.equal(parsedUrl.searchParams.get("minProbability"), "0.5");
      assert.equal(parsedUrl.searchParams.get("maxProbability"), "0.9");
      assert.equal(parsedUrl.searchParams.get("sortBy"), "churnProbability");
      assert.equal(parsedUrl.searchParams.get("sortDirection"), "desc");
    } finally {
      globalThis.fetch = originalFetch;
    }
  });

  it("maps 400 validation failure from BFF to error result", async () => {
    const originalFetch = globalThis.fetch;
    globalThis.fetch = (async () =>
      new Response(JSON.stringify({ status: 400, title: "Doğrulama hatası." }), {
        status: 400,
        headers: { "content-type": "application/json" },
      })) as typeof fetch;

    try {
      const controller = new AbortController();
      const result = await fetchChurnPredictionsByRunRequest(
        VALID_RUN_ID,
        { page: 1, pageSize: 20 },
        controller.signal
      );

      assert.equal(result.status, "error");
    } finally {
      globalThis.fetch = originalFetch;
    }
  });
});

describe("demo intervention preview shortcut helpers", () => {
  const baseRun = {
    id: VALID_RUN_ID,
    tenantId: VALID_TENANT_ID,
    modelVersionId: "0195a1b2-c3d4-7e5f-8a9b-012345678900",
    initiatedByUserId: null,
    runType: "historical_demo",
    observationDate: "2024-12-31",
    status: "completed",
    totalScored: 1242,
    startedAt: "2026-12-23T10:00:00Z",
    completedAt: "2026-12-23T10:00:05Z",
    errorMessage: null,
    createdAt: "2026-12-23T10:00:00Z",
    modelVersion: {
      id: "0195a1b2-c3d4-7e5f-8a9b-012345678900",
      version: "1.0.0-prototype",
      modelName: "gradient_boosting",
      configurationKey: "balanced_gb_region_excluded",
      targetName: "target_churn_365d",
      calibrationMethod: "sigmoid",
      scenario: "region_excluded",
      observationDate: "2024-12-31",
      datasetCutoffDate: "2025-12-31",
      validationStatus: "prototype_historical_demo_candidate",
      isActive: false,
    },
  };

  it("shows shortcut only for completed historical_demo runs with totalScored > 0", () => {
    assert.equal(shouldShowDemoInterventionPreviewShortcut(baseRun), true);
    assert.equal(
      buildDemoInterventionPreviewHref(VALID_RUN_ID),
      `/interventions?runId=${VALID_RUN_ID}`
    );

    // Must NOT show for operational runs
    assert.equal(
      shouldShowDemoInterventionPreviewShortcut({
        ...baseRun,
        runType: "historical_simulation",
        modelVersion: {
          ...baseRun.modelVersion,
          validationStatus: "validated",
          isActive: true,
        },
      }),
      false
    );

    // Must NOT show for incomplete or 0-scored demo runs
    assert.equal(
      shouldShowDemoInterventionPreviewShortcut({
        ...baseRun,
        status: "running",
      }),
      false
    );
    assert.equal(
      shouldShowDemoInterventionPreviewShortcut({
        ...baseRun,
        totalScored: 0,
      }),
      false
    );
  });
});
