import "server-only";

import { randomBytes } from "node:crypto";
import { cookies } from "next/headers";
import {
  ACCESS_TOKEN_COOKIE_NAME,
  ACTIVE_TENANT_COOKIE_NAME,
  getAccessTokenCookieOptions,
  getActiveTenantCookieOptions,
  getClearedCookieOptions,
  getRefreshIdempotencyKeyCookieOptions,
  getRefreshTokenCookieOptions,
  parseValidExpirationDate,
  REFRESH_IDEMPOTENCY_KEY_COOKIE_NAME,
  REFRESH_TOKEN_COOKIE_NAME,
} from "@/lib/auth/cookie-options";
import { tenantIdSchema } from "@/lib/validation/tenant-schemas";

export {
  ACCESS_TOKEN_COOKIE_NAME,
  ACTIVE_TENANT_COOKIE_NAME,
  getAccessTokenCookieOptions,
  getActiveTenantCookieOptions,
  getClearedCookieOptions,
  getRefreshIdempotencyKeyCookieOptions,
  getRefreshTokenCookieOptions,
  parseValidExpirationDate,
  REFRESH_IDEMPOTENCY_KEY_COOKIE_NAME,
  REFRESH_TOKEN_COOKIE_NAME,
};

export function generateRefreshIdempotencyKey(): string {
  return randomBytes(32).toString("base64url");
}

export async function getAccessTokenCookie(): Promise<string | null> {
  const cookieStore = await cookies();
  const value = cookieStore.get(ACCESS_TOKEN_COOKIE_NAME)?.value?.trim();
  return value ? value : null;
}

export async function getRefreshTokenCookie(): Promise<string | null> {
  const cookieStore = await cookies();
  const value = cookieStore.get(REFRESH_TOKEN_COOKIE_NAME)?.value?.trim();
  return value ? value : null;
}

export async function getRefreshIdempotencyKeyCookie(): Promise<string | null> {
  const cookieStore = await cookies();
  const value = cookieStore
    .get(REFRESH_IDEMPOTENCY_KEY_COOKIE_NAME)
    ?.value?.trim();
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
 */
export async function setRefreshTokenCookie(
  refreshToken: string,
  absoluteExpiresAt: string
): Promise<void> {
  const trimmedToken = refreshToken.trim();
  if (!trimmedToken) {
    throw new Error("Geçersiz yenileme belirteci cookie olarak kaydedilemez.");
  }

  const expires = parseValidExpirationDate(absoluteExpiresAt);
  if (!expires) {
    throw new Error(
      "Süresi dolmuş veya geçersiz son kullanma tarihine sahip yenileme belirteci kaydedilemez."
    );
  }

  const cookieStore = await cookies();
  cookieStore.set(
    REFRESH_TOKEN_COOKIE_NAME,
    trimmedToken,
    getRefreshTokenCookieOptions(expires)
  );
}

/**
 * Yalnızca Route Handler veya Server Action içinde çağrılmalıdır.
 * Oturum düzeyindeki idempotency anahtarı HttpOnly cookie olarak saklanır ve tarayıcı JS'ine açılmaz.
 */
export async function setRefreshIdempotencyKeyCookie(
  idempotencyKey: string,
  absoluteExpiresAt: string
): Promise<void> {
  const trimmedKey = idempotencyKey.trim();
  if (!trimmedKey) {
    throw new Error("Geçersiz idempotency anahtarı cookie olarak kaydedilemez.");
  }

  const expires = parseValidExpirationDate(absoluteExpiresAt);
  if (!expires) {
    throw new Error(
      "Süresi dolmuş veya geçersiz son kullanma tarihine sahip idempotency anahtarı kaydedilemez."
    );
  }

  const cookieStore = await cookies();
  cookieStore.set(
    REFRESH_IDEMPOTENCY_KEY_COOKIE_NAME,
    trimmedKey,
    getRefreshIdempotencyKeyCookieOptions(expires)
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
export async function clearRefreshTokenCookie(): Promise<void> {
  const cookieStore = await cookies();
  cookieStore.set(REFRESH_TOKEN_COOKIE_NAME, "", getClearedCookieOptions());
}

/**
 * Yalnızca Route Handler veya Server Action içinde çağrılmalıdır.
 */
export async function clearRefreshIdempotencyKeyCookie(): Promise<void> {
  const cookieStore = await cookies();
  cookieStore.set(
    REFRESH_IDEMPOTENCY_KEY_COOKIE_NAME,
    "",
    getClearedCookieOptions()
  );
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
  cookieStore.set(REFRESH_TOKEN_COOKIE_NAME, "", clearedOptions);
  cookieStore.set(REFRESH_IDEMPOTENCY_KEY_COOKIE_NAME, "", clearedOptions);
  cookieStore.set(ACTIVE_TENANT_COOKIE_NAME, "", clearedOptions);
}
