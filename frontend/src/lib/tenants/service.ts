import "server-only";

import {
  BACKEND_API_PATHS,
  backendFetchJson,
} from "@/lib/api/backend-client";
import { BackendUnavailableError } from "@/lib/api/backend-errors";
import {
  createTenantResponseSchema,
  tenantContextResponseSchema,
  tenantSummaryListResponseSchema,
  type CreateTenantInput,
} from "@/lib/validation/tenant-schemas";
import type {
  CreateTenantResponse,
  TenantContextResponse,
  TenantSummaryResponse,
} from "@/types/tenant";

export async function listUserTenants(
  accessToken: string
): Promise<TenantSummaryResponse[]> {
  const result = await backendFetchJson(BACKEND_API_PATHS.tenants, {
    method: "GET",
    accessToken,
  });

  const parsed = tenantSummaryListResponseSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli çalışma alanı listesi alınamadı."
    );
  }

  return parsed.data;
}

export async function createTenant(
  accessToken: string,
  input: CreateTenantInput
): Promise<CreateTenantResponse> {
  const result = await backendFetchJson(BACKEND_API_PATHS.tenants, {
    method: "POST",
    accessToken,
    body: {
      name: input.name,
      slug: input.slug,
    },
  });

  const parsed = createTenantResponseSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli çalışma alanı oluşturma yanıtı alınamadı."
    );
  }

  return parsed.data;
}

export async function verifyTenantContext(
  accessToken: string,
  tenantId: string
): Promise<TenantContextResponse> {
  const result = await backendFetchJson(BACKEND_API_PATHS.tenancyContext, {
    method: "GET",
    accessToken,
    tenantId,
  });

  const parsed = tenantContextResponseSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli çalışma alanı bağlamı alınamadı."
    );
  }

  if (parsed.data.tenantId.toLowerCase() !== tenantId.toLowerCase()) {
    throw new BackendUnavailableError(
      "Uygulama servisinden dönen çalışma alanı kimliği doğrulanan kayıtla eşleşmiyor."
    );
  }

  return parsed.data;
}
