import test from "node:test";
import assert from "node:assert/strict";
import { extractIncomingClientIp } from "@/lib/api/client-ip";
import {
  authConfigResponseSchema,
  forgotPasswordSchema,
  resetPasswordFormSchema,
} from "@/lib/validation/auth-schemas";
import { demoRecommendationPreviewSchema } from "@/lib/validation/intervention-schemas";

test("extractIncomingClientIp ignores spoofed X-Forwarded-For and only accepts trusted platform headers", () => {
  const spoofedOnly = new Request("https://app.example.com/api/auth/login", {
    headers: {
      "x-forwarded-for": "198.51.100.1, 203.0.113.5",
    },
  });
  assert.equal(extractIncomingClientIp(spoofedOnly), undefined);

  const vercelHeader = new Request("https://app.example.com/api/auth/login", {
    headers: {
      "x-forwarded-for": "198.51.100.1",
      "x-vercel-forwarded-for": "203.0.113.42",
      "x-real-ip": "203.0.113.99",
    },
  });
  assert.equal(extractIncomingClientIp(vercelHeader), "203.0.113.42");

  const realIpHeader = new Request("https://app.example.com/api/auth/login", {
    headers: {
      "x-forwarded-for": "198.51.100.1",
      "x-real-ip": "203.0.113.77",
    },
  });
  assert.equal(extractIncomingClientIp(realIpHeader), "203.0.113.77");
});

test("authConfigResponseSchema validates boolean flags", () => {
  const valid = authConfigResponseSchema.safeParse({
    publicRegistrationEnabled: true,
    passwordResetEnabled: false,
  });
  assert.equal(valid.success, true);

  const invalid = authConfigResponseSchema.safeParse({
    publicRegistrationEnabled: "true",
    passwordResetEnabled: false,
  });
  assert.equal(invalid.success, false);
});

test("forgotPasswordSchema requires valid email", () => {
  assert.equal(
    forgotPasswordSchema.safeParse({ email: "user@example.com" }).success,
    true
  );
  assert.equal(
    forgotPasswordSchema.safeParse({ email: "not-an-email" }).success,
    false
  );
});

test("resetPasswordFormSchema enforces 12-char password and confirmation match", () => {
  const valid = resetPasswordFormSchema.safeParse({
    email: "user@example.com",
    token: "encoded-token",
    newPassword: "StrongPassword123!",
    confirmPassword: "StrongPassword123!",
  });
  assert.equal(valid.success, true);

  const mismatch = resetPasswordFormSchema.safeParse({
    email: "user@example.com",
    token: "encoded-token",
    newPassword: "StrongPassword123!",
    confirmPassword: "DifferentPassword123!",
  });
  assert.equal(mismatch.success, false);

  const shortPassword = resetPasswordFormSchema.safeParse({
    email: "user@example.com",
    token: "encoded-token",
    newPassword: "short",
    confirmPassword: "short",
  });
  assert.equal(shortPassword.success, false);
});

test("demoRecommendationPreviewSchema enforces read-only historical_demo contract", () => {
  const validPayload = {
    predictionRunId: "0194b1d4-1111-7000-8000-000000000001",
    isPreviewOnly: true,
    isDemo: true,
    runType: "historical_demo",
    modelVersion: "1.0.0-prototype",
    observationDate: "2024-12-31",
    datasetCutoffDate: "2025-12-31",
    validationStatus: "prototype_historical_demo_candidate",
    policyName: "top_k",
    policyVersion: "1.0",
    ruleCode: "TOP_K_10_PERCENT",
    capacityPct: 10,
    totalScored: 1242,
    selectedCount: 124,
    cutoffProbability: 0.412345,
    recommendationType: "retention_review",
    items: [
      {
        priorityRank: 1,
        churnPredictionId: "0194b1d4-2222-7000-8000-000000000002",
        subscriptionId: "0194b1d4-3333-7000-8000-000000000003",
        externalSubscriptionId: "S000001",
        accountId: "0194b1d4-4444-7000-8000-000000000004",
        externalAccountId: "A000001",
        accountName: null,
        accountSegment: "mid_market",
        accountRegion: "eu",
        planName: "Pro",
        mrrAmount: 299,
        seats: 10,
        churnProbability: 0.876543,
        recommendationType: "retention_review",
        ruleCode: "TOP_K_10_PERCENT",
        isReadOnlyPreview: true,
      },
    ],
  };

  assert.equal(demoRecommendationPreviewSchema.safeParse(validPayload).success, true);

  assert.equal(
    demoRecommendationPreviewSchema.safeParse({
      ...validPayload,
      runType: "historical_simulation",
    }).success,
    false
  );

  assert.equal(
    demoRecommendationPreviewSchema.safeParse({
      ...validPayload,
      capacityPct: 12,
    }).success,
    false
  );
});
