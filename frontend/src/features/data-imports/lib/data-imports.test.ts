import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { NextResponse } from "next/server";
import { submitDataImportRequest } from "@/features/data-imports/lib/data-import-api";
import { BackendApiError } from "@/lib/api/backend-errors";
import { handleDataImportBffRequest } from "@/lib/data-imports/bff-handler";
import {
  canImportForTenantRole,
  MAX_TOTAL_MULTIPART_BYTES,
  validateSelectedImportFiles,
} from "@/lib/validation/data-import-schemas";
import type { TenantDataImportReport } from "@/types/data-import";

const VALID_TENANT_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789af";

function makeSampleReport(applied: boolean): TenantDataImportReport {
  return {
    tenantId: VALID_TENANT_ID,
    applied,
    totalPlanRows: 2,
    totalAccountRows: 2,
    importableAccounts: 2,
    existingAccounts: 0,
    accountsToCreate: 2,
    accountsCreated: applied ? 2 : 0,
    totalSubscriptionRows: 2,
    importableSubscriptions: 2,
    existingSubscriptions: 0,
    subscriptionsToCreate: 2,
    subscriptionsCreated: applied ? 2 : 0,
    skippedRecords: [],
  };
}

function makeCsvFile(name: string, content = "col\nval\n"): File {
  return new File([content], name, { type: "text/csv" });
}

function makeMultipartRequest(
  files: Partial<Record<"plansFile" | "accountsFile" | "subscriptionsFile", File>>,
  extraFields?: Record<string, string>
): Request {
  const form = new FormData();
  if (files.plansFile) form.append("plansFile", files.plansFile);
  if (files.accountsFile) form.append("accountsFile", files.accountsFile);
  if (files.subscriptionsFile) form.append("subscriptionsFile", files.subscriptionsFile);
  if (extraFields) {
    for (const [k, v] of Object.entries(extraFields)) {
      form.append(k, v);
    }
  }

  return new Request("http://localhost:3000/api/data-imports/preview", {
    method: "POST",
    body: form,
  });
}

describe("data import validation and permissions", () => {
  it("validates required CSV files, extensions, non-empty size, and 10 MiB total limit", () => {
    const valid = validateSelectedImportFiles({
      plansFile: makeCsvFile("plans.csv"),
      accountsFile: makeCsvFile("accounts.csv"),
      subscriptionsFile: makeCsvFile("subscriptions.csv"),
    });
    assert.equal(valid.valid, true);

    const missing = validateSelectedImportFiles({
      plansFile: makeCsvFile("plans.csv"),
      accountsFile: null,
      subscriptionsFile: makeCsvFile("subscriptions.csv"),
    });
    assert.equal(missing.valid, false);

    const badExt = validateSelectedImportFiles({
      plansFile: makeCsvFile("plans.txt"),
      accountsFile: makeCsvFile("accounts.csv"),
      subscriptionsFile: makeCsvFile("subscriptions.csv"),
    });
    assert.equal(badExt.valid, false);

    const emptyFile = validateSelectedImportFiles({
      plansFile: new File([], "plans.csv", { type: "text/csv" }),
      accountsFile: makeCsvFile("accounts.csv"),
      subscriptionsFile: makeCsvFile("subscriptions.csv"),
    });
    assert.equal(emptyFile.valid, false);

    const hugeFile = new File(
      [new Uint8Array(MAX_TOTAL_MULTIPART_BYTES + 1)],
      "accounts.csv",
      { type: "text/csv" }
    );
    const oversized = validateSelectedImportFiles({
      plansFile: makeCsvFile("plans.csv"),
      accountsFile: hugeFile,
      subscriptionsFile: makeCsvFile("subscriptions.csv"),
    });
    assert.equal(oversized.valid, false);
  });

  it("restricts viewer role from write/import controls while allowing owner, admin, and analyst", () => {
    assert.equal(canImportForTenantRole("viewer"), false);
    assert.equal(canImportForTenantRole("owner"), true);
    assert.equal(canImportForTenantRole("admin"), true);
    assert.equal(canImportForTenantRole("analyst"), true);
  });
});

describe("data import client API", () => {
  it("forwards multipart FormData without manual Content-Type and maps 200/401/403/404/409/413/400/network", async () => {
    const files = {
      plansFile: makeCsvFile("plans.csv"),
      accountsFile: makeCsvFile("accounts.csv"),
      subscriptionsFile: makeCsvFile("subscriptions.csv"),
    };

    // 200 OK preview
    let capturedInit: RequestInit | undefined;
    const okPreview = await submitDataImportRequest("preview", files, async (_url, init) => {
      capturedInit = init;
      return new Response(JSON.stringify(makeSampleReport(false)), {
        status: 200,
        headers: { "content-type": "application/json" },
      });
    });
    assert.equal(okPreview.status, "ok", JSON.stringify(okPreview));
    assert.equal(okPreview.report.applied, false);
    assert.ok(capturedInit?.body instanceof FormData);
    assert.equal(capturedInit?.headers, undefined);

    // 200 OK apply
    const okApply = await submitDataImportRequest("apply", files, async () =>
      new Response(JSON.stringify(makeSampleReport(true)), {
        status: 200,
        headers: { "content-type": "application/json" },
      })
    );
    assert.equal(okApply.status, "ok");
    assert.equal(okApply.report.accountsCreated, 2);

    // 401
    const unauth = await submitDataImportRequest("preview", files, async () =>
      new Response(null, { status: 401 })
    );
    assert.equal(unauth.status, "unauthorized");

    // 403
    const forbidden = await submitDataImportRequest("apply", files, async () =>
      new Response(JSON.stringify({ detail: "Yetkisiz" }), {
        status: 403,
        headers: { "content-type": "application/problem+json" },
      })
    );
    assert.equal(forbidden.status, "forbidden");

    // 409
    const conflict = await submitDataImportRequest("apply", files, async () =>
      new Response(JSON.stringify({ detail: "Çakışma" }), {
        status: 409,
        headers: { "content-type": "application/problem+json" },
      })
    );
    assert.equal(conflict.status, "conflict");

    // 400, 404, 413
    for (const code of [400, 404, 413]) {
      const res = await submitDataImportRequest("preview", files, async () =>
        new Response(JSON.stringify({ detail: `Error ${code}` }), {
          status: code,
          headers: { "content-type": "application/problem+json" },
        })
      );
      assert.equal(res.status, "error");
      assert.equal(res.message, `Error ${code}`);
    }

    // Network error
    const networkErr = await submitDataImportRequest("preview", files, async () => {
      throw new Error("ECONNREFUSED");
    });
    assert.equal(networkErr.status, "error");
  });
});

describe("data import BFF handler", () => {
  it("enforces CSRF, auth/tenant cookies, preserves only CSV file fields, strips tenantId, and sets no-store", async () => {
    const req = makeMultipartRequest(
      {
        plansFile: makeCsvFile("plans.csv"),
        accountsFile: makeCsvFile("accounts.csv"),
        subscriptionsFile: makeCsvFile("subscriptions.csv"),
      },
      { tenantId: "spoofed-tenant-id" }
    );

    // 1. CSRF rejection
    const csrfRes = await handleDataImportBffRequest(req, "preview", {
      validateCsrf: () =>
        NextResponse.json(
          { status: 403, title: "CSRF", detail: "Origin mismatch" },
          { status: 403, headers: { "Cache-Control": "no-store" } }
        ),
      requireSessionAndTenant: async () => {
        throw new Error("should not reach session");
      },
      forwardImport: async () => makeSampleReport(false),
      onError: async () => NextResponse.json({ status: 500, title: "err", detail: "err" }, { status: 500 }),
    });
    assert.equal(csrfRes.status, 403);
    assert.equal(csrfRes.headers.get("cache-control"), "no-store");

    // 2. Missing auth/tenant rejection
    const missingAuthRes = await handleDataImportBffRequest(req, "preview", {
      validateCsrf: () => null,
      requireSessionAndTenant: async () => ({
        ok: false,
        response: NextResponse.json(
          { status: 401, title: "Unauthorized", detail: "Missing token" },
          { status: 401, headers: { "Cache-Control": "no-store" } }
        ),
      }),
      forwardImport: async () => makeSampleReport(false),
      onError: async () => NextResponse.json({ status: 500, title: "err", detail: "err" }, { status: 500 }),
    });
    assert.equal(missingAuthRes.status, 401);

    // 3. Missing file field -> 400
    const missingFileReq = makeMultipartRequest({
      plansFile: makeCsvFile("plans.csv"),
      accountsFile: makeCsvFile("accounts.csv"),
    });
    const missingFileRes = await handleDataImportBffRequest(missingFileReq, "preview", {
      validateCsrf: () => null,
      requireSessionAndTenant: async () => ({
        ok: true,
        accessToken: "jwt",
        tenantId: VALID_TENANT_ID,
      }),
      forwardImport: async () => makeSampleReport(false),
      onError: async () => NextResponse.json({ status: 500, title: "err", detail: "err" }, { status: 500 }),
    });
    assert.equal(missingFileRes.status, 400);
    assert.equal(missingFileRes.headers.get("cache-control"), "no-store");

    // 4. Successful forwarding strips extra fields and preserves file fields
    const capturedForms: FormData[] = [];
    const okRes = await handleDataImportBffRequest(req, "apply", {
      validateCsrf: () => null,
      requireSessionAndTenant: async () => ({
        ok: true,
        accessToken: "jwt",
        tenantId: VALID_TENANT_ID,
      }),
      forwardImport: async (_token, _tenantId, form, mode) => {
        capturedForms.push(form);
        return makeSampleReport(mode === "apply");
      },
      onError: async () => NextResponse.json({ status: 500, title: "err", detail: "err" }, { status: 500 }),
    });
    assert.equal(okRes.status, 200);
    assert.equal(okRes.headers.get("cache-control"), "no-store");
    assert.equal(capturedForms.length, 1);
    const forwardedForm = capturedForms[0];
    assert.ok(forwardedForm.get("plansFile") !== null);
    assert.ok(forwardedForm.get("accountsFile") !== null);
    assert.ok(forwardedForm.get("subscriptionsFile") !== null);
    assert.equal(forwardedForm.get("tenantId"), null);

    // 5. Backend 409 error forwarding
    const conflictReq = makeMultipartRequest({
      plansFile: makeCsvFile("plans.csv"),
      accountsFile: makeCsvFile("accounts.csv"),
      subscriptionsFile: makeCsvFile("subscriptions.csv"),
    });
    const conflictRes = await handleDataImportBffRequest(conflictReq, "apply", {
      validateCsrf: () => null,
      requireSessionAndTenant: async () => ({
        ok: true,
        accessToken: "jwt",
        tenantId: VALID_TENANT_ID,
      }),
      forwardImport: async () => {
        throw new BackendApiError({
          status: 409,
          title: "Conflict",
          detail: "Duplicate concurrent import",
        });
      },
      onError: async (err) => {
        const apiErr = err as BackendApiError;
        return NextResponse.json(
          { status: apiErr.status, title: apiErr.title, detail: apiErr.detail },
          { status: apiErr.status, headers: { "Cache-Control": "no-store" } }
        );
      },
    });
    assert.equal(conflictRes.status, 409);
    assert.equal(conflictRes.headers.get("cache-control"), "no-store");

    // 6. Content-Length above 10 MiB limit -> 413 without forwarding to backend
    let forwardedOversizedByHeader = false;
    const headerOversizedReq = new Request("http://localhost:3000/api/data-imports/preview", {
      method: "POST",
      headers: {
        "content-type": "multipart/form-data; boundary=----test",
        "content-length": String(MAX_TOTAL_MULTIPART_BYTES + 1),
      },
      body: "small-placeholder",
    });
    const headerOversizedRes = await handleDataImportBffRequest(headerOversizedReq, "preview", {
      validateCsrf: () => null,
      requireSessionAndTenant: async () => ({
        ok: true,
        accessToken: "jwt",
        tenantId: VALID_TENANT_ID,
      }),
      forwardImport: async () => {
        forwardedOversizedByHeader = true;
        return makeSampleReport(false);
      },
    });
    assert.equal(headerOversizedRes.status, 413);
    assert.equal(headerOversizedRes.headers.get("cache-control"), "no-store");
    assert.equal(forwardedOversizedByHeader, false);

    // 7. Actual streamed body above 10 MiB without Content-Length -> 413 without forwarding to backend
    let forwardedOversizedStream = false;
    const chunkSize = 1024 * 1024; // 1 MiB
    const totalChunks = 11; // 11 MiB > 10 MiB
    let sentChunks = 0;
    const oversizedStream = new ReadableStream<Uint8Array>({
      pull(controller) {
        if (sentChunks >= totalChunks) {
          controller.close();
          return;
        }
        controller.enqueue(new Uint8Array(chunkSize));
        sentChunks++;
      },
    });
    const streamOversizedReq = new Request("http://localhost:3000/api/data-imports/apply", {
      method: "POST",
      headers: {
        "content-type": "multipart/form-data; boundary=----test",
      },
      body: oversizedStream,
      duplex: "half",
    } as RequestInit);
    const streamOversizedRes = await handleDataImportBffRequest(streamOversizedReq, "apply", {
      validateCsrf: () => null,
      requireSessionAndTenant: async () => ({
        ok: true,
        accessToken: "jwt",
        tenantId: VALID_TENANT_ID,
      }),
      forwardImport: async () => {
        forwardedOversizedStream = true;
        return makeSampleReport(true);
      },
    });
    assert.equal(streamOversizedRes.status, 413);
    assert.equal(streamOversizedRes.headers.get("cache-control"), "no-store");
    assert.equal(forwardedOversizedStream, false);
  });
});
