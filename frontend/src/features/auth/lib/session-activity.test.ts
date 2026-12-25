import test from "node:test";
import assert from "node:assert/strict";
import {
  ACCESS_TOKEN_REFRESH_LEAD_MS,
  ACTIVITY_SYNC_THROTTLE_MS,
  evaluateSessionAction,
  SESSION_ABSOLUTE_LIMIT_MS,
  SESSION_IDLE_TIMEOUT_MS,
  type SessionTimerState,
} from "@/features/auth/lib/session-activity";

test("evaluateSessionAction never triggers heartbeat or refresh when user is idle", () => {
  const start = 1_700_000_000_000;
  const state: SessionTimerState = {
    lastActivityAtMs: start,
    lastServerSyncAtMs: start,
    accessTokenExpiresAtMs: start + 15 * 60 * 1000,
    absoluteExpiresAtMs: start + SESSION_ABSOLUTE_LIMIT_MS,
    hasUnsyncedActivity: false,
  };

  // Even 14 minutes later (past refresh lead time), idle user produces NO network call
  const actionAt14Min = evaluateSessionAction(state, start + 14 * 60 * 1000);
  assert.deepEqual(actionAt14Min, { type: "none" });

  // At 1h 59m 59s idle -> still none
  const actionBeforeIdle = evaluateSessionAction(
    state,
    start + SESSION_IDLE_TIMEOUT_MS - 1_000
  );
  assert.deepEqual(actionBeforeIdle, { type: "none" });

  // At exact 2h 00m 00s idle -> triggers idle_timeout logout
  const actionAtIdle = evaluateSessionAction(
    state,
    start + SESSION_IDLE_TIMEOUT_MS
  );
  assert.deepEqual(actionAtIdle, { type: "logout", reason: "idle_timeout" });
});

test("evaluateSessionAction triggers throttled activity sync and proactive refresh only when user is active", () => {
  const start = 1_700_000_000_000;
  const state: SessionTimerState = {
    lastActivityAtMs: start + 60_000,
    lastServerSyncAtMs: start,
    accessTokenExpiresAtMs: start + 15 * 60 * 1000,
    absoluteExpiresAtMs: start + SESSION_ABSOLUTE_LIMIT_MS,
    hasUnsyncedActivity: true,
  };

  // Within throttle window (1 min < 2 min) -> none
  assert.deepEqual(evaluateSessionAction(state, start + 60_000), {
    type: "none",
  });

  // At throttle boundary (2 min) -> sync-activity
  assert.deepEqual(
    evaluateSessionAction(state, start + ACTIVITY_SYNC_THROTTLE_MS),
    { type: "sync-activity" }
  );

  // Within 2 min of 15-min access token expiry -> refresh
  assert.deepEqual(
    evaluateSessionAction(
      state,
      start + 15 * 60 * 1000 - ACCESS_TOKEN_REFRESH_LEAD_MS
    ),
    { type: "refresh" }
  );
});

test("evaluateSessionAction enforces 12-hour absolute limit even when user was just active", () => {
  const start = 1_700_000_000_000;
  const absoluteEnd = start + SESSION_ABSOLUTE_LIMIT_MS;
  const state: SessionTimerState = {
    lastActivityAtMs: absoluteEnd - 1_000,
    lastServerSyncAtMs: absoluteEnd - 1_000,
    accessTokenExpiresAtMs: absoluteEnd + 10 * 60 * 1000,
    absoluteExpiresAtMs: absoluteEnd,
    hasUnsyncedActivity: true,
  };

  assert.deepEqual(evaluateSessionAction(state, absoluteEnd), {
    type: "logout",
    reason: "absolute_timeout",
  });
});

test("sessionResponseSchema strips or rejects token leakage and never requires access/refresh tokens", async () => {
  const { sessionResponseSchema } = await import(
    "@/lib/validation/auth-schemas"
  );

  const parsed = sessionResponseSchema.parse({
    user: {
      id: "11111111-1111-4111-8111-111111111111",
      email: "user@acme.io",
      userName: "user@acme.io",
      createdAt: "2026-12-25T10:00:00Z",
    },
    session: {
      accessTokenExpiresAt: "2026-12-25T10:15:00Z",
      idleExpiresAt: "2026-12-25T12:00:00Z",
      absoluteExpiresAt: "2026-12-25T22:00:00Z",
    },
    accessToken: "should-be-stripped",
    refreshToken: "should-be-stripped",
  });

  assert.equal("accessToken" in parsed, false);
  assert.equal("refreshToken" in parsed, false);
  assert.equal(parsed.session?.absoluteExpiresAt, "2026-12-25T22:00:00Z");
});

test("CSRF Origin validation returns 403 on mismatched or missing Origin for /api/auth/refresh, /api/auth/activity, /api/auth/logout", async () => {
  const prevOrigin = process.env.APP_ORIGIN;
  process.env.APP_ORIGIN = "https://app.churn-intelligence.test";

  try {
    const { validateCsrfOrigin } = await import("@/lib/auth/csrf");
    const paths = [
      "https://app.churn-intelligence.test/api/auth/refresh",
      "https://app.churn-intelligence.test/api/auth/activity",
      "https://app.churn-intelligence.test/api/auth/logout",
    ];

    for (const url of paths) {
      const badOriginReq = new Request(url, {
        method: "POST",
        headers: { Origin: "https://evil.example.com" },
      });
      const badOriginRes = validateCsrfOrigin(badOriginReq);
      assert.ok(badOriginRes);
      assert.equal(badOriginRes.status, 403);

      const missingOriginReq = new Request(url, { method: "POST" });
      const missingOriginRes = validateCsrfOrigin(missingOriginReq);
      assert.ok(missingOriginRes);
      assert.equal(missingOriginRes.status, 403);

      const validOriginReq = new Request(url, {
        method: "POST",
        headers: { Origin: "https://app.churn-intelligence.test" },
      });
      assert.equal(validateCsrfOrigin(validOriginReq), null);
    }
  } finally {
    if (prevOrigin === undefined) {
      delete process.env.APP_ORIGIN;
    } else {
      process.env.APP_ORIGIN = prevOrigin;
    }
  }
});

test("cookie option builders enforce HttpOnly, SameSite=Lax, Path=/, and Secure in production for all auth cookies", async () => {
  const {
    ACCESS_TOKEN_COOKIE_NAME,
    REFRESH_TOKEN_COOKIE_NAME,
    REFRESH_IDEMPOTENCY_KEY_COOKIE_NAME,
    getAccessTokenCookieOptions,
    getRefreshTokenCookieOptions,
    getRefreshIdempotencyKeyCookieOptions,
    getClearedCookieOptions,
  } = await import("@/lib/auth/cookie-options");

  assert.equal(ACCESS_TOKEN_COOKIE_NAME, "ci_access_token");
  assert.equal(REFRESH_TOKEN_COOKIE_NAME, "ci_refresh_token");
  assert.equal(
    REFRESH_IDEMPOTENCY_KEY_COOKIE_NAME,
    "ci_refresh_idempotency_key"
  );

  const absoluteExpiry = new Date(Date.now() + 12 * 60 * 60 * 1000);
  const prodAccessOpts = getAccessTokenCookieOptions(absoluteExpiry, true);
  const prodRefreshOpts = getRefreshTokenCookieOptions(absoluteExpiry, true);
  const prodIdempotencyOpts = getRefreshIdempotencyKeyCookieOptions(
    absoluteExpiry,
    true
  );
  const prodClearedOpts = getClearedCookieOptions(true);

  for (const opts of [
    prodAccessOpts,
    prodRefreshOpts,
    prodIdempotencyOpts,
    prodClearedOpts,
  ]) {
    assert.equal(opts.httpOnly, true);
    assert.equal(opts.sameSite, "lax");
    assert.equal(opts.path, "/");
    assert.equal(opts.secure, true);
  }
  assert.equal(prodIdempotencyOpts.expires.getTime(), absoluteExpiry.getTime());
  assert.equal(prodClearedOpts.maxAge, 0);

  const devIdempotencyOpts = getRefreshIdempotencyKeyCookieOptions(
    absoluteExpiry,
    false
  );
  assert.equal(devIdempotencyOpts.secure, false);
});
