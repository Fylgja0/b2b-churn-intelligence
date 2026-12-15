import "server-only";

import { BACKEND_API_PATHS, backendFetchJson } from "@/lib/api/backend-client";
import { BackendUnavailableError } from "@/lib/api/backend-errors";
import { dashboardSummarySchema } from "@/lib/validation/dashboard-schemas";
import type { DashboardSummaryDto } from "@/types/dashboard";

export async function getDashboardSummary(
  accessToken: string,
  tenantId: string
): Promise<DashboardSummaryDto> {
  const result = await backendFetchJson(BACKEND_API_PATHS.dashboardSummary, {
    method: "GET",
    accessToken,
    tenantId,
  });

  const parsed = dashboardSummarySchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli pano özeti alınamadı."
    );
  }

  return parsed.data;
}
