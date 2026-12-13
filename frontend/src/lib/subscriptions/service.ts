import "server-only";

import {
  BACKEND_API_PATHS,
  backendFetchJson,
  buildSubscriptionDetailPath,
} from "@/lib/api/backend-client";
import { BackendUnavailableError } from "@/lib/api/backend-errors";
import {
  pagedSubscriptionsResponseSchema,
  subscriptionDtoSchema,
} from "@/lib/validation/subscription-schemas";
import type {
  CreateSubscriptionPayload,
  ListSubscriptionsParams,
  PagedSubscriptionsResponse,
  SubscriptionDto,
  UpdateSubscriptionPayload,
} from "@/types/subscription";

export async function listSubscriptions(
  accessToken: string,
  tenantId: string,
  params: ListSubscriptionsParams = {}
): Promise<PagedSubscriptionsResponse> {
  const result = await backendFetchJson(BACKEND_API_PATHS.subscriptions, {
    method: "GET",
    accessToken,
    tenantId,
    query: {
      page: params.page,
      pageSize: params.pageSize,
      accountId: params.accountId,
      status: params.status,
    },
  });

  const parsed = pagedSubscriptionsResponseSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli abonelik listesi alınamadı."
    );
  }

  return parsed.data;
}

export async function getSubscriptionById(
  accessToken: string,
  tenantId: string,
  subscriptionId: string
): Promise<SubscriptionDto> {
  const result = await backendFetchJson(
    buildSubscriptionDetailPath(subscriptionId),
    {
      method: "GET",
      accessToken,
      tenantId,
    }
  );

  const parsed = subscriptionDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli abonelik bilgisi alınamadı."
    );
  }

  return parsed.data;
}

export async function createSubscription(
  accessToken: string,
  tenantId: string,
  payload: CreateSubscriptionPayload
): Promise<SubscriptionDto> {
  const result = await backendFetchJson(BACKEND_API_PATHS.subscriptions, {
    method: "POST",
    accessToken,
    tenantId,
    body: {
      accountId: payload.accountId,
      externalSubscriptionId: payload.externalSubscriptionId,
      planName: payload.planName,
      status: payload.status,
      mrrAmount: payload.mrrAmount,
      seats: payload.seats,
      subscriptionStartDate: payload.subscriptionStartDate,
      subscriptionEndDate: payload.subscriptionEndDate,
      metadata: payload.metadata,
    },
  });

  const parsed = subscriptionDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli abonelik oluşturma yanıtı alınamadı."
    );
  }

  return parsed.data;
}

export async function updateSubscription(
  accessToken: string,
  tenantId: string,
  subscriptionId: string,
  payload: UpdateSubscriptionPayload
): Promise<SubscriptionDto> {
  const result = await backendFetchJson(
    buildSubscriptionDetailPath(subscriptionId),
    {
      method: "PUT",
      accessToken,
      tenantId,
      body: {
        externalSubscriptionId: payload.externalSubscriptionId,
        planName: payload.planName,
        status: payload.status,
        mrrAmount: payload.mrrAmount,
        seats: payload.seats,
        subscriptionStartDate: payload.subscriptionStartDate,
        subscriptionEndDate: payload.subscriptionEndDate,
        metadata: payload.metadata,
      },
    }
  );

  const parsed = subscriptionDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli abonelik güncelleme yanıtı alınamadı."
    );
  }

  return parsed.data;
}

export async function deleteSubscription(
  accessToken: string,
  tenantId: string,
  subscriptionId: string
): Promise<void> {
  const result = await backendFetchJson(
    buildSubscriptionDetailPath(subscriptionId),
    {
      method: "DELETE",
      accessToken,
      tenantId,
    }
  );

  if (result.status !== 204) {
    throw new BackendUnavailableError(
      "Uygulama servisinden beklenen silme yanıtı alınamadı."
    );
  }
}
