import { NextResponse } from "next/server";
import {
  bffErrorResponse,
  bffJsonResponse,
  handleBffError,
  parseBffJsonBody,
  requireBffSessionAndTenant,
  requireValidCsrf,
} from "@/lib/api/bff-route-helpers";
import {
  createPredictionOutcome,
  getPredictionOutcome,
} from "@/lib/interventions/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import {
  createPredictionOutcomeRequestSchema,
  predictionIdSchema,
} from "@/lib/validation/intervention-schemas";
import { predictionRunIdSchema } from "@/lib/validation/prediction-run-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { PredictionOutcomeDto } from "@/types/intervention";

function parsePredictionRouteIds(id: string, predictionId: string):
  | { ok: true; runId: string; predictionId: string }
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

  const parsedPredictionId = predictionIdSchema.safeParse(predictionId);
  if (!parsedPredictionId.success) {
    return {
      ok: false,
      response: bffErrorResponse(
        400,
        "Geçersiz tahmin kimliği.",
        "Tahmin kimliği geçerli bir UUID olmalıdır."
      ),
    };
  }

  return {
    ok: true,
    runId: parsedRunId.data,
    predictionId: parsedPredictionId.data,
  };
}

export async function GET(
  _request: Request,
  context: { params: Promise<{ id: string; predictionId: string }> }
): Promise<NextResponse<PredictionOutcomeDto | ApiErrorResponse>> {
  try {
    const auth = await requireBffSessionAndTenant();
    if (!auth.ok) {
      return auth.response;
    }

    const { id, predictionId } = await context.params;
    const ids = parsePredictionRouteIds(id, predictionId);
    if (!ids.ok) {
      return ids.response;
    }

    const outcome = await getPredictionOutcome(
      auth.accessToken,
      auth.tenantId,
      ids.runId,
      ids.predictionId
    );

    return bffJsonResponse(outcome, 200);
  } catch (error) {
    return handleBffError(error);
  }
}

export async function POST(
  request: Request,
  context: { params: Promise<{ id: string; predictionId: string }> }
): Promise<NextResponse<PredictionOutcomeDto | ApiErrorResponse>> {
  try {
    const csrfError = requireValidCsrf(request);
    if (csrfError) {
      return csrfError;
    }

    const auth = await requireBffSessionAndTenant();
    if (!auth.ok) {
      return auth.response;
    }

    const { id, predictionId } = await context.params;
    const ids = parsePredictionRouteIds(id, predictionId);
    if (!ids.ok) {
      return ids.response;
    }

    const body = await parseBffJsonBody(request);
    if (!body.ok) {
      return body.response;
    }

    const parsedBody = createPredictionOutcomeRequestSchema.safeParse(body.data);
    if (!parsedBody.success) {
      return bffErrorResponse(
        400,
        "Doğrulama hatası.",
        "Tahmin sonucu bilgileri geçersiz.",
        formatZodFieldErrors(parsedBody.error)
      );
    }

    const created = await createPredictionOutcome(
      auth.accessToken,
      auth.tenantId,
      ids.runId,
      ids.predictionId,
      parsedBody.data
    );

    return bffJsonResponse(created, 201);
  } catch (error) {
    return handleBffError(error);
  }
}
