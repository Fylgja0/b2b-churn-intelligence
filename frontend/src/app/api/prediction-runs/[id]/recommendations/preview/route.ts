import { NextResponse } from "next/server";
import {
  backendFetchJson,
  buildPredictionRunRecommendationsPreviewPath,
} from "@/lib/api/backend-client";
import { BackendUnavailableError } from "@/lib/api/backend-errors";
import {
  bffErrorResponse,
  bffJsonResponse,
  handleBffError,
  requireBffSessionAndTenant,
} from "@/lib/api/bff-route-helpers";
import {
  demoRecommendationPreviewSchema,
  SUPPORTED_TOP_K_CAPACITIES,
} from "@/lib/validation/intervention-schemas";
import { predictionRunIdSchema } from "@/lib/validation/prediction-run-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { DemoRecommendationPreviewDto } from "@/types/intervention";

export async function GET(
  request: Request,
  context: { params: Promise<{ id: string }> }
): Promise<NextResponse<DemoRecommendationPreviewDto | ApiErrorResponse>> {
  try {
    const auth = await requireBffSessionAndTenant();
    if (!auth.ok) {
      return auth.response;
    }

    const { id } = await context.params;
    const parsedRunId = predictionRunIdSchema.safeParse(id);
    if (!parsedRunId.success) {
      return bffErrorResponse(
        400,
        "Geçersiz çalıştırma kimliği.",
        "Tahmin çalıştırması kimliği geçerli bir UUID olmalıdır."
      );
    }

    const url = new URL(request.url);
    const rawCapacity = url.searchParams.get("capacityPct") ?? "10";
    const capacityPct = Number(rawCapacity);
    if (
      !Number.isInteger(capacityPct) ||
      !SUPPORTED_TOP_K_CAPACITIES.includes(
        capacityPct as (typeof SUPPORTED_TOP_K_CAPACITIES)[number]
      )
    ) {
      return bffErrorResponse(
        400,
        "Geçersiz kapasite yüzdesi.",
        "Kapasite yüzdesi 5, 10, 15 veya 20 olmalıdır."
      );
    }

    const result = await backendFetchJson<unknown>(
      buildPredictionRunRecommendationsPreviewPath(parsedRunId.data),
      {
        method: "GET",
        accessToken: auth.accessToken,
        tenantId: auth.tenantId,
        query: { capacityPct },
      }
    );

    const parsed = demoRecommendationPreviewSchema.safeParse(result.data);
    if (!parsed.success) {
      throw new BackendUnavailableError(
        "Uygulama servisinden geçerli demo öneri önizlemesi alınamadı."
      );
    }

    return bffJsonResponse(parsed.data, 200);
  } catch (error) {
    return handleBffError(error);
  }
}
