import "server-only";

import { NextResponse } from "next/server";
import { BackendConfigurationError } from "@/lib/api/backend-errors";
import type { ApiErrorResponse } from "@/types/auth";

const SAFE_HTTP_METHODS = new Set(["GET", "HEAD", "OPTIONS"]);

function parseStrictOriginUrl(
  rawValue: string
): { ok: true; url: URL } | { ok: false; reason: string } {
  let parsed: URL;
  try {
    parsed = new URL(rawValue);
  } catch {
    return { ok: false, reason: "geçerli bir URL değil" };
  }

  if (parsed.protocol !== "http:" && parsed.protocol !== "https:") {
    return { ok: false, reason: "yalnızca http veya https protokolünü destekler" };
  }

  if (parsed.username || parsed.password) {
    return { ok: false, reason: "kullanıcı adı veya parola içeremez" };
  }

  if (parsed.pathname !== "/") {
    return { ok: false, reason: "path bilgisi içeremez" };
  }

  if (parsed.search || parsed.hash) {
    return { ok: false, reason: "query veya fragment içeremez" };
  }

  if (rawValue !== parsed.origin && rawValue !== `${parsed.origin}/`) {
    return { ok: false, reason: "kanonik origin biçiminde olmalıdır" };
  }

  return { ok: true, url: parsed };
}

export function getTrustedAppOrigin(): URL {
  const rawOrigin = process.env.APP_ORIGIN?.trim();
  if (!rawOrigin) {
    throw new BackendConfigurationError(
      "APP_ORIGIN ortam değişkeni tanımlı değil."
    );
  }

  const result = parseStrictOriginUrl(rawOrigin);
  if (!result.ok) {
    throw new BackendConfigurationError(
      `APP_ORIGIN geçersiz: ${result.reason}.`
    );
  }

  return result.url;
}

function forbiddenOriginResponse(): NextResponse<ApiErrorResponse> {
  return NextResponse.json(
    {
      status: 403,
      title: "İstek reddedildi.",
      detail: "Geçersiz veya eksik Origin başlığı.",
    },
    { status: 403 }
  );
}

/**
 * Cookie tabanlı oturum kullanan state-changing Route Handler'larda
 * APP_ORIGIN ile kesin scheme, hostname ve port eşleşmesi uygular.
 */
export function validateCsrfOrigin(
  request: Request
): NextResponse<ApiErrorResponse> | null {
  if (SAFE_HTTP_METHODS.has(request.method.toUpperCase())) {
    return null;
  }

  const trustedOrigin = getTrustedAppOrigin();
  const requestOriginHeader = request.headers.get("origin")?.trim();

  if (!requestOriginHeader) {
    return forbiddenOriginResponse();
  }

  const parsedRequest = parseStrictOriginUrl(requestOriginHeader);
  if (!parsedRequest.ok) {
    return forbiddenOriginResponse();
  }

  // Origin header'ı yalnızca "scheme://host[:port]" biçiminde olmalıdır (sonunda "/" dahil fazlalık olmamalı).
  if (requestOriginHeader !== parsedRequest.url.origin) {
    return forbiddenOriginResponse();
  }

  if (
    parsedRequest.url.protocol !== trustedOrigin.protocol ||
    parsedRequest.url.hostname !== trustedOrigin.hostname ||
    parsedRequest.url.port !== trustedOrigin.port
  ) {
    return forbiddenOriginResponse();
  }

  return null;
}
