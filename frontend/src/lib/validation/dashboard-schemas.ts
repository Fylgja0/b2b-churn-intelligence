import { z } from "zod";

export const dashboardRecentRunSchema = z.object({
  id: z.string().uuid(),
  runType: z.string(),
  observationDate: z.string(),
  status: z.string(),
  totalScored: z.number().int().nonnegative(),
  modelVersion: z.string(),
  modelName: z.string(),
  createdAt: z.string(),
  completedAt: z.string().nullable(),
});

export const dashboardOpenInterventionSchema = z.object({
  id: z.string().uuid(),
  predictionRunId: z.string().uuid(),
  accountId: z.string().uuid(),
  accountDisplayName: z.string(),
  segment: z.string(),
  recommendationType: z.string(),
  ruleCode: z.string(),
  priorityRank: z.number().int().positive(),
  status: z.string(),
  recommendedAt: z.string(),
});

export const dashboardSummarySchema = z.object({
  tenantId: z.string().uuid(),
  totalAccounts: z.number().int().nonnegative(),
  activeSubscriptions: z.number().int().nonnegative(),
  totalPredictionRuns: z.number().int().nonnegative(),
  completedPredictionRuns: z.number().int().nonnegative(),
  openInterventions: z.number().int().nonnegative(),
  recentPredictionRuns: z.array(dashboardRecentRunSchema),
  recentOpenInterventions: z.array(dashboardOpenInterventionSchema),
});
