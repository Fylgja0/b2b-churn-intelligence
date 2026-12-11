import "server-only";

import {
  BackendConfigurationError,
  BackendUnavailableError,
  parseBackendProblemDetails,
} from "@/lib/api/backend-errors";

export const BACKEND_API_PATHS = {
  authLogin: "/api/auth/login",
  authRegister: "/api/auth/register",
  authMe: "/api/auth/me",
  tenants: "/api/tenants",
  tenancyContext: "/api/tenancy/context",
} as const;

export type BackendApiPath =
  (typeof BACKEND_API_PATHS)[keyof typeof BACKEND_API_PATHS];

function assertServerOnly() {
  if (typeof window !== "undefined") {
    throw new Error(
      "backend-client yalnızca sunucu tarafında kullanılabilir."
    );
  }
}

export function getBackendApiBaseUrl(): URL {
  assertServerOnly();

  const rawBaseUrl = process.env.BACKEND_API_BASE_URL?.trim();
  if (!rawBaseUrl) {
    throw new BackendConfigurationError(
      "BACKEND_API_BASE_URL ortam değişkeni tanımlı değil."
    );
  }

  let parsed: URL;
  try {
    parsed = new URL(rawBaseUrl);
  } catch {
    throw new BackendConfigurationError(
      "BACKEND_API_BASE_URL geçerli bir URL değil."
    );
  }

  if (parsed.protocol !== "http:" && parsed.protocol !== "https:") {
    throw new BackendConfigurationError(
      "BACKEND_API_BASE_URL yalnızca http veya https protokolünü destekler."
    );
  }

  if (parsed.username || parsed.password) {
    throw new BackendConfigurationError(
      "BACKEND_API_BASE_URL içinde kimlik bilgisi bulunmamalıdır."
    );
  }

  return parsed;
}

function buildBackendUrl(path: BackendApiPath): string {
  const baseUrl = getBackendApiBaseUrl();
  const normalizedBasePath = baseUrl.pathname.replace(/\/+$/, "");
  return `${baseUrl.origin}${normalizedBasePath}${path}`;
}

export interface BackendFetchOptions {
  method?: "GET" | "POST" | "PUT" | "PATCH" | "DELETE";
  body?: unknown;
  accessToken?: string;
  tenantId?: string;
  signal?: AbortSignal;
}

export interface BackendJsonResult<T = unknown> {
  status: number;
  data: T;
}

export async function backendFetchJson<T = unknown>(
  path: BackendApiPath,
  options: BackendFetchOptions = {}
): Promise<BackendJsonResult<T>> {
  assertServerOnly();

  const url = buildBackendUrl(path);
  const headers = new Headers({
    Accept: "application/json",
  });

  if (options.body !== undefined) {
    headers.set("Content-Type", "application/json");
  }

  if (options.accessToken) {
    headers.set("Authorization", `Bearer ${options.accessToken}`);
  }

  if (options.tenantId) {
    headers.set("X-Tenant-Id", options.tenantId);
  }

  let response: Response;
  try {
    response = await fetch(url, {
      method: options.method ?? "GET",
      headers,
      body: options.body !== undefined ? JSON.stringify(options.body) : undefined,
      cache: "no-store",
      signal: options.signal,
    });
  } catch {
    throw new BackendUnavailableError();
  }

  if (!response.ok) {
    throw await parseBackendProblemDetails(response);
  }

  if (response.status === 204) {
    return { status: response.status, data: undefined as T };
  }

  let data: T;
  try {
    data = (await response.json()) as T;
  } catch {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçersiz yanıt alındı."
    );
  }

  return {
    status: response.status,
    data,
  };
}
