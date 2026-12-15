import "server-only";

import {
  BACKEND_API_PATHS,
  backendFetchJson,
  buildModelVersionDetailPath,
} from "@/lib/api/backend-client";
import { BackendUnavailableError } from "@/lib/api/backend-errors";
import {
  modelVersionDtoSchema,
  pagedModelVersionsResponseSchema,
} from "@/lib/validation/model-version-schemas";
import type {
  ListModelVersionsParams,
  ModelVersionDto,
  PagedModelVersionsResponse,
} from "@/types/model-version";

export async function listModelVersions(
  accessToken: string,
  tenantId: string,
  params: ListModelVersionsParams = {}
): Promise<PagedModelVersionsResponse> {
  const result = await backendFetchJson(BACKEND_API_PATHS.modelVersions, {
    method: "GET",
    accessToken,
    tenantId,
    query: {
      page: params.page,
      pageSize: params.pageSize,
      modelName: params.modelName,
      configurationKey: params.configurationKey,
      isActive:
        typeof params.isActive === "boolean"
          ? String(params.isActive)
          : undefined,
    },
  });

  const parsed = pagedModelVersionsResponseSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli model sürümü listesi alınamadı."
    );
  }

  return parsed.data;
}

export async function getModelVersionById(
  accessToken: string,
  tenantId: string,
  id: string
): Promise<ModelVersionDto> {
  const result = await backendFetchJson(buildModelVersionDetailPath(id), {
    method: "GET",
    accessToken,
    tenantId,
  });

  const parsed = modelVersionDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli model sürümü detayı alınamadı."
    );
  }

  return parsed.data;
}
