import "server-only";

import type { NextResponse } from "next/server";
import {
  BACKEND_API_PATHS,
  backendFetchMultipart,
} from "@/lib/api/backend-client";
import { BackendUnavailableError } from "@/lib/api/backend-errors";
import {
  handleBffError,
  requireBffSessionAndTenant,
  requireValidCsrf,
} from "@/lib/api/bff-route-helpers";
import {
  handleDataImportBffRequest,
  type DataImportMode,
} from "@/lib/data-imports/bff-handler";
import { tenantDataImportReportSchema } from "@/lib/validation/data-import-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { TenantDataImportReport } from "@/types/data-import";

export type { DataImportMode };

export const DATA_IMPORT_TIMEOUT_MS = 120_000;

export async function forwardTenantDataImport(
  accessToken: string,
  tenantId: string,
  formData: FormData,
  mode: DataImportMode
): Promise<TenantDataImportReport> {
  const path =
    mode === "apply"
      ? BACKEND_API_PATHS.dataImportsApply
      : BACKEND_API_PATHS.dataImportsPreview;

  const result = await backendFetchMultipart(path, {
    formData,
    accessToken,
    tenantId,
    timeoutMs: DATA_IMPORT_TIMEOUT_MS,
  });

  const parsed = tenantDataImportReportSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli veri içe aktarma raporu alınamadı."
    );
  }

  return parsed.data;
}

export function handleDataImportRoute(
  request: Request,
  mode: DataImportMode
): Promise<NextResponse<TenantDataImportReport | ApiErrorResponse>> {
  return handleDataImportBffRequest(request, mode, {
    validateCsrf: requireValidCsrf,
    requireSessionAndTenant: requireBffSessionAndTenant,
    forwardImport: forwardTenantDataImport,
    onError: handleBffError,
  });
}
