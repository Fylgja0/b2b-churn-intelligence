import { NextResponse } from "next/server";
import { extractIncomingClientIp } from "@/lib/api/backend-client";
import { toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearActiveTenantCookie,
  generateRefreshIdempotencyKey,
  setAccessTokenCookie,
  setRefreshIdempotencyKeyCookie,
  setRefreshTokenCookie,
} from "@/lib/auth/cookies";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
import { buildSessionMetadata, registerWithBackend } from "@/lib/auth/session";
import {
  formatZodFieldErrors,
  registerSchema,
} from "@/lib/validation/auth-schemas";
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

    const parsed = registerSchema.safeParse(rawBody);
    if (!parsed.success) {
      return NextResponse.json(
        {
          status: 400,
          title: "Doğrulama hatası.",
          detail: "Lütfen kayıt bilgilerinizi kontrol edin.",
          errors: formatZodFieldErrors(parsed.error),
        },
        { status: 400, headers: NO_STORE_HEADERS }
      );
    }

    const authResponse = await registerWithBackend(
      parsed.data,
      extractIncomingClientIp(request)
    );
    await clearActiveTenantCookie();
    await setAccessTokenCookie(authResponse.accessToken, authResponse.expiresAt);
    await setRefreshTokenCookie(
      authResponse.refreshToken,
      authResponse.absoluteExpiresAt
    );
    await setRefreshIdempotencyKeyCookie(
      generateRefreshIdempotencyKey(),
      authResponse.absoluteExpiresAt
    );

    return NextResponse.json(
      {
        user: authResponse.user,
        session: buildSessionMetadata(authResponse),
      },
      { status: 201, headers: NO_STORE_HEADERS }
    );
  } catch (error) {
    const { status, body } = toApiErrorResponse(error);
    return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
  }
}
