import { NextResponse, type NextRequest } from "next/server";
import { createAccount, listAccounts } from "@/lib/accounts/service";
import { BackendApiError, toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getAccessTokenCookie,
  getActiveTenantCookie,
} from "@/lib/auth/cookies";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
import {
  createAccountSchema,
  listAccountsQuerySchema,
} from "@/lib/validation/account-schemas";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import { tenantIdSchema } from "@/lib/validation/tenant-schemas";
import type { AccountDto, PagedAccountsResponse } from "@/types/account";
import type { ApiErrorResponse } from "@/types/auth";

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
): Promise<NextResponse<PagedAccountsResponse | ApiErrorResponse>> {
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
    const parsedQuery = listAccountsQuerySchema.safeParse({
      page: searchParams.get("page"),
      pageSize: searchParams.get("pageSize"),
      segment: searchParams.get("segment"),
      acquisitionChannel: searchParams.get("acquisitionChannel"),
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

    const accounts = await listAccounts(
      accessToken,
      parsedTenantId.data,
      parsedQuery.data
    );

    return NextResponse.json(accounts, {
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

export async function POST(
  request: Request
): Promise<NextResponse<AccountDto | ApiErrorResponse>> {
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

    const rawTenantId = await getActiveTenantCookie();
    const parsedTenantId = tenantIdSchema.safeParse(rawTenantId);
    if (!parsedTenantId.success) {
      return invalidTenantResponse();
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

    const parsedBody = createAccountSchema.safeParse(rawBody);
    if (!parsedBody.success) {
      return NextResponse.json(
        {
          status: 400,
          title: "Doğrulama hatası.",
          detail: "Lütfen hesap bilgilerini kontrol edin.",
          errors: formatZodFieldErrors(parsedBody.error),
        },
        { status: 400, headers: NO_STORE_HEADERS }
      );
    }

    const created = await createAccount(
      accessToken,
      parsedTenantId.data,
      parsedBody.data
    );

    return NextResponse.json(created, {
      status: 201,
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
