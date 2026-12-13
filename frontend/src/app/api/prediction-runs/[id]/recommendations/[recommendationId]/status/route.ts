import { NextResponse } from "next/server";
import {
  bffErrorResponse,
  bffJsonResponse,
  handleBffError,
  parseBffJsonBody,
  requireBffSessionAndTenant,
  requireValidCsrf,
} from "@/lib/api/bff-route-helpers";
import { updateRecommendationStatus } from "@/lib/interventions/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import {
  recommendationIdSchema,
  updateRecommendationStatusRequestSchema,
} from "@/lib/validation/intervention-schemas";
import { predictionRunIdSchema } from "@/lib/validation/prediction-run-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { InterventionRecommendationDto } from "@/types/intervention";

export async function PATCH(
  request: Request,
  context: { params: Promise<{ id: string; recommendationId: string }> }
): Promise<NextResponse<InterventionRecommendationDto | ApiErrorResponse>> {
  try {
    const csrfError = requireValidCsrf(request);
    if (csrfError) {
      return csrfError;
    }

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

    const body = await parseBffJsonBody(request);
    if (!body.ok) {
      return body.response;
    }

    const parsedBody = updateRecommendationStatusRequestSchema.safeParse(
      body.data
    );
    if (!parsedBody.success) {
      return bffErrorResponse(
        400,
        "Doğrulama hatası.",
        "Müdahale durumu güncelleme bilgileri geçersiz.",
        formatZodFieldErrors(parsedBody.error)
      );
    }

    const updated = await updateRecommendationStatus(
      auth.accessToken,
      auth.tenantId,
      parsedRunId.data,
      parsedRecId.data,
      parsedBody.data.status,
      parsedBody.data.notes
    );

    return bffJsonResponse(updated, 200);
  } catch (error) {
    return handleBffError(error);
  }
}
