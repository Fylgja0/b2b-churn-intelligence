import { NextResponse, type NextRequest } from "next/server";
import { BackendApiError, toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getAccessTokenCookie,
  getActiveTenantCookie,
} from "@/lib/auth/cookies";
import { listModelVersions } from "@/lib/model-versions/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import { listModelVersionsQuerySchema } from "@/lib/validation/model-version-schemas";
import { tenantIdSchema } from "@/lib/validation/tenant-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { PagedModelVersionsResponse } from "@/types/model-version";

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

export async function GET(
  request: NextRequest
): Promise<NextResponse<PagedModelVersionsResponse | ApiErrorResponse>> {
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

    const searchParams = request.nextUrl.searchParams;
    const parsedQuery = listModelVersionsQuerySchema.safeParse({
      page: searchParams.get("page"),
      pageSize: searchParams.get("pageSize"),
      modelName: searchParams.get("modelName"),
      configurationKey: searchParams.get("configurationKey"),
      isActive: searchParams.get("isActive"),
    });

    if (!parsedQuery.success) {
      return NextResponse.json(
        {
          status: 400,
          title: "Doğrulama hatası.",
          detail: "Liste sorgu parametreleri geçersiz.",
          errors: formatZodFieldErrors(parsedQuery.error),
        },
        { status: 400, headers: NO_STORE_HEADERS }
      );
    }

    const modelVersions = await listModelVersions(
      accessToken,
      parsedTenantId.data,
      parsedQuery.data
    );

    return NextResponse.json(modelVersions, {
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
