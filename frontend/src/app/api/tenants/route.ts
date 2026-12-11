import { NextResponse } from "next/server";
import { BackendApiError, toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getAccessTokenCookie,
} from "@/lib/auth/cookies";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
import { createTenant, listUserTenants } from "@/lib/tenants/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import { createTenantSchema } from "@/lib/validation/tenant-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type {
  CreateTenantApiResponse,
  TenantsListResponse,
} from "@/types/tenant";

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

export async function GET(): Promise<
  NextResponse<TenantsListResponse | ApiErrorResponse>
> {
  try {
    const accessToken = await getAccessTokenCookie();
    if (!accessToken) {
      return unauthorizedResponse();
    }

    const tenants = await listUserTenants(accessToken);

    return NextResponse.json(
      { tenants },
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

export async function POST(
  request: Request
): Promise<NextResponse<CreateTenantApiResponse | ApiErrorResponse>> {
  try {
    const csrfError = validateCsrfOrigin(request);
    if (csrfError) {
      csrfError.headers.set("Cache-Control", "no-store");
      return csrfError;
    }

    const accessToken = await getAccessTokenCookie();
    if (!accessToken) {
      return unauthorizedResponse();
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

    const parsed = createTenantSchema.safeParse(rawBody);
    if (!parsed.success) {
      return NextResponse.json(
        {
          status: 400,
          title: "Doğrulama hatası.",
          detail: "Lütfen çalışma alanı bilgilerini kontrol edin.",
          errors: formatZodFieldErrors(parsed.error),
        },
        { status: 400, headers: NO_STORE_HEADERS }
      );
    }

    const tenant = await createTenant(accessToken, parsed.data);

    return NextResponse.json(
      { tenant },
      { status: 201, headers: NO_STORE_HEADERS }
    );
  } catch (error) {
    if (error instanceof BackendApiError && error.status === 401) {
      await clearAuthCookies();
    }

    const { status, body } = toApiErrorResponse(error);
    return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
  }
}
