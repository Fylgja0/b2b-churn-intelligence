import "server-only";

import {
  BACKEND_API_PATHS,
  backendFetchJson,
  buildTenancyMemberPath,
  buildTenancyMemberRolePath,
} from "@/lib/api/backend-client";
import { BackendUnavailableError } from "@/lib/api/backend-errors";
import {
  createTenantResponseSchema,
  tenantContextResponseSchema,
  tenantMemberDtoSchema,
  tenantMembersListResponseSchema,
  tenantSummaryListResponseSchema,
  type CreateTenantInput,
} from "@/lib/validation/tenant-schemas";
import type {
  AddTenantMemberInput,
  AssignableTenantRole,
  CreateTenantResponse,
  TenantContextResponse,
  TenantMemberDto,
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

export async function listTenantMembers(
  accessToken: string,
  tenantId: string
): Promise<TenantMemberDto[]> {
  const result = await backendFetchJson(BACKEND_API_PATHS.tenancyMembers, {
    method: "GET",
    accessToken,
    tenantId,
  });

  const parsed = tenantMembersListResponseSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli üye listesi alınamadı."
    );
  }

  return parsed.data;
}

export async function addTenantMemberByEmail(
  accessToken: string,
  tenantId: string,
  input: AddTenantMemberInput
): Promise<TenantMemberDto> {
  const result = await backendFetchJson(BACKEND_API_PATHS.tenancyMembers, {
    method: "POST",
    accessToken,
    tenantId,
    body: {
      email: input.email,
      role: input.role,
    },
  });

  const parsed = tenantMemberDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden eklenen üye yanıtı doğrulanamadı."
    );
  }

  return parsed.data;
}

export async function updateTenantMemberRole(
  accessToken: string,
  tenantId: string,
  userId: string,
  role: AssignableTenantRole
): Promise<TenantMemberDto> {
  const result = await backendFetchJson(buildTenancyMemberRolePath(userId), {
    method: "PATCH",
    accessToken,
    tenantId,
    body: { role },
  });

  const parsed = tenantMemberDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden güncellenen üye yanıtı doğrulanamadı."
    );
  }

  return parsed.data;
}

export async function removeTenantMember(
  accessToken: string,
  tenantId: string,
  userId: string
): Promise<TenantMemberDto> {
  const result = await backendFetchJson(buildTenancyMemberPath(userId), {
    method: "DELETE",
    accessToken,
    tenantId,
  });

  const parsed = tenantMemberDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden kaldırılan üye yanıtı doğrulanamadı."
    );
  }

  return parsed.data;
}
