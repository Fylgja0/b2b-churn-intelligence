import { NextResponse } from "next/server";
import {
  bffErrorResponse,
  bffJsonResponse,
  handleBffError,
  requireBffSessionAndTenant,
} from "@/lib/api/bff-route-helpers";
import { getRecommendationById } from "@/lib/interventions/service";
import { recommendationIdSchema } from "@/lib/validation/intervention-schemas";
import { predictionRunIdSchema } from "@/lib/validation/prediction-run-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { InterventionRecommendationDto } from "@/types/intervention";

export async function GET(
  _request: Request,
  context: { params: Promise<{ id: string; recommendationId: string }> }
): Promise<NextResponse<InterventionRecommendationDto | ApiErrorResponse>> {
  try {
    const auth = await requireBffSessionAndTenant();
    if (!auth.ok) {
      return auth.response;
    }

    const { id, recommendationId } = await context.params;
    const parsedRunId = predictionRunIdSchema.safeParse(id);
    if (!parsedRunId.success) {
      return bffErrorResponse(
        400,
        "Geçersiz çalıştırma kimliği.",
        "Tahmin çalıştırması kimliği geçerli bir UUID olmalıdır."
      );
    }

    const parsedRecId = recommendationIdSchema.safeParse(recommendationId);
    if (!parsedRecId.success) {
      return bffErrorResponse(
        400,
        "Geçersiz müdahale önerisi kimliği.",
        "Müdahale önerisi kimliği geçerli bir UUID olmalıdır."
      );
    }

    const recommendation = await getRecommendationById(
      auth.accessToken,
      auth.tenantId,
      parsedRunId.data,
      parsedRecId.data
    );

    return bffJsonResponse(recommendation, 200);
  } catch (error) {
    return handleBffError(error);
  }
}
