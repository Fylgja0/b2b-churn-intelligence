import { NextResponse } from "next/server";
import {
  BACKEND_API_PATHS,
  backendFetchJson,
  extractIncomingClientIp,
} from "@/lib/api/backend-client";
import { toApiErrorResponse } from "@/lib/api/backend-errors";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
import {
  authMessageResponseSchema,
  formatZodFieldErrors,
  resetPasswordRequestSchema,
} from "@/lib/validation/auth-schemas";
import type { ApiErrorResponse, AuthMessageResponse } from "@/types/auth";

const NO_STORE_HEADERS = { "Cache-Control": "no-store" };
const AUTH_MUTATION_TIMEOUT_MS = 15_000;

export async function POST(
  request: Request
): Promise<NextResponse<AuthMessageResponse | ApiErrorResponse>> {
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

    const parsed = resetPasswordRequestSchema.safeParse(rawBody);
    if (!parsed.success) {
      return NextResponse.json(
        {
          status: 400,
          title: "Doğrulama hatası.",
          detail: "Lütfen parola sıfırlama bilgilerinizi kontrol edin.",
          errors: formatZodFieldErrors(parsed.error),
        },
        { status: 400, headers: NO_STORE_HEADERS }
      );
    }

    const result = await backendFetchJson<unknown>(
      BACKEND_API_PATHS.authResetPassword,
      {
        method: "POST",
        body: parsed.data,
        clientIp: extractIncomingClientIp(request),
        timeoutMs: AUTH_MUTATION_TIMEOUT_MS,
      }
    );

    const validated = authMessageResponseSchema.safeParse(result.data);
    return NextResponse.json(
      {
        message: validated.success
          ? validated.data.message
          : "Parolanız başarıyla güncellendi. Yeni parolanızla giriş yapabilirsiniz.",
      },
      { status: 200, headers: NO_STORE_HEADERS }
    );
  } catch (error) {
    const { status, body } = toApiErrorResponse(error);
    return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
  }
}
