export interface DashboardRecentRunDto {
  id: string;
  runType: string;
  observationDate: string;
  status: string;
  totalScored: number;
  modelVersion: string;
  modelName: string;
  createdAt: string;
  completedAt: string | null;
}

export interface DashboardOpenInterventionDto {
  id: string;
  predictionRunId: string;
  accountId: string;
  accountDisplayName: string;
  segment: string;
  recommendationType: string;
  ruleCode: string;
  priorityRank: number;
  status: string;
  recommendedAt: string;
}

export interface DashboardSummaryDto {
  tenantId: string;
  totalAccounts: number;
  activeSubscriptions: number;
  totalPredictionRuns: number;
  completedPredictionRuns: number;
  openInterventions: number;
  recentPredictionRuns: DashboardRecentRunDto[];
  recentOpenInterventions: DashboardOpenInterventionDto[];
}
