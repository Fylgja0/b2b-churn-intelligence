import { NextResponse } from "next/server";
import {
  bffErrorResponse,
  bffJsonResponse,
  handleBffError,
  requireBffSessionAndTenant,
} from "@/lib/api/bff-route-helpers";
import { getChurnPredictionById } from "@/lib/interventions/service";
import { predictionIdSchema } from "@/lib/validation/intervention-schemas";
import { predictionRunIdSchema } from "@/lib/validation/prediction-run-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { ChurnPredictionDto } from "@/types/prediction-run";

export async function GET(
  _request: Request,
  context: { params: Promise<{ id: string; predictionId: string }> }
): Promise<NextResponse<ChurnPredictionDto | ApiErrorResponse>> {
  try {
    const auth = await requireBffSessionAndTenant();
    if (!auth.ok) {
      return auth.response;
    }

    const { id, predictionId } = await context.params;
    const parsedRunId = predictionRunIdSchema.safeParse(id);
    if (!parsedRunId.success) {
      return bffErrorResponse(
        400,
        "Geçersiz çalıştırma kimliği.",
        "Tahmin çalıştırması kimliği geçerli bir UUID olmalıdır."
      );
    }

    const parsedPredictionId = predictionIdSchema.safeParse(predictionId);
    if (!parsedPredictionId.success) {
      return bffErrorResponse(
        400,
        "Geçersiz tahmin kimliği.",
        "Tahmin kimliği geçerli bir UUID olmalıdır."
      );
    }

    const prediction = await getChurnPredictionById(
      auth.accessToken,
      auth.tenantId,
      parsedRunId.data,
      parsedPredictionId.data
    );

    return bffJsonResponse(prediction, 200);
  } catch (error) {
    return handleBffError(error);
  }
}
