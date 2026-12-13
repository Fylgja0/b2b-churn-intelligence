import { NextResponse } from "next/server";
import {
  bffErrorResponse,
  bffJsonResponse,
  handleBffError,
  parseBffJsonBody,
  requireBffSessionAndTenant,
  requireValidCsrf,
} from "@/lib/api/bff-route-helpers";
import { generateTopKRecommendations } from "@/lib/interventions/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import { generateTopKRecommendationsRequestSchema } from "@/lib/validation/intervention-schemas";
import { predictionRunIdSchema } from "@/lib/validation/prediction-run-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { GenerateTopKRecommendationsResponseDto } from "@/types/intervention";

export async function POST(
  request: Request,
  context: { params: Promise<{ id: string }> }
): Promise<
  NextResponse<GenerateTopKRecommendationsResponseDto | ApiErrorResponse>
> {
  try {
    const csrfError = requireValidCsrf(request);
    if (csrfError) {
      return csrfError;
    }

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

    const body = await parseBffJsonBody(request);
    if (!body.ok) {
      return body.response;
    }

    const parsedBody = generateTopKRecommendationsRequestSchema.safeParse(
      body.data
    );
    if (!parsedBody.success) {
      return bffErrorResponse(
        400,
        "Doğrulama hatası.",
        "Kapasite yüzdesi geçersiz.",
        formatZodFieldErrors(parsedBody.error)
      );
    }

    const result = await generateTopKRecommendations(
      auth.accessToken,
      auth.tenantId,
      parsedRunId.data,
      parsedBody.data.capacityPct
    );

    return bffJsonResponse(result.data, result.status);
  } catch (error) {
    return handleBffError(error);
  }
}
