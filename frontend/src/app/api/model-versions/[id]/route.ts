import { NextResponse } from "next/server";
import { BackendApiError, toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getAccessTokenCookie,
  getActiveTenantCookie,
} from "@/lib/auth/cookies";
import { getModelVersionById } from "@/lib/model-versions/service";
import { modelVersionIdSchema } from "@/lib/validation/model-version-schemas";
import { tenantIdSchema } from "@/lib/validation/tenant-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { ModelVersionDto } from "@/types/model-version";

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

function invalidModelVersionIdResponse(): NextResponse<ApiErrorResponse> {
  return NextResponse.json(
    {
      status: 400,
      title: "Geçersiz model sürümü kimliği.",
      detail: "Model sürümü kimliği geçerli bir UUID olmalıdır.",
    },
    { status: 400, headers: NO_STORE_HEADERS }
  );
}

export async function GET(
  _request: Request,
  context: { params: Promise<{ id: string }> }
): Promise<NextResponse<ModelVersionDto | ApiErrorResponse>> {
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
    const parsedId = modelVersionIdSchema.safeParse(id);
    if (!parsedId.success) {
      return invalidModelVersionIdResponse();
    }

    const modelVersion = await getModelVersionById(
      accessToken,
      parsedTenantId.data,
      parsedId.data
    );

    return NextResponse.json(modelVersion, {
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
