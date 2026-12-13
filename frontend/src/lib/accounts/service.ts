import "server-only";

import {
  BACKEND_API_PATHS,
  backendFetchJson,
  buildAccountDetailPath,
} from "@/lib/api/backend-client";
import { BackendUnavailableError } from "@/lib/api/backend-errors";
import {
  accountDtoSchema,
  pagedAccountsResponseSchema,
} from "@/lib/validation/account-schemas";
import type {
  AccountDto,
  CreateAccountPayload,
  ListAccountsParams,
  PagedAccountsResponse,
  UpdateAccountPayload,
} from "@/types/account";

export async function listAccounts(
  accessToken: string,
  tenantId: string,
  params: ListAccountsParams = {}
): Promise<PagedAccountsResponse> {
  const result = await backendFetchJson(BACKEND_API_PATHS.accounts, {
    method: "GET",
    accessToken,
    tenantId,
    query: {
      page: params.page,
      pageSize: params.pageSize,
      segment: params.segment,
      acquisitionChannel: params.acquisitionChannel,
    },
  });

  const parsed = pagedAccountsResponseSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli hesap listesi alınamadı."
    );
  }

  return parsed.data;
}

export async function getAccountById(
  accessToken: string,
  tenantId: string,
  accountId: string
): Promise<AccountDto> {
  const result = await backendFetchJson(buildAccountDetailPath(accountId), {
    method: "GET",
    accessToken,
    tenantId,
  });

  const parsed = accountDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli hesap bilgisi alınamadı."
    );
  }

  return parsed.data;
}

export async function createAccount(
  accessToken: string,
  tenantId: string,
  payload: CreateAccountPayload
): Promise<AccountDto> {
  const result = await backendFetchJson(BACKEND_API_PATHS.accounts, {
    method: "POST",
    accessToken,
    tenantId,
    body: {
      externalAccountId: payload.externalAccountId,
      accountName: payload.accountName,
      segment: payload.segment,
      acquisitionChannel: payload.acquisitionChannel,
      region: payload.region,
      accountCreatedDate: payload.accountCreatedDate,
      metadata: payload.metadata,
    },
  });

  const parsed = accountDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli hesap oluşturma yanıtı alınamadı."
    );
  }

  return parsed.data;
}

export async function updateAccount(
  accessToken: string,
  tenantId: string,
  accountId: string,
  payload: UpdateAccountPayload
): Promise<AccountDto> {
  const result = await backendFetchJson(buildAccountDetailPath(accountId), {
    method: "PUT",
    accessToken,
    tenantId,
    body: {
      externalAccountId: payload.externalAccountId,
      accountName: payload.accountName,
      segment: payload.segment,
      acquisitionChannel: payload.acquisitionChannel,
      region: payload.region,
      accountCreatedDate: payload.accountCreatedDate,
      metadata: payload.metadata,
    },
  });

  const parsed = accountDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli hesap güncelleme yanıtı alınamadı."
    );
  }

  return parsed.data;
}

export async function deleteAccount(
  accessToken: string,
  tenantId: string,
  accountId: string
): Promise<void> {
  const result = await backendFetchJson(buildAccountDetailPath(accountId), {
    method: "DELETE",
    accessToken,
    tenantId,
  });

  if (result.status !== 204) {
    throw new BackendUnavailableError(
      "Uygulama servisinden beklenen silme yanıtı alınamadı."
    );
  }
}
