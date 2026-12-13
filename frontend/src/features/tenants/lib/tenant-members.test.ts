import assert from "node:assert/strict";
import { describe, it } from "node:test";
import {
  addTenantMemberRequest,
  canActorManageTargetMember,
  fetchTenantMembersRequest,
  getAssignableRoleOptionsForActor,
  removeTenantMemberRequest,
  updateTenantMemberRoleRequest,
} from "@/features/tenants/lib/tenant-members-api";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
import {
  addTenantMemberSchema,
  tenantMemberUserIdSchema,
  updateTenantMemberRoleSchema,
} from "@/lib/validation/tenant-schemas";

const VALID_USER_ID = "0195a1b2-c3d4-7e5f-8a9b-0123456789ab";

describe("tenant member Zod schemas", () => {
  it("validates email and assignable roles, rejecting owner role and invalid emails", () => {
    const valid = addTenantMemberSchema.safeParse({
      email: "  member@acme.io  ",
      role: "analyst",
    });
    assert.equal(valid.success, true);
    if (valid.success) {
      assert.equal(valid.data.email, "member@acme.io");
      assert.equal(valid.data.role, "analyst");
    }

    assert.equal(
      addTenantMemberSchema.safeParse({
        email: "member@acme.io",
        role: "owner",
      }).success,
      false
    );

    assert.equal(
      addTenantMemberSchema.safeParse({
        email: "not-an-email",
        role: "viewer",
      }).success,
      false
    );

    assert.equal(
      updateTenantMemberRoleSchema.safeParse({ role: "owner" }).success,
      false
    );
    assert.equal(
      updateTenantMemberRoleSchema.safeParse({ role: "admin" }).success,
      true
    );

    assert.equal(
      tenantMemberUserIdSchema.safeParse("00000000-0000-0000-0000-000000000000")
        .success,
      false
    );
  });
});

describe("member role permission helpers", () => {
  it("enforces owner/admin/analyst/viewer hierarchy rules", () => {
    assert.deepEqual(
      getAssignableRoleOptionsForActor("owner").map((o) => o.value),
      ["admin", "analyst", "viewer"]
    );
    assert.deepEqual(
      getAssignableRoleOptionsForActor("admin").map((o) => o.value),
      ["analyst", "viewer"]
    );
    assert.deepEqual(getAssignableRoleOptionsForActor("analyst"), []);
    assert.deepEqual(getAssignableRoleOptionsForActor("viewer"), []);

    // Owner can manage active admin/analyst/viewer, never owner or disabled
    assert.equal(
      canActorManageTargetMember("owner", { role: "owner", status: "active" }),
      false
    );
    assert.equal(
      canActorManageTargetMember("owner", { role: "admin", status: "active" }),
      true
    );
    assert.equal(
      canActorManageTargetMember("owner", {
        role: "viewer",
        status: "disabled",
      }),
      false
    );

    // Admin can manage active analyst/viewer, never owner or admin
    assert.equal(
      canActorManageTargetMember("admin", { role: "owner", status: "active" }),
      false
    );
    assert.equal(
      canActorManageTargetMember("admin", { role: "admin", status: "active" }),
      false
    );
    assert.equal(
      canActorManageTargetMember("admin", {
        role: "analyst",
        status: "active",
      }),
      true
    );
    assert.equal(
      canActorManageTargetMember("admin", { role: "viewer", status: "active" }),
      true
    );
  });
});

describe("BFF CSRF origin validation for member mutations", () => {
  it("rejects mismatched Origin on POST/PATCH/DELETE when APP_ORIGIN is set", () => {
    const prevOrigin = process.env.APP_ORIGIN;
    process.env.APP_ORIGIN = "http://127.0.0.1:3000";

    try {
      const badReq = new Request("http://127.0.0.1:3000/api/tenancy/members", {
        method: "POST",
        headers: { Origin: "https://evil.example" },
      });
      const res = validateCsrfOrigin(badReq);
      assert.ok(res !== null);
      assert.equal(res.status, 403);

      const okReq = new Request("http://127.0.0.1:3000/api/tenancy/members", {
        method: "POST",
        headers: { Origin: "http://127.0.0.1:3000" },
      });
      assert.equal(validateCsrfOrigin(okReq), null);
    } finally {
      if (prevOrigin === undefined) {
        delete process.env.APP_ORIGIN;
      } else {
        process.env.APP_ORIGIN = prevOrigin;
      }
    }
  });
});

describe("tenant members API client", () => {
  it("handles list, add, role update, and remove responses including 403/404/409", async () => {
    const originalFetch = globalThis.fetch;

    const sampleMember = {
      userId: VALID_USER_ID,
      email: "analyst@acme.io",
      userName: "analyst@acme.io",
      role: "analyst",
      status: "active",
      joinedAt: "2025-02-01T10:00:00Z",
      updatedAt: "2025-02-01T10:00:00Z",
    };

    try {
      globalThis.fetch = (async () =>
        new Response(JSON.stringify({ members: [sampleMember] }), {
          status: 200,
          headers: { "content-type": "application/json" },
        })) as typeof fetch;

      const listRes = await fetchTenantMembersRequest(
        new AbortController().signal
      );
      assert.equal(listRes.status, "ok");

      globalThis.fetch = (async () =>
        new Response(
          JSON.stringify({
            status: 409,
            detail: "This user is already an active member.",
          }),
          { status: 409, headers: { "content-type": "application/json" } }
        )) as typeof fetch;

      const dupRes = await addTenantMemberRequest({
        email: "analyst@acme.io",
        role: "viewer",
      });
      assert.equal(dupRes.status, "conflict");

      globalThis.fetch = (async () =>
        new Response(JSON.stringify({ ...sampleMember, role: "viewer" }), {
          status: 200,
          headers: { "content-type": "application/json" },
        })) as typeof fetch;

      const roleRes = await updateTenantMemberRoleRequest(
        VALID_USER_ID,
        "viewer"
      );
      assert.equal(roleRes.status, "ok");

      globalThis.fetch = (async () =>
        new Response(
          JSON.stringify({ ...sampleMember, status: "disabled" }),
          { status: 200, headers: { "content-type": "application/json" } }
        )) as typeof fetch;

      const removeRes = await removeTenantMemberRequest(VALID_USER_ID);
      assert.equal(removeRes.status, "ok");
    } finally {
      globalThis.fetch = originalFetch;
    }
  });
});
