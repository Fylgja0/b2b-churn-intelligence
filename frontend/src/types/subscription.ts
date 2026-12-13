export type SubscriptionStatus = "active" | "cancelled" | "paused" | "trial";

export interface SubscriptionDto {
  id: string;
  tenantId: string;
  accountId: string;
  externalSubscriptionId: string;
  planName: string;
  status: SubscriptionStatus;
  mrrAmount: number;
  seats: number | null;
  subscriptionStartDate: string;
  subscriptionEndDate: string | null;
  metadata: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface PagedSubscriptionsResponse {
  items: SubscriptionDto[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export interface ListSubscriptionsParams {
  page?: number;
  pageSize?: number;
  accountId?: string;
  status?: SubscriptionStatus;
}

export interface CreateSubscriptionPayload {
  accountId: string;
  externalSubscriptionId: string;
  planName: string;
  status: SubscriptionStatus;
  mrrAmount: number;
  seats: number | null;
  subscriptionStartDate: string;
  subscriptionEndDate: string | null;
  metadata: string | null;
}

export interface UpdateSubscriptionPayload {
  externalSubscriptionId: string;
  planName: string;
  status: SubscriptionStatus;
  mrrAmount: number;
  seats: number | null;
  subscriptionStartDate: string;
  subscriptionEndDate: string | null;
  metadata: string | null;
}
