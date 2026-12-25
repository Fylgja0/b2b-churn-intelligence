import "server-only";

import {
  BackendConfigurationError,
  BackendUnavailableError,
  parseBackendProblemDetails,
} from "@/lib/api/backend-errors";

const UUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const NIL_UUID = "00000000-0000-0000-0000-000000000000";

export const BACKEND_API_PATHS = {
  authConfig: "/api/auth/config",
  authLogin: "/api/auth/login",
  authRegister: "/api/auth/register",
  authRefresh: "/api/auth/refresh",
  authActivity: "/api/auth/activity",
  authLogout: "/api/auth/logout",
  authLogoutAll: "/api/auth/logout-all",
  authForgotPassword: "/api/auth/forgot-password",
  authResetPassword: "/api/auth/reset-password",
  authMe: "/api/auth/me",
  tenants: "/api/tenants",
  tenancyContext: "/api/tenancy/context",
  tenancyMembers: "/api/tenancy/members",
  accounts: "/api/accounts",
  subscriptions: "/api/subscriptions",
  dataImportsPreview: "/api/data-imports/preview",
  dataImportsApply: "/api/data-imports/apply",
  dashboardSummary: "/api/dashboard/summary",
  predictionRuns: "/api/prediction-runs",
  historicalCohortPreview: "/api/prediction-runs/historical-cohort/preview",
  historicalSimulation: "/api/prediction-runs/historical-simulation",
  historicalDemoPreview: "/api/prediction-runs/historical-demo/preview",
  historicalDemo: "/api/prediction-runs/historical-demo",
  modelVersions: "/api/model-versions",
} as const;

export type StaticBackendApiPath =
  (typeof BACKEND_API_PATHS)[keyof typeof BACKEND_API_PATHS];
export type AccountDetailBackendPath = `/api/accounts/${string}`;
export type SubscriptionDetailBackendPath = `/api/subscriptions/${string}`;
export type PredictionRunDetailBackendPath = `/api/prediction-runs/${string}`;
export type ModelVersionDetailBackendPath = `/api/model-versions/${string}`;
export type PredictionRunPredictionsBackendPath =
  `/api/prediction-runs/${string}/predictions`;
export type PredictionRunPredictionDetailBackendPath =
  `/api/prediction-runs/${string}/predictions/${string}`;
export type PredictionRunPredictionOutcomeBackendPath =
  `/api/prediction-runs/${string}/predictions/${string}/outcome`;
export type PredictionRunRecommendationsBackendPath =
  `/api/prediction-runs/${string}/recommendations`;
export type PredictionRunRecommendationsGenerateBackendPath =
  `/api/prediction-runs/${string}/recommendations/generate`;
export type PredictionRunRecommendationsPreviewBackendPath =
  `/api/prediction-runs/${string}/recommendations/preview`;
export type PredictionRunRecommendationDetailBackendPath =
  `/api/prediction-runs/${string}/recommendations/${string}`;
export type PredictionRunRecommendationAssigneeBackendPath =
  `/api/prediction-runs/${string}/recommendations/${string}/assignee`;
export type PredictionRunRecommendationStatusBackendPath =
  `/api/prediction-runs/${string}/recommendations/${string}/status`;
export type PredictionRunRecommendationEventsBackendPath =
  `/api/prediction-runs/${string}/recommendations/${string}/events`;
export type TenancyMemberBackendPath = `/api/tenancy/members/${string}`;
export type TenancyMemberRoleBackendPath =
  `/api/tenancy/members/${string}/role`;

export type BackendApiPath =
  | StaticBackendApiPath
  | AccountDetailBackendPath
  | SubscriptionDetailBackendPath
  | PredictionRunDetailBackendPath
  | ModelVersionDetailBackendPath
  | PredictionRunPredictionsBackendPath
  | PredictionRunPredictionDetailBackendPath
  | PredictionRunPredictionOutcomeBackendPath
  | PredictionRunRecommendationsBackendPath
  | PredictionRunRecommendationsGenerateBackendPath
  | PredictionRunRecommendationsPreviewBackendPath
  | PredictionRunRecommendationDetailBackendPath
  | PredictionRunRecommendationAssigneeBackendPath
  | PredictionRunRecommendationStatusBackendPath
  | PredictionRunRecommendationEventsBackendPath
  | TenancyMemberBackendPath
  | TenancyMemberRoleBackendPath;

const STATIC_BACKEND_PATH_SET = new Set<string>(
  Object.values(BACKEND_API_PATHS)
);
const DETAIL_BACKEND_PATH_PATTERN =
  /^\/api\/(?:accounts|subscriptions|prediction-runs|model-versions)\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})$/i;
const TENANCY_MEMBER_BACKEND_PATH_PATTERN =
  /^\/api\/tenancy\/members\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})(?:\/role)?$/i;
const PREDICTION_RUN_PREDICTIONS_BACKEND_PATH_PATTERN =
  /^\/api\/prediction-runs\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\/predictions$/i;
const PREDICTION_RUN_PREDICTION_SUBPATH_PATTERN =
  /^\/api\/prediction-runs\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\/predictions\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})(?:\/outcome)?$/i;
const PREDICTION_RUN_RECOMMENDATIONS_BACKEND_PATH_PATTERN =
  /^\/api\/prediction-runs\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\/recommendations(?:\/(?:generate|preview))?$/i;
const PREDICTION_RUN_RECOMMENDATION_SUBPATH_PATTERN =
  /^\/api\/prediction-runs\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\/recommendations\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})(?:\/(?:assignee|status|events))?$/i;

function assertValidResourceId(id: string): string {
  const trimmed = id.trim();
  if (!UUID_PATTERN.test(trimmed) || trimmed.toLowerCase() === NIL_UUID) {
    throw new Error("Geçersiz kaynak UUID kimliği.");
  }
  return trimmed;
}

export function buildAccountDetailPath(id: string): AccountDetailBackendPath {
  return `/api/accounts/${assertValidResourceId(id)}`;
}

export function buildSubscriptionDetailPath(
  id: string
): SubscriptionDetailBackendPath {
  return `/api/subscriptions/${assertValidResourceId(id)}`;
}

export function buildPredictionRunDetailPath(
  id: string
): PredictionRunDetailBackendPath {
  return `/api/prediction-runs/${assertValidResourceId(id)}`;
}

export function buildModelVersionDetailPath(
  id: string
): ModelVersionDetailBackendPath {
  return `/api/model-versions/${assertValidResourceId(id)}`;
}

export function buildPredictionRunPredictionsPath(
  id: string
): PredictionRunPredictionsBackendPath {
  return `/api/prediction-runs/${assertValidResourceId(id)}/predictions`;
}

export function buildPredictionRunPredictionDetailPath(
  runId: string,
  predictionId: string
): PredictionRunPredictionDetailBackendPath {
  return `/api/prediction-runs/${assertValidResourceId(runId)}/predictions/${assertValidResourceId(predictionId)}`;
}

export function buildPredictionRunPredictionOutcomePath(
  runId: string,
  predictionId: string
): PredictionRunPredictionOutcomeBackendPath {
  return `/api/prediction-runs/${assertValidResourceId(runId)}/predictions/${assertValidResourceId(predictionId)}/outcome`;
}

export function buildPredictionRunRecommendationsPath(
  runId: string
): PredictionRunRecommendationsBackendPath {
  return `/api/prediction-runs/${assertValidResourceId(runId)}/recommendations`;
}

export function buildPredictionRunRecommendationsGeneratePath(
  runId: string
): PredictionRunRecommendationsGenerateBackendPath {
  return `/api/prediction-runs/${assertValidResourceId(runId)}/recommendations/generate`;
}

export function buildPredictionRunRecommendationsPreviewPath(
  runId: string
): PredictionRunRecommendationsPreviewBackendPath {
  return `/api/prediction-runs/${assertValidResourceId(runId)}/recommendations/preview`;
}

export function buildPredictionRunRecommendationDetailPath(
  runId: string,
  recommendationId: string
): PredictionRunRecommendationDetailBackendPath {
  return `/api/prediction-runs/${assertValidResourceId(runId)}/recommendations/${assertValidResourceId(recommendationId)}`;
}

export function buildPredictionRunRecommendationAssigneePath(
  runId: string,
  recommendationId: string
): PredictionRunRecommendationAssigneeBackendPath {
  return `/api/prediction-runs/${assertValidResourceId(runId)}/recommendations/${assertValidResourceId(recommendationId)}/assignee`;
}

export function buildPredictionRunRecommendationStatusPath(
  runId: string,
  recommendationId: string
): PredictionRunRecommendationStatusBackendPath {
  return `/api/prediction-runs/${assertValidResourceId(runId)}/recommendations/${assertValidResourceId(recommendationId)}/status`;
}

export function buildPredictionRunRecommendationEventsPath(
  runId: string,
  recommendationId: string
): PredictionRunRecommendationEventsBackendPath {
  return `/api/prediction-runs/${assertValidResourceId(runId)}/recommendations/${assertValidResourceId(recommendationId)}/events`;
}

export function buildTenancyMemberPath(
  userId: string
): TenancyMemberBackendPath {
  return `/api/tenancy/members/${assertValidResourceId(userId)}`;
}

export function buildTenancyMemberRolePath(
  userId: string
): TenancyMemberRoleBackendPath {
  return `/api/tenancy/members/${assertValidResourceId(userId)}/role`;
}

function isNonNilMatch(match: RegExpExecArray | null, groupCount: number): boolean {
  if (!match) {
    return false;
  }

  for (let i = 1; i <= groupCount; i++) {
    if (!match[i] || match[i].toLowerCase() === NIL_UUID) {
      return false;
    }
  }

  return true;
}

function assertAllowedBackendPath(path: BackendApiPath): void {
  if (STATIC_BACKEND_PATH_SET.has(path)) {
    return;
  }

  if (isNonNilMatch(DETAIL_BACKEND_PATH_PATTERN.exec(path), 1)) {
    return;
  }

  if (isNonNilMatch(TENANCY_MEMBER_BACKEND_PATH_PATTERN.exec(path), 1)) {
    return;
  }

  if (isNonNilMatch(PREDICTION_RUN_PREDICTIONS_BACKEND_PATH_PATTERN.exec(path), 1)) {
    return;
  }

  if (isNonNilMatch(PREDICTION_RUN_PREDICTION_SUBPATH_PATTERN.exec(path), 2)) {
    return;
  }

  if (isNonNilMatch(PREDICTION_RUN_RECOMMENDATIONS_BACKEND_PATH_PATTERN.exec(path), 1)) {
    return;
  }

  if (isNonNilMatch(PREDICTION_RUN_RECOMMENDATION_SUBPATH_PATTERN.exec(path), 2)) {
    return;
  }

  throw new BackendConfigurationError(
    "İzin verilmeyen backend API yolu engellendi."
  );
}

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

export type BackendQueryParams = Record<
  string,
  string | number | undefined | null
>;

function buildBackendUrl(
  path: BackendApiPath,
  query?: BackendQueryParams
): string {
  assertAllowedBackendPath(path);
  const baseUrl = getBackendApiBaseUrl();
  const normalizedBasePath = baseUrl.pathname.replace(/\/+$/, "");
  const url = new URL(`${baseUrl.origin}${normalizedBasePath}${path}`);

  if (query) {
    for (const [key, value] of Object.entries(query)) {
      if (value === undefined || value === null) {
        continue;
      }
      const stringValue = String(value).trim();
      if (stringValue.length > 0) {
        url.searchParams.set(key, stringValue);
      }
    }
  }

  return url.toString();
}

export const DEFAULT_BACKEND_TIMEOUT_MS = 30_000;

export const BACKEND_TIMEOUT_ERROR_MESSAGE =
  "Uygulama servisi zamanında yanıt vermedi. Lütfen tekrar deneyin.";

export interface BackendFetchOptions {
  method?: "GET" | "POST" | "PUT" | "PATCH" | "DELETE";
  body?: unknown;
  query?: BackendQueryParams;
  accessToken?: string;
  tenantId?: string;
  clientIp?: string;
  idempotencyKey?: string;
  signal?: AbortSignal;
  timeoutMs?: number;
}

export interface BackendMultipartFetchOptions {
  formData: FormData;
  accessToken?: string;
  tenantId?: string;
  signal?: AbortSignal;
  timeoutMs?: number;
}

export interface BackendJsonResult<T = unknown> {
  status: number;
  data: T;
}

export { extractIncomingClientIp } from "@/lib/api/client-ip";

export async function backendFetchJson<T = unknown>(
  path: BackendApiPath,
  options: BackendFetchOptions = {}
): Promise<BackendJsonResult<T>> {
  const headers = new Headers({
    Accept: "application/json",
  });

  if (options.body !== undefined) {
    headers.set("Content-Type", "application/json");
  }

  const bffSecret = process.env.BFF_TRUSTED_CLIENT_IP_SECRET?.trim();
  if (bffSecret && options.clientIp?.trim()) {
    headers.set("X-Churn-Client-Ip", options.clientIp.trim());
    headers.set("X-Churn-Bff-Secret", bffSecret);
  }

  if (options.idempotencyKey?.trim()) {
    headers.set("X-Idempotency-Key", options.idempotencyKey.trim());
  }

  return executeBackendFetch<T>(path, {
    method: options.method ?? "GET",
    headers,
    body: options.body !== undefined ? JSON.stringify(options.body) : undefined,
    query: options.query,
    accessToken: options.accessToken,
    tenantId: options.tenantId,
    signal: options.signal,
    timeoutMs: options.timeoutMs,
  });
}

export async function backendFetchMultipart<T = unknown>(
  path: BackendApiPath,
  options: BackendMultipartFetchOptions
): Promise<BackendJsonResult<T>> {
  const headers = new Headers({
    Accept: "application/json",
  });

  // Do NOT set Content-Type for FormData; let fetch runtime generate the multipart boundary.
  return executeBackendFetch<T>(path, {
    method: "POST",
    headers,
    body: options.formData,
    accessToken: options.accessToken,
    tenantId: options.tenantId,
    signal: options.signal,
    timeoutMs: options.timeoutMs,
  });
}

async function executeBackendFetch<T>(
  path: BackendApiPath,
  options: {
    method: "GET" | "POST" | "PUT" | "PATCH" | "DELETE";
    headers: Headers;
    body?: BodyInit;
    query?: BackendQueryParams;
    accessToken?: string;
    tenantId?: string;
    signal?: AbortSignal;
    timeoutMs?: number;
  }
): Promise<BackendJsonResult<T>> {
  assertServerOnly();

  const url = buildBackendUrl(path, options.query);
  const { headers } = options;

  if (options.accessToken) {
    headers.set("Authorization", `Bearer ${options.accessToken}`);
  }

  if (options.tenantId) {
    headers.set("X-Tenant-Id", options.tenantId);
  }

  const effectiveTimeoutMs =
    typeof options.timeoutMs === "number" &&
    Number.isFinite(options.timeoutMs) &&
    options.timeoutMs > 0
      ? options.timeoutMs
      : DEFAULT_BACKEND_TIMEOUT_MS;

  const controller = new AbortController();
  const callerSignal = options.signal;
  let didTimeout = false;
  let attachedCallerListener = false;

  const onCallerAbort = () => {
    controller.abort(callerSignal?.reason);
  };

  if (callerSignal) {
    if (callerSignal.aborted) {
      controller.abort(callerSignal.reason);
    } else {
      callerSignal.addEventListener("abort", onCallerAbort, { once: true });
      attachedCallerListener = true;
    }
  }

  const timeoutId = controller.signal.aborted
    ? undefined
    : setTimeout(() => {
        didTimeout = true;
        controller.abort();
      }, effectiveTimeoutMs);

  const throwIfAbortedOrTimedOut = () => {
    if (didTimeout) {
      throw new BackendUnavailableError(BACKEND_TIMEOUT_ERROR_MESSAGE);
    }
    if (controller.signal.aborted) {
      throw new BackendUnavailableError();
    }
  };

  try {
    let response: Response;
    try {
      response = await fetch(url, {
        method: options.method,
        headers,
        body: options.body,
        cache: "no-store",
        signal: controller.signal,
      });
    } catch {
      if (didTimeout) {
        throw new BackendUnavailableError(BACKEND_TIMEOUT_ERROR_MESSAGE);
      }
      throw new BackendUnavailableError();
    }

    if (!response.ok) {
      throwIfAbortedOrTimedOut();
      const apiError = await parseBackendProblemDetails(response);
      throwIfAbortedOrTimedOut();
      throw apiError;
    }

    if (response.status === 204) {
      return { status: response.status, data: undefined as T };
    }

    let data: T;
    try {
      data = (await response.json()) as T;
    } catch {
      throwIfAbortedOrTimedOut();
      throw new BackendUnavailableError(
        "Uygulama servisinden geçersiz yanıt alındı."
      );
    }

    return {
      status: response.status,
      data,
    };
  } finally {
    if (timeoutId !== undefined) {
      clearTimeout(timeoutId);
    }
    if (callerSignal && attachedCallerListener) {
      callerSignal.removeEventListener("abort", onCallerAbort);
    }
  }
}
