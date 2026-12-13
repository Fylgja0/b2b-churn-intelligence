import { NextResponse, type NextRequest } from "next/server";
import {
  bffErrorResponse,
  bffJsonResponse,
  handleBffError,
  requireBffSessionAndTenant,
} from "@/lib/api/bff-route-helpers";
import { listRecommendationsByRun } from "@/lib/interventions/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import { listInterventionRecommendationsQuerySchema } from "@/lib/validation/intervention-schemas";
import { predictionRunIdSchema } from "@/lib/validation/prediction-run-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { PagedInterventionRecommendationsResponse } from "@/types/intervention";

export async function GET(
  request: NextRequest,
  context: { params: Promise<{ id: string }> }
): Promise<
  NextResponse<PagedInterventionRecommendationsResponse | ApiErrorResponse>
> {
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

    const searchParams = request.nextUrl.searchParams;
    const parsedQuery = listInterventionRecommendationsQuerySchema.safeParse({
      page: searchParams.get("page"),
      pageSize: searchParams.get("pageSize"),
      status: searchParams.get("status"),
    });

    if (!parsedQuery.success) {
      return bffErrorResponse(
        400,
        "Doğrulama hatası.",
        "Müdahale önerisi sorgu parametreleri geçersiz.",
        formatZodFieldErrors(parsedQuery.error)
      );
    }

    const recommendations = await listRecommendationsByRun(
      auth.accessToken,
      auth.tenantId,
      parsedRunId.data,
      parsedQuery.data
    );

    return bffJsonResponse(recommendations, 200);
  } catch (error) {
    return handleBffError(error);
  }
}
