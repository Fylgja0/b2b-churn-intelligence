import { NextResponse } from "next/server";
import { extractIncomingClientIp } from "@/lib/api/backend-client";
import { BackendApiError, toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getRefreshIdempotencyKeyCookie,
  getRefreshTokenCookie,
  setAccessTokenCookie,
  setRefreshTokenCookie,
} from "@/lib/auth/cookies";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
import { buildSessionMetadata, refreshWithBackend } from "@/lib/auth/session";
import type { ApiErrorResponse, SessionResponse } from "@/types/auth";

const NO_STORE_HEADERS = { "Cache-Control": "no-store" };

export async function POST(
  request: Request
): Promise<NextResponse<SessionResponse | ApiErrorResponse>> {
  try {
    const csrfError = validateCsrfOrigin(request);
    if (csrfError) {
      csrfError.headers.set("Cache-Control", "no-store");
      return csrfError;
    }

    const [refreshToken, idempotencyKey] = await Promise.all([
      getRefreshTokenCookie(),
      getRefreshIdempotencyKeyCookie(),
    ]);
    if (!refreshToken) {
      await clearAuthCookies();
      return NextResponse.json(
        {
          status: 401,
          title: "Oturum süresi doldu.",
          detail: "Devam etmek için yeniden giriş yapmanız gerekiyor.",
        },
        { status: 401, headers: NO_STORE_HEADERS }
      );
    }

    const authResponse = await refreshWithBackend(
      refreshToken,
      extractIncomingClientIp(request),
      idempotencyKey ?? undefined
    );

    await setAccessTokenCookie(authResponse.accessToken, authResponse.expiresAt);
    await setRefreshTokenCookie(
      authResponse.refreshToken,
      authResponse.absoluteExpiresAt
    );

    return NextResponse.json(
      {
        user: authResponse.user,
        session: buildSessionMetadata(authResponse),
      },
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
