export const ACCESS_TOKEN_COOKIE_NAME = "ci_access_token";
export const REFRESH_TOKEN_COOKIE_NAME = "ci_refresh_token";
export const REFRESH_IDEMPOTENCY_KEY_COOKIE_NAME = "ci_refresh_idempotency_key";
export const ACTIVE_TENANT_COOKIE_NAME = "ci_active_tenant";

const IS_PRODUCTION = process.env.NODE_ENV === "production";

export function parseValidExpirationDate(expiresAt: string): Date | null {
  if (!expiresAt || typeof expiresAt !== "string") {
    return null;
  }

  const parsed = new Date(expiresAt);
  if (Number.isNaN(parsed.getTime())) {
    return null;
  }

  if (parsed.getTime() <= Date.now()) {
    return null;
  }

  return parsed;
}

export function getAccessTokenCookieOptions(
  expires: Date,
  isProduction: boolean = IS_PRODUCTION
) {
  return {
    httpOnly: true,
    secure: isProduction,
    sameSite: "lax" as const,
    path: "/",
    expires,
  };
}

export function getRefreshTokenCookieOptions(
  expires: Date,
  isProduction: boolean = IS_PRODUCTION
) {
  return {
    httpOnly: true,
    secure: isProduction,
    sameSite: "lax" as const,
    path: "/",
    expires,
  };
}

export function getRefreshIdempotencyKeyCookieOptions(
  expires: Date,
  isProduction: boolean = IS_PRODUCTION
) {
  return {
    httpOnly: true,
    secure: isProduction,
    sameSite: "lax" as const,
    path: "/",
    expires,
  };
}

export function getActiveTenantCookieOptions(
  isProduction: boolean = IS_PRODUCTION
) {
  return {
    httpOnly: true,
    secure: isProduction,
    sameSite: "lax" as const,
    path: "/",
  };
}

export function getClearedCookieOptions(isProduction: boolean = IS_PRODUCTION) {
  return {
    httpOnly: true,
    secure: isProduction,
    sameSite: "lax" as const,
    path: "/",
    maxAge: 0,
    expires: new Date(0),
  };
}
