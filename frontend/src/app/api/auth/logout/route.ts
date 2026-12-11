import { NextResponse } from "next/server";
import { toApiErrorResponse } from "@/lib/api/backend-errors";
import { clearAuthCookies } from "@/lib/auth/cookies";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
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
