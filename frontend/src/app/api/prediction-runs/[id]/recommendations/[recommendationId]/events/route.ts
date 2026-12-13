import { NextResponse, type NextRequest } from "next/server";
import {
  bffErrorResponse,
  bffJsonResponse,
  handleBffError,
  parseBffJsonBody,
  requireBffSessionAndTenant,
  requireValidCsrf,
} from "@/lib/api/bff-route-helpers";
import {
  createInterventionEvent,
  listInterventionEvents,
} from "@/lib/interventions/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import {
  createInterventionEventRequestSchema,
  listInterventionEventsQuerySchema,
  recommendationIdSchema,
} from "@/lib/validation/intervention-schemas";
import { predictionRunIdSchema } from "@/lib/validation/prediction-run-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type {
  InterventionEventDto,
  PagedInterventionEventsResponse,
} from "@/types/intervention";

function parseRouteIds(id: string, recommendationId: string):
  | { ok: true; runId: string; recommendationId: string }
  | { ok: false; response: NextResponse<ApiErrorResponse> } {
  const parsedRunId = predictionRunIdSchema.safeParse(id);
  if (!parsedRunId.success) {
    return {
      ok: false,
      response: bffErrorResponse(
        400,
        "Geçersiz çalıştırma kimliği.",
        "Tahmin çalıştırması kimliği geçerli bir UUID olmalıdır."
      ),
    };
  }

  const parsedRecId = recommendationIdSchema.safeParse(recommendationId);
  if (!parsedRecId.success) {
    return {
      ok: false,
      response: bffErrorResponse(
        400,
        "Geçersiz müdahale önerisi kimliği.",
        "Müdahale önerisi kimliği geçerli bir UUID olmalıdır."
      ),
    };
  }

  return {
    ok: true,
    runId: parsedRunId.data,
    recommendationId: parsedRecId.data,
  };
}

export async function GET(
  request: NextRequest,
  context: { params: Promise<{ id: string; recommendationId: string }> }
): Promise<NextResponse<PagedInterventionEventsResponse | ApiErrorResponse>> {
  try {
    const auth = await requireBffSessionAndTenant();
    if (!auth.ok) {
      return auth.response;
    }

    const { id, recommendationId } = await context.params;
    const ids = parseRouteIds(id, recommendationId);
    if (!ids.ok) {
      return ids.response;
    }

    const searchParams = request.nextUrl.searchParams;
    const parsedQuery = listInterventionEventsQuerySchema.safeParse({
      page: searchParams.get("page"),
      pageSize: searchParams.get("pageSize"),
    });

    if (!parsedQuery.success) {
      return bffErrorResponse(
        400,
        "Doğrulama hatası.",
        "Olay geçmişi sorgu parametreleri geçersiz.",
        formatZodFieldErrors(parsedQuery.error)
      );
    }

    const events = await listInterventionEvents(
      auth.accessToken,
      auth.tenantId,
      ids.runId,
      ids.recommendationId,
      parsedQuery.data
    );

    return bffJsonResponse(events, 200);
  } catch (error) {
    return handleBffError(error);
  }
}

export async function POST(
  request: Request,
  context: { params: Promise<{ id: string; recommendationId: string }> }
): Promise<NextResponse<InterventionEventDto | ApiErrorResponse>> {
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
    const ids = parseRouteIds(id, recommendationId);
    if (!ids.ok) {
      return ids.response;
    }

    const body = await parseBffJsonBody(request);
    if (!body.ok) {
      return body.response;
    }

    const parsedBody = createInterventionEventRequestSchema.safeParse(
      body.data
    );
    if (!parsedBody.success) {
      return bffErrorResponse(
        400,
        "Doğrulama hatası.",
        "Müdahale olayı bilgileri geçersiz.",
        formatZodFieldErrors(parsedBody.error)
      );
    }

    const created = await createInterventionEvent(
      auth.accessToken,
      auth.tenantId,
      ids.runId,
      ids.recommendationId,
      parsedBody.data
    );

    return bffJsonResponse(created, 201);
  } catch (error) {
    return handleBffError(error);
  }
}
