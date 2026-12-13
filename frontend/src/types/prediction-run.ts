export interface PredictionRunModelVersionSummaryDto {
  version: string;
  modelName: string;
  configurationKey: string;
  targetName: string;
  calibrationMethod: string;
  scenario: string;
  validationStatus: string;
  isActive: boolean;
}

export interface PredictionRunDto {
  id: string;
  tenantId: string;
  modelVersionId: string;
  modelVersion: PredictionRunModelVersionSummaryDto;
  runType: string;
  observationDate: string;
  status: string;
  totalScored: number;
  errorMessage: string | null;
  startedAt: string | null;
  completedAt: string | null;
  createdAt: string;
}

export interface PagedPredictionRunsResponse {
  items: PredictionRunDto[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export interface HistoricalCohortSummaryDto {
  modelVersion: string;
  artifactSha256: string;
  observationDate: string;
  datasetCutoffDate: string;
  totalSubscriptions: number;
  eligibleSubscriptions: number;
  excludedStartedAfterObservationDate: number;
  excludedEndedOnOrBeforeObservationDate: number;
  preparedRecordCount: number;
  validationStatus: string;
  runType: string;
  isDemo: boolean;
}

export interface ListPredictionRunsParams {
  page?: number;
  pageSize?: number;
  status?: string;
  runType?: string;
  modelVersionId?: string;
}

export interface ChurnPredictionAccountSummaryDto {
  id: string;
  externalAccountId: string;
  accountName: string | null;
  segment: string;
  region: string | null;
}

export interface ChurnPredictionSubscriptionSummaryDto {
  id: string;
  externalSubscriptionId: string;
  planName: string;
  status: string;
  mrrAmount: number;
  seats: number | null;
  subscriptionStartDate: string;
  subscriptionEndDate: string | null;
  account: ChurnPredictionAccountSummaryDto;
}

export interface ChurnPredictionDto {
  id: string;
  tenantId: string;
  predictionRunId: string;
  subscriptionId: string;
  churnProbability: number;
  rankPosition: number;
  scoredAt: string;
  createdAt: string;
  subscription: ChurnPredictionSubscriptionSummaryDto;
}

export interface PagedChurnPredictionsResponse {
  items: ChurnPredictionDto[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export type ChurnPredictionSortField =
  | "rank"
  | "churnProbability"
  | "mrr"
  | "scoredAt";

export type ChurnPredictionSortDirection = "asc" | "desc";

export interface ListChurnPredictionsParams {
  page?: number;
  pageSize?: number;
  search?: string;
  minProbability?: number;
  maxProbability?: number;
  sortBy?: ChurnPredictionSortField;
  sortDirection?: ChurnPredictionSortDirection;
}
