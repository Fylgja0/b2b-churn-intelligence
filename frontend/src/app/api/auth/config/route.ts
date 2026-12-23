import { NextResponse } from "next/server";
import { fetchAuthConfig } from "@/lib/auth/auth-config";
import type { AuthConfigResponse } from "@/types/auth";

const NO_STORE_HEADERS = { "Cache-Control": "no-store" };

export async function GET(): Promise<NextResponse<AuthConfigResponse>> {
  const config = await fetchAuthConfig();
  return NextResponse.json(config, { status: 200, headers: NO_STORE_HEADERS });
}
