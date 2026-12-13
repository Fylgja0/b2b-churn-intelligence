import "server-only";

import { cookies } from "next/headers";
import { tenantIdSchema } from "@/lib/validation/tenant-schemas";

export const ACCESS_TOKEN_COOKIE_NAME = "ci_access_token";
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

export function getAccessTokenCookieOptions(expires: Date) {
  return {
    httpOnly: true,
    secure: IS_PRODUCTION,
    sameSite: "lax" as const,
    path: "/",
    expires,
  };
}

export function getActiveTenantCookieOptions() {
  return {
    httpOnly: true,
    secure: IS_PRODUCTION,
    sameSite: "lax" as const,
    path: "/",
  };
}

export function getClearedCookieOptions() {
  return {
    httpOnly: true,
    secure: IS_PRODUCTION,
    sameSite: "lax" as const,
    path: "/",
    maxAge: 0,
    expires: new Date(0),
  };
}

export async function getAccessTokenCookie(): Promise<string | null> {
  const cookieStore = await cookies();
  const value = cookieStore.get(ACCESS_TOKEN_COOKIE_NAME)?.value?.trim();
  return value ? value : null;
}

export async function getActiveTenantCookie(): Promise<string | null> {
  const cookieStore = await cookies();
  const value = cookieStore.get(ACTIVE_TENANT_COOKIE_NAME)?.value?.trim();
  return value ? value : null;
}

/**
 * Yalnızca Route Handler veya Server Action içinde çağrılmalıdır.
 * Server Component render aşamasında cookie yazılamaz.
 */
export async function setAccessTokenCookie(
  accessToken: string,
  expiresAt: string
): Promise<void> {
  const trimmedToken = accessToken.trim();
  if (!trimmedToken) {
    throw new Error("Geçersiz erişim belirteci cookie olarak kaydedilemez.");
  }

  const expires = parseValidExpirationDate(expiresAt);
  if (!expires) {
    throw new Error(
      "Süresi dolmuş veya geçersiz son kullanma tarihine sahip belirteç kaydedilemez."
    );
  }

  const cookieStore = await cookies();
  cookieStore.set(
    ACCESS_TOKEN_COOKIE_NAME,
    trimmedToken,
    getAccessTokenCookieOptions(expires)
  );
}

/**
 * Yalnızca Route Handler veya Server Action içinde çağrılmalıdır.
 * Tenant ID çağrı öncesi backend üyelik doğrulamasından geçmiş olmalıdır.
 */
export async function setActiveTenantCookie(tenantId: string): Promise<void> {
  const parsed = tenantIdSchema.safeParse(tenantId);
  if (!parsed.success) {
    throw new Error("Geçersiz çalışma alanı kimliği cookie olarak kaydedilemez.");
  }

  const cookieStore = await cookies();
  cookieStore.set(
    ACTIVE_TENANT_COOKIE_NAME,
    parsed.data,
    getActiveTenantCookieOptions()
  );
}

/**
 * Yalnızca Route Handler veya Server Action içinde çağrılmalıdır.
 */
export async function clearAccessTokenCookie(): Promise<void> {
  const cookieStore = await cookies();
  cookieStore.set(ACCESS_TOKEN_COOKIE_NAME, "", getClearedCookieOptions());
}

/**
 * Yalnızca Route Handler veya Server Action içinde çağrılmalıdır.
 */
export async function clearActiveTenantCookie(): Promise<void> {
  const cookieStore = await cookies();
  cookieStore.set(ACTIVE_TENANT_COOKIE_NAME, "", getClearedCookieOptions());
}

/**
 * Yalnızca Route Handler veya Server Action içinde çağrılmalıdır.
 */
export async function clearAuthCookies(): Promise<void> {
  const cookieStore = await cookies();
  const clearedOptions = getClearedCookieOptions();
  cookieStore.set(ACCESS_TOKEN_COOKIE_NAME, "", clearedOptions);
  cookieStore.set(ACTIVE_TENANT_COOKIE_NAME, "", clearedOptions);
}
