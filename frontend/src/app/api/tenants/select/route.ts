import { NextResponse } from "next/server";
import { BackendApiError, toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getAccessTokenCookie,
  setActiveTenantCookie,
} from "@/lib/auth/cookies";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
import { verifyTenantContext } from "@/lib/tenants/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import { selectTenantSchema } from "@/lib/validation/tenant-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { SelectTenantApiResponse } from "@/types/tenant";

const NO_STORE_HEADERS = { "Cache-Control": "no-store" };

export async function POST(
  request: Request
): Promise<NextResponse<SelectTenantApiResponse | ApiErrorResponse>> {
  try {
    const csrfError = validateCsrfOrigin(request);
    if (csrfError) {
      csrfError.headers.set("Cache-Control", "no-store");
      return csrfError;
    }

    const accessToken = await getAccessTokenCookie();
    if (!accessToken) {
      return NextResponse.json(
        {
          status: 401,
          title: "Oturum bulunamadı.",
          detail: "Devam etmek için giriş yapmanız gerekiyor.",
        },
        { status: 401, headers: NO_STORE_HEADERS }
      );
    }

    let rawBody: unknown;
    try {
      rawBody = await request.json();
    } catch {
      return NextResponse.json(
        {
          status: 400,
          title: "Geçersiz istek gövdesi.",
          detail: "İstek gövdesi geçerli bir JSON olmalıdır.",
        },
        { status: 400, headers: NO_STORE_HEADERS }
      );
    }

    const parsed = selectTenantSchema.safeParse(rawBody);
    if (!parsed.success) {
      return NextResponse.json(
        {
          status: 400,
          title: "Doğrulama hatası.",
          detail: "Lütfen geçerli bir çalışma alanı kimliği seçin.",
          errors: formatZodFieldErrors(parsed.error),
        },
        { status: 400, headers: NO_STORE_HEADERS }
      );
    }

    const context = await verifyTenantContext(
      accessToken,
      parsed.data.tenantId
    );

    await setActiveTenantCookie(context.tenantId);

    return NextResponse.json(
      { context },
      { status: 200, headers: NO_STORE_HEADERS }
    );
  } catch (error) {
    if (error instanceof BackendApiError && error.status === 401) {
      await clearAuthCookies();
    }

    const { status, body } = toApiErrorResponse(error);
    return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
  }
}
