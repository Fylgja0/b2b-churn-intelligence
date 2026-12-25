import "server-only";

import { createHash } from "node:crypto";
import {
  BACKEND_API_PATHS,
  backendFetchJson,
} from "@/lib/api/backend-client";
import { BackendUnavailableError } from "@/lib/api/backend-errors";
import {
  getAccessTokenCookie,
  parseValidExpirationDate,
} from "@/lib/auth/cookies";
import {
  authUserResponseSchema,
  backendAuthResponseSchema,
  sessionActivityResponseSchema,
  type LoginInput,
  type RegisterInput,
} from "@/lib/validation/auth-schemas";
import type {
  AuthUserResponse,
  BackendAuthResponse,
  SessionActivityResponse,
  SessionMetadata,
} from "@/types/auth";

const inFlightRefreshes = new Map<string, Promise<BackendAuthResponse>>();

function hashRefreshKey(refreshToken: string): string {
  return createHash("sha256").update(refreshToken).digest("hex");
}

export function buildSessionMetadata(
  authResponse: BackendAuthResponse
): SessionMetadata {
  return {
    accessTokenExpiresAt: authResponse.expiresAt,
    idleExpiresAt: authResponse.idleExpiresAt,
    absoluteExpiresAt: authResponse.absoluteExpiresAt,
  };
}

export function validateBackendAuthPayload(
  payload: unknown
): BackendAuthResponse {
  const parsed = backendAuthResponseSchema.safeParse(payload);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Kimlik doğrulama servisinden beklenen oturum yanıtı alınamadı."
    );
  }

  const validExpiration = parseValidExpirationDate(parsed.data.expiresAt);
  const validAbsoluteExpiration = parseValidExpirationDate(
    parsed.data.absoluteExpiresAt
  );
  if (!validExpiration || !validAbsoluteExpiration) {
    throw new BackendUnavailableError(
      "Kimlik doğrulama servisi geçersiz veya süresi dolmuş oturum bilgisi döndürdü."
    );
  }

  return parsed.data;
}

export function validateBackendUserPayload(payload: unknown): AuthUserResponse {
  const parsed = authUserResponseSchema.safeParse(payload);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Kimlik doğrulama servisinden geçerli kullanıcı bilgisi alınamadı."
    );
  }

  return parsed.data;
}

const AUTH_MUTATION_TIMEOUT_MS = 15_000;
const SESSION_VERIFY_TIMEOUT_MS = 10_000;

export async function loginWithBackend(
  input: LoginInput,
  clientIp?: string
): Promise<BackendAuthResponse> {
  const result = await backendFetchJson(BACKEND_API_PATHS.authLogin, {
    method: "POST",
    body: {
      email: input.email,
      password: input.password,
    },
    clientIp,
    timeoutMs: AUTH_MUTATION_TIMEOUT_MS,
  });

  return validateBackendAuthPayload(result.data);
}

export async function registerWithBackend(
  input: RegisterInput,
  clientIp?: string
): Promise<BackendAuthResponse> {
  const result = await backendFetchJson(BACKEND_API_PATHS.authRegister, {
    method: "POST",
    body: {
      email: input.email,
      password: input.password,
    },
    clientIp,
    timeoutMs: AUTH_MUTATION_TIMEOUT_MS,
  });

  return validateBackendAuthPayload(result.data);
}

/**
 * Aynı refresh token için aynı anda gelen paralel BFF isteklerini tek bir backend
 * yenileme çağrısında birleştirerek meşru eşzamanlı isteklerde yanlışlıkla
 * token reuse tetiklenmesini engeller.
 */
export async function refreshWithBackend(
  refreshToken: string,
  clientIp?: string,
  idempotencyKey?: string
): Promise<BackendAuthResponse> {
  const trimmed = refreshToken.trim();
  const key = hashRefreshKey(trimmed);

  const existing = inFlightRefreshes.get(key);
  if (existing) {
    return existing;
  }

  const normalizedKey = idempotencyKey?.trim() || undefined;

  const promise = (async () => {
    const result = await backendFetchJson(BACKEND_API_PATHS.authRefresh, {
      method: "POST",
      body: {
        refreshToken: trimmed,
        ...(normalizedKey ? { idempotencyKey: normalizedKey } : {}),
      },
      clientIp,
      idempotencyKey: normalizedKey,
      timeoutMs: AUTH_MUTATION_TIMEOUT_MS,
    });

    return validateBackendAuthPayload(result.data);
  })();

  inFlightRefreshes.set(key, promise);
  try {
    return await promise;
  } finally {
    inFlightRefreshes.delete(key);
  }
}

export async function touchActivityWithBackend(
  accessToken: string,
  clientIp?: string
): Promise<SessionActivityResponse> {
  const result = await backendFetchJson(BACKEND_API_PATHS.authActivity, {
    method: "POST",
    accessToken,
    clientIp,
    timeoutMs: SESSION_VERIFY_TIMEOUT_MS,
  });

  const parsed = sessionActivityResponseSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Oturum etkinlik yanıtı doğrulanamadı."
    );
  }

  return parsed.data;
}

export async function logoutWithBackend(options: {
  refreshToken?: string | null;
  accessToken?: string | null;
  clientIp?: string;
}): Promise<void> {
  await backendFetchJson(BACKEND_API_PATHS.authLogout, {
    method: "POST",
    accessToken: options.accessToken ?? undefined,
    body: {
      refreshToken: options.refreshToken ?? null,
    },
    clientIp: options.clientIp,
    timeoutMs: SESSION_VERIFY_TIMEOUT_MS,
  });
}

export async function fetchSessionUserByToken(
  accessToken: string
): Promise<AuthUserResponse> {
  const result = await backendFetchJson(BACKEND_API_PATHS.authMe, {
    method: "GET",
    accessToken,
    timeoutMs: SESSION_VERIFY_TIMEOUT_MS,
  });

  return validateBackendUserPayload(result.data);
}

/**
 * Mevcut HttpOnly cookie üzerinden sunucu tarafında oturum kullanıcısını doğrular.
 * Cookie yoksa null döner. Backend 401 veya servis hatası durumunda hatayı iletir;
 * cookie temizleme kararı Route Handler'a bırakılır.
 */
export async function getServerSessionUser(): Promise<AuthUserResponse | null> {
  const accessToken = await getAccessTokenCookie();
  if (!accessToken) {
    return null;
  }

  return fetchSessionUserByToken(accessToken);
}
