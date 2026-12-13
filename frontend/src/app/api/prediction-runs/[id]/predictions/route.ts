import { NextResponse, type NextRequest } from "next/server";
import { BackendApiError, toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getAccessTokenCookie,
  getActiveTenantCookie,
} from "@/lib/auth/cookies";
import { listChurnPredictionsByRun } from "@/lib/prediction-runs/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import {
  listChurnPredictionsQuerySchema,
  predictionRunIdSchema,
} from "@/lib/validation/prediction-run-schemas";
import { tenantIdSchema } from "@/lib/validation/tenant-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { PagedChurnPredictionsResponse } from "@/types/prediction-run";

const NO_STORE_HEADERS = { "Cache-Control": "no-store" };

function unauthorizedResponse(): NextResponse<ApiErrorResponse> {
  return NextResponse.json(
    {
      status: 401,
      title: "Oturum bulunamadı.",
      detail: "Devam etmek için giriş yapmanız gerekiyor.",
    },
    { status: 401, headers: NO_STORE_HEADERS }
  );
}

function invalidTenantResponse(): NextResponse<ApiErrorResponse> {
  return NextResponse.json(
    {
      status: 400,
      title: "Aktif çalışma alanı bulunamadı.",
      detail: "Devam etmek için geçerli bir çalışma alanı seçmelisiniz.",
    },
    { status: 400, headers: NO_STORE_HEADERS }
  );
}

function invalidPredictionRunIdResponse(): NextResponse<ApiErrorResponse> {
  return NextResponse.json(
    {
      status: 400,
      title: "Geçersiz çalıştırma kimliği.",
      detail: "Tahmin çalıştırması kimliği geçerli bir UUID olmalıdır.",
    },
    { status: 400, headers: NO_STORE_HEADERS }
  );
}

export async function GET(
  request: NextRequest,
  context: { params: Promise<{ id: string }> }
): Promise<NextResponse<PagedChurnPredictionsResponse | ApiErrorResponse>> {
  try {
    const accessToken = await getAccessTokenCookie();
    if (!accessToken) {
      return unauthorizedResponse();
    }

    const rawTenantId = await getActiveTenantCookie();
    const parsedTenantId = tenantIdSchema.safeParse(rawTenantId);
    if (!parsedTenantId.success) {
      return invalidTenantResponse();
    }

    const { id } = await context.params;
    const parsedId = predictionRunIdSchema.safeParse(id);
    if (!parsedId.success) {
      return invalidPredictionRunIdResponse();
    }

    const searchParams = request.nextUrl.searchParams;
    const parsedQuery = listChurnPredictionsQuerySchema.safeParse({
      page: searchParams.get("page"),
      pageSize: searchParams.get("pageSize"),
      search: searchParams.get("search"),
      minProbability: searchParams.get("minProbability"),
      maxProbability: searchParams.get("maxProbability"),
      sortBy: searchParams.get("sortBy"),
      sortDirection: searchParams.get("sortDirection"),
    });

    if (!parsedQuery.success) {
      return NextResponse.json(
        {
          status: 400,
          title: "Doğrulama hatası.",
          detail: "Sonuç listesi sorgu parametreleri geçersiz.",
          errors: formatZodFieldErrors(parsedQuery.error),
        },
        { status: 400, headers: NO_STORE_HEADERS }
      );
    }

    const predictions = await listChurnPredictionsByRun(
      accessToken,
      parsedTenantId.data,
      parsedId.data,
      parsedQuery.data
    );

    return NextResponse.json(predictions, {
      status: 200,
      headers: NO_STORE_HEADERS,
    });
  } catch (error) {
    if (error instanceof BackendApiError && error.status === 401) {
      await clearAuthCookies();
    }

    const { status, body } = toApiErrorResponse(error);
    return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
  }
}
