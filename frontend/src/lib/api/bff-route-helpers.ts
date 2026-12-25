import "server-only";

import { NextResponse } from "next/server";
import { BackendApiError, toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getAccessTokenCookie,
  getActiveTenantCookie,
  getRefreshIdempotencyKeyCookie,
  getRefreshTokenCookie,
  setAccessTokenCookie,
  setRefreshTokenCookie,
} from "@/lib/auth/cookies";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
import { refreshWithBackend } from "@/lib/auth/session";
import { tenantIdSchema } from "@/lib/validation/tenant-schemas";
import type { ApiErrorResponse } from "@/types/auth";

export const NO_STORE_HEADERS = { "Cache-Control": "no-store" };

export function bffJsonResponse<T>(
  data: T,
  status = 200
): NextResponse<T> {
  return NextResponse.json(data, { status, headers: NO_STORE_HEADERS });
}

export function bffErrorResponse(
  status: number,
  title: string,
  detail: string,
  errors?: Record<string, string[]>
): NextResponse<ApiErrorResponse> {
  return NextResponse.json(
    errors ? { status, title, detail, errors } : { status, title, detail },
    { status, headers: NO_STORE_HEADERS }
  );
}

export async function requireBffSessionAndTenant(): Promise<
  | { ok: true; accessToken: string; tenantId: string }
  | { ok: false; response: NextResponse<ApiErrorResponse> }
> {
  let accessToken = await getAccessTokenCookie();
  if (!accessToken) {
    const [refreshToken, idempotencyKey] = await Promise.all([
      getRefreshTokenCookie(),
      getRefreshIdempotencyKeyCookie(),
    ]);
    if (refreshToken) {
      try {
        const refreshed = await refreshWithBackend(
          refreshToken,
          undefined,
          idempotencyKey ?? undefined
        );
        await setAccessTokenCookie(refreshed.accessToken, refreshed.expiresAt);
        await setRefreshTokenCookie(
          refreshed.refreshToken,
          refreshed.absoluteExpiresAt
        );
        accessToken = refreshed.accessToken;
      } catch (error) {
        if (error instanceof BackendApiError && error.status === 401) {
          await clearAuthCookies();
        }
      }
    }
  }

  if (!accessToken) {
    return {
      ok: false,
      response: bffErrorResponse(
        401,
        "Oturum bulunamadı.",
        "Devam etmek için giriş yapmanız gerekiyor."
      ),
    };
  }

  const rawTenantId = await getActiveTenantCookie();
  const parsedTenantId = tenantIdSchema.safeParse(rawTenantId);
  if (!parsedTenantId.success) {
    return {
      ok: false,
      response: bffErrorResponse(
        400,
        "Aktif çalışma alanı bulunamadı.",
        "Devam etmek için geçerli bir çalışma alanı seçmelisiniz."
      ),
    };
  }

  return {
    ok: true,
    accessToken,
    tenantId: parsedTenantId.data,
  };
}

export function requireValidCsrf(
  request: Request
): NextResponse<ApiErrorResponse> | null {
  const csrfError = validateCsrfOrigin(request);
  if (csrfError) {
    csrfError.headers.set("Cache-Control", "no-store");
    return csrfError;
  }

  return null;
}

export async function parseBffJsonBody(
  request: Request
): Promise<
  | { ok: true; data: unknown }
  | { ok: false; response: NextResponse<ApiErrorResponse> }
> {
  try {
    const data = await request.json();
    return { ok: true, data };
  } catch {
    return {
      ok: false,
      response: bffErrorResponse(
        400,
        "Geçersiz istek gövdesi.",
        "İstek gövdesi geçerli bir JSON olmalıdır."
      ),
    };
  }
}

export async function handleBffError(
  error: unknown
): Promise<NextResponse<ApiErrorResponse>> {
  if (error instanceof BackendApiError && error.status === 401) {
    await clearAuthCookies();
  }

  const { status, body } = toApiErrorResponse(error);
  return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
}
