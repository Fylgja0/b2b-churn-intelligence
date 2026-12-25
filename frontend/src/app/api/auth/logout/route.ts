import { NextResponse } from "next/server";
import { extractIncomingClientIp } from "@/lib/api/backend-client";
import { toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getAccessTokenCookie,
  getRefreshTokenCookie,
} from "@/lib/auth/cookies";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
import { logoutWithBackend } from "@/lib/auth/session";
import type { ApiErrorResponse } from "@/types/auth";

const NO_STORE_HEADERS = { "Cache-Control": "no-store" };

export async function POST(
  request: Request
): Promise<NextResponse<null | ApiErrorResponse>> {
  try {
    const csrfError = validateCsrfOrigin(request);
    if (csrfError) {
      csrfError.headers.set("Cache-Control", "no-store");
      return csrfError;
    }

    const [accessToken, refreshToken] = await Promise.all([
      getAccessTokenCookie(),
      getRefreshTokenCookie(),
    ]);

    if (accessToken || refreshToken) {
      try {
        await logoutWithBackend({
          accessToken,
          refreshToken,
          clientIp: extractIncomingClientIp(request),
        });
      } catch {
        // Backend iptali başarısız olsa dahi tarayıcı cookie'leri mutlaka temizlenir.
      }
    }

    await clearAuthCookies();

    return new NextResponse(null, {
      status: 204,
      headers: NO_STORE_HEADERS,
    });
  } catch (error) {
    const { status, body } = toApiErrorResponse(error);
    return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
  }
}
