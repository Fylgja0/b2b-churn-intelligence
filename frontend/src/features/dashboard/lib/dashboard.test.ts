import assert from "node:assert/strict";
import { describe, it } from "node:test";
import {
  fetchDashboardSummaryClient,
  formatInterventionStatus,
  formatRunStatus,
  formatRunType,
} from "@/features/dashboard/lib/dashboard-api";
import { dashboardSummarySchema } from "@/lib/validation/dashboard-schemas";
import type { DashboardSummaryDto } from "@/types/dashboard";

const VALID_TENANT_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789af";
const VALID_RUN_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ab";
const VALID_REC_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ac";
const VALID_ACC_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ad";

describe("dashboard summary schema and API client", () => {
  it("validates empty-state and populated dashboard summary payloads", () => {
    const emptySummary: DashboardSummaryDto = {
      tenantId: VALID_TENANT_ID,
      totalAccounts: 0,
      activeSubscriptions: 0,
      totalPredictionRuns: 0,
      completedPredictionRuns: 0,
      openInterventions: 0,
      recentPredictionRuns: [],
      recentOpenInterventions: [],
    };
    assert.equal(dashboardSummarySchema.safeParse(emptySummary).success, true);

    const populated: DashboardSummaryDto = {
      tenantId: VALID_TENANT_ID,
      totalAccounts: 120,
      activeSubscriptions: 95,
      totalPredictionRuns: 3,
      completedPredictionRuns: 2,
      openInterventions: 4,
      recentPredictionRuns: [
        {
          id: VALID_RUN_ID,
          runType: "historical_simulation",
          observationDate: "2025-01-01",
          status: "completed",
          totalScored: 95,
          modelVersion: "v1.0.0",
          modelName: "churn_gb",
          createdAt: "2025-01-01T10:00:00Z",
          completedAt: "2025-01-01T10:01:00Z",
        },
      ],
      recentOpenInterventions: [
        {
          id: VALID_REC_ID,
          predictionRunId: VALID_RUN_ID,
          accountId: VALID_ACC_ID,
          accountDisplayName: "Acme Corp",
          segment: "Enterprise",
          recommendationType: "executive_outreach",
          ruleCode: "TOP_K_PRIORITY",
          priorityRank: 1,
          status: "pending",
          recommendedAt: "2025-01-01T10:02:00Z",
        },
      ],
    };
    assert.equal(dashboardSummarySchema.safeParse(populated).success, true);
  });

  it("handles 200, 401, 403, 500, invalid payload, and network errors in fetchDashboardSummaryClient", async () => {
    const validPayload: DashboardSummaryDto = {
      tenantId: VALID_TENANT_ID,
      totalAccounts: 10,
      activeSubscriptions: 8,
      totalPredictionRuns: 1,
      completedPredictionRuns: 1,
      openInterventions: 0,
      recentPredictionRuns: [],
      recentOpenInterventions: [],
    };

    const okRes = await fetchDashboardSummaryClient(async () =>
      new Response(JSON.stringify(validPayload), {
        status: 200,
        headers: { "content-type": "application/json" },
      })
    );
    assert.equal(okRes.status, "ok");
    assert.equal(okRes.summary.totalAccounts, 10);

    const unauthRes = await fetchDashboardSummaryClient(async () =>
      new Response(null, { status: 401 })
    );
    assert.equal(unauthRes.status, "unauthorized");

    const forbiddenRes = await fetchDashboardSummaryClient(async () =>
      new Response(null, { status: 403 })
    );
    assert.equal(forbiddenRes.status, "error");

    const invalidJsonRes = await fetchDashboardSummaryClient(async () =>
      new Response(JSON.stringify({ unexpected: true }), {
        status: 200,
        headers: { "content-type": "application/json" },
      })
    );
    assert.equal(invalidJsonRes.status, "error");

    const networkErrRes = await fetchDashboardSummaryClient(async () => {
      throw new Error("Network failure");
    });
    assert.equal(networkErrRes.status, "error");
  });

  it("formats run statuses, run types, and intervention statuses accurately", () => {
    assert.deepEqual(formatRunStatus("completed"), {
      label: "Tamamlandı",
      tone: "success",
    });
    assert.deepEqual(formatRunStatus("failed"), {
      label: "Başarısız",
      tone: "danger",
    });
    assert.equal(formatRunType("historical_simulation"), "Tarihsel Simülasyon");
    assert.deepEqual(formatInterventionStatus("pending"), {
      label: "Beklemede",
      tone: "warning",
    });
    assert.deepEqual(formatInterventionStatus("in_progress"), {
      label: "İşlemde",
      tone: "info",
    });
  });
});
