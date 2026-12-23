import "server-only";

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
  type LoginInput,
  type RegisterInput,
} from "@/lib/validation/auth-schemas";
import type { AuthUserResponse, BackendAuthResponse } from "@/types/auth";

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
  if (!validExpiration) {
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
