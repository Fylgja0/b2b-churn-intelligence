export type InterventionRecommendationStatus =
  | "pending"
  | "in_progress"
  | "completed"
  | "dismissed";

export type TopKCapacityPct = 5 | 10 | 15 | 20;

export type InterventionEventType =
  | "created"
  | "assigned"
  | "status_changed"
  | "contacted"
  | "offer_sent"
  | "dismissed"
  | "completed"
  | "outcome_recorded";

export type InterventionUserEventType = "contacted" | "offer_sent";

export type InterventionEventChannel =
  | "email"
  | "call"
  | "meeting"
  | "in_app"
  | "system";

export type InterventionUserEventChannel =
  | "email"
  | "call"
  | "meeting"
  | "in_app";

export interface InterventionRecommendationAccountSummaryDto {
  id: string;
  externalAccountId: string;
  accountName: string | null;
  segment: string;
  region: string | null;
}

export interface InterventionRecommendationSubscriptionSummaryDto {
  id: string;
  externalSubscriptionId: string;
  planName: string;
  status: string;
  mrrAmount: number;
  seats: number | null;
  subscriptionStartDate: string;
  subscriptionEndDate: string | null;
  account: InterventionRecommendationAccountSummaryDto;
}

export interface InterventionRecommendationPredictionSummaryDto {
  id: string;
  predictionRunId: string;
  churnProbability: number;
  rankPosition: number;
  subscription: InterventionRecommendationSubscriptionSummaryDto;
}

export interface InterventionRecommendationDto {
  id: string;
  tenantId: string;
  churnPredictionId: string;
  assignedToUserId: string | null;
  recommendationType: string;
  ruleCode: string;
  priorityRank: number;
  topKCutoffPct: number | null;
  status: string;
  ruleContext: string | null;
  recommendedAt: string;
  updatedAt: string;
  prediction: InterventionRecommendationPredictionSummaryDto;
  matchedRuleCode?: string;
  priorityLevel?: string;
  recommendationTitle?: string;
  recommendationReason?: string;
  suggestedAction?: string;
}

export interface PagedInterventionRecommendationsResponse {
  items: InterventionRecommendationDto[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export interface ListInterventionRecommendationsParams {
  page?: number;
  pageSize?: number;
  status?: InterventionRecommendationStatus;
}

export interface GenerateTopKRecommendationsResponseDto {
  predictionRunId: string;
  capacityPct: number;
  ruleCode: string;
  totalScored: number;
  selectedCount: number;
  createdCount: number;
  alreadyGenerated: boolean;
  cutoffProbability: number;
}

export interface InterventionEventDto {
  id: string;
  tenantId: string;
  recommendationId: string | null;
  actorUserId: string | null;
  eventType: string;
  channel: string | null;
  notes: string | null;
  eventPayload: string | null;
  occurredAt: string;
  createdAt: string;
}

export interface PagedInterventionEventsResponse {
  items: InterventionEventDto[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export interface ListInterventionEventsParams {
  page?: number;
  pageSize?: number;
}

export interface CreateInterventionEventInput {
  eventType: InterventionUserEventType;
  channel: InterventionUserEventChannel;
  notes?: string | null;
  eventPayload?: string | null;
}

export interface PredictionOutcomeDto {
  id: string;
  tenantId: string;
  churnPredictionId: string;
  observedChurn: boolean;
  outcomeDate: string | null;
  observedAt: string;
  outcomeSource: string;
  createdAt: string;
}

export interface CreatePredictionOutcomeInput {
  observedChurn: boolean;
  outcomeDate: string | null;
  outcomeSource: string;
}

export interface DemoRecommendationPreviewItemDto {
  priorityRank: number;
  churnPredictionId: string;
  subscriptionId: string;
  externalSubscriptionId: string;
  accountId: string;
  externalAccountId: string;
  accountName: string | null;
  accountSegment: string | null;
  accountRegion: string | null;
  planName: string;
  mrrAmount: number;
  seats: number | null;
  churnProbability: number;
  recommendationType: string;
  ruleCode: string;
  isReadOnlyPreview: boolean;
  matchedRuleCode?: string;
  priorityLevel?: string;
  recommendationTitle?: string;
  recommendationReason?: string;
  suggestedAction?: string;
}

export interface DemoRecommendationPreviewDto {
  predictionRunId: string;
  isPreviewOnly: boolean;
  isDemo: boolean;
  runType: string;
  modelVersion: string;
  observationDate: string;
  datasetCutoffDate: string;
  validationStatus: string;
  policyName: string;
  policyVersion: string;
  ruleCode: string;
  capacityPct: number;
  totalScored: number;
  selectedCount: number;
  cutoffProbability: number;
  recommendationType: string;
  items: DemoRecommendationPreviewItemDto[];
}
