import { NextResponse } from "next/server";
import { extractIncomingClientIp } from "@/lib/api/backend-client";
import { BackendApiError, toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getAccessTokenCookie,
  getRefreshIdempotencyKeyCookie,
  getRefreshTokenCookie,
  setAccessTokenCookie,
  setRefreshTokenCookie,
} from "@/lib/auth/cookies";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
import {
  refreshWithBackend,
  touchActivityWithBackend,
} from "@/lib/auth/session";
import type { ApiErrorResponse, SessionActivityResponse } from "@/types/auth";

const NO_STORE_HEADERS = { "Cache-Control": "no-store" };

export async function POST(
  request: Request
): Promise<NextResponse<SessionActivityResponse | ApiErrorResponse>> {
  try {
    const csrfError = validateCsrfOrigin(request);
    if (csrfError) {
      csrfError.headers.set("Cache-Control", "no-store");
      return csrfError;
    }

    const clientIp = extractIncomingClientIp(request);
    const accessToken = await getAccessTokenCookie();

    if (!accessToken) {
      const [refreshToken, idempotencyKey] = await Promise.all([
        getRefreshTokenCookie(),
        getRefreshIdempotencyKeyCookie(),
      ]);
      if (!refreshToken) {
        await clearAuthCookies();
        return NextResponse.json(
          {
            status: 401,
            title: "Oturum bulunamadı.",
            detail: "Devam etmek için giriş yapmanız gerekiyor.",
          },
          { status: 401, headers: NO_STORE_HEADERS }
        );
      }

      const refreshed = await refreshWithBackend(
        refreshToken,
        clientIp,
        idempotencyKey ?? undefined
      );
      await setAccessTokenCookie(refreshed.accessToken, refreshed.expiresAt);
      await setRefreshTokenCookie(
        refreshed.refreshToken,
        refreshed.absoluteExpiresAt
      );

      return NextResponse.json(
        {
          lastActivityAt: new Date().toISOString(),
          idleExpiresAt: refreshed.idleExpiresAt,
          absoluteExpiresAt: refreshed.absoluteExpiresAt,
        },
        { status: 200, headers: NO_STORE_HEADERS }
      );
    }

    try {
      const activity = await touchActivityWithBackend(accessToken, clientIp);
      return NextResponse.json(activity, {
        status: 200,
        headers: NO_STORE_HEADERS,
      });
    } catch (error) {
      if (error instanceof BackendApiError && error.status === 401) {
        const [refreshToken, idempotencyKey] = await Promise.all([
          getRefreshTokenCookie(),
          getRefreshIdempotencyKeyCookie(),
        ]);
        if (refreshToken) {
          const refreshed = await refreshWithBackend(
            refreshToken,
            clientIp,
            idempotencyKey ?? undefined
          );
          await setAccessTokenCookie(refreshed.accessToken, refreshed.expiresAt);
          await setRefreshTokenCookie(
            refreshed.refreshToken,
            refreshed.absoluteExpiresAt
          );
          return NextResponse.json(
            {
              lastActivityAt: new Date().toISOString(),
              idleExpiresAt: refreshed.idleExpiresAt,
              absoluteExpiresAt: refreshed.absoluteExpiresAt,
            },
            { status: 200, headers: NO_STORE_HEADERS }
          );
        }
      }

      throw error;
    }
  } catch (error) {
    if (error instanceof BackendApiError && error.status === 401) {
      await clearAuthCookies();
    }

    const { status, body } = toApiErrorResponse(error);
    return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
  }
}
