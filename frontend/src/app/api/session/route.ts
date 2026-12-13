import { NextResponse } from "next/server";
import { BackendApiError, toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getAccessTokenCookie,
} from "@/lib/auth/cookies";
import { fetchSessionUserByToken } from "@/lib/auth/session";
import type { ApiErrorResponse, SessionResponse } from "@/types/auth";

const NO_STORE_HEADERS = { "Cache-Control": "no-store" };

export async function GET(): Promise<
  NextResponse<SessionResponse | ApiErrorResponse>
> {
  try {
    const accessToken = await getAccessTokenCookie();
    if (!accessToken) {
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

    const user = await fetchSessionUserByToken(accessToken);

    return NextResponse.json(
      { user },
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
