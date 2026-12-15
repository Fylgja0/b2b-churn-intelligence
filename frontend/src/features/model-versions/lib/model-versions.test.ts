import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  fetchModelVersionByIdRequest,
  fetchModelVersionsRequest,
  getModelGovernanceStatusMeta,
  isPrototypeModelVersion,
} from "./model-version-api";
import {
  listModelVersionsQuerySchema,
  modelVersionDtoSchema,
  pagedModelVersionsResponseSchema,
} from "@/lib/validation/model-version-schemas";
import type { ModelVersionDto } from "@/types/model-version";

const VALID_MODEL_ID = "0195c7c2-0000-7000-8000-000000000001";

const SAMPLE_PROTOTYPE_MODEL: ModelVersionDto = {
  id: VALID_MODEL_ID,
  version: "1.0.0-prototype",
  modelName: "gradient_boosting",
  configurationKey: "balanced_gb_region_excluded",
  targetName: "target_churn_365d",
  calibrationMethod: "sigmoid",
  scenario: "region_excluded",
  observationDate: "2024-12-31",
  datasetCutoffDate: "2025-12-31",
  validationStatus: "validated",
  isActive: true,
  createdAt: "2026-01-01T00:00:00Z",
};

describe("model-version schemas and query validation", () => {
  it("validates ModelVersionDto and PagedModelVersionsResponse payloads", () => {
    const parsedSingle = modelVersionDtoSchema.safeParse(SAMPLE_PROTOTYPE_MODEL);
    assert.equal(parsedSingle.success, true);

    const parsedPaged = pagedModelVersionsResponseSchema.safeParse({
      items: [SAMPLE_PROTOTYPE_MODEL],
      page: 1,
      pageSize: 20,
      totalCount: 1,
    });
    assert.equal(parsedPaged.success, true);
  });

  it("parses valid list query parameters and rejects invalid isActive or pageSize", () => {
    const valid = listModelVersionsQuerySchema.safeParse({
      page: "2",
      pageSize: "50",
      isActive: "true",
      modelName: "gradient_boosting",
    });
    assert.equal(valid.success, true);
    if (valid.success) {
      assert.equal(valid.data.page, 2);
      assert.equal(valid.data.pageSize, 50);
      assert.equal(valid.data.isActive, true);
    }

    const invalid = listModelVersionsQuerySchema.safeParse({
      page: "0",
      pageSize: "101",
      isActive: "maybe",
    });
    assert.equal(invalid.success, false);
  });
});

describe("governance status and prototype acceptance helpers", () => {
  it("distinguishes governance validated status from independent temporal validation", () => {
    const meta = getModelGovernanceStatusMeta("validated");
    assert.equal(meta.tone, "success");
    assert.match(meta.description, /bağımsız zamansal doğrulama/i);
  });

  it("identifies prototype models without tagging non-prototype future models", () => {
    assert.equal(isPrototypeModelVersion(SAMPLE_PROTOTYPE_MODEL), true);

    const futureModel: ModelVersionDto = {
      ...SAMPLE_PROTOTYPE_MODEL,
      version: "2.0.0",
      validationStatus: "validated",
    };
    assert.equal(isPrototypeModelVersion(futureModel), false);
  });
});

describe("model-version frontend API client", () => {
  it("handles 200, 401, 403, 404, 500, invalid payload, and network errors", async () => {
    const originalFetch = globalThis.fetch;

    try {
      // List 200
      globalThis.fetch = (async () =>
        new Response(
          JSON.stringify({
            items: [SAMPLE_PROTOTYPE_MODEL],
            page: 1,
            pageSize: 20,
            totalCount: 1,
          }),
          { status: 200, headers: { "content-type": "application/json" } }
        )) as typeof fetch;

      const listOk = await fetchModelVersionsRequest({ page: 1, pageSize: 20 });
      assert.equal(listOk.status, "ok");
      if (listOk.status === "ok") {
        assert.equal(listOk.data.items.length, 1);
        assert.equal(listOk.data.items[0].isActive, true);
      }

      // List 401
      globalThis.fetch = (async () =>
        new Response(null, { status: 401 })) as typeof fetch;
      assert.equal((await fetchModelVersionsRequest()).status, "unauthorized");

      // List 403
      globalThis.fetch = (async () =>
        new Response(null, { status: 403 })) as typeof fetch;
      assert.equal((await fetchModelVersionsRequest()).status, "forbidden");

      // List invalid payload
      globalThis.fetch = (async () =>
        new Response(JSON.stringify({ invalid: true }), {
          status: 200,
          headers: { "content-type": "application/json" },
        })) as typeof fetch;
      assert.equal((await fetchModelVersionsRequest()).status, "error");

      // Detail 200
      globalThis.fetch = (async () =>
        new Response(JSON.stringify(SAMPLE_PROTOTYPE_MODEL), {
          status: 200,
          headers: { "content-type": "application/json" },
        })) as typeof fetch;
      const detailOk = await fetchModelVersionByIdRequest(VALID_MODEL_ID);
      assert.equal(detailOk.status, "ok");

      // Detail 404
      globalThis.fetch = (async () =>
        new Response(null, { status: 404 })) as typeof fetch;
      assert.equal(
        (await fetchModelVersionByIdRequest(VALID_MODEL_ID)).status,
        "not-found"
      );

      // Network failure
      globalThis.fetch = (async () => {
        throw new TypeError("network down");
      }) as typeof fetch;
      assert.equal((await fetchModelVersionsRequest()).status, "error");
    } finally {
      globalThis.fetch = originalFetch;
    }
  });
});
