import type { StatusTone } from "@/components/shared/status-badge";
import {
  historicalCohortSummaryDtoSchema,
  MAX_CHURN_PREDICTION_SEARCH_LENGTH,
  pagedChurnPredictionsResponseSchema,
  pagedPredictionRunsResponseSchema,
  predictionRunDtoSchema,
  predictionRunIdSchema,
} from "@/lib/validation/prediction-run-schemas";
import type {
  ChurnPredictionSortDirection,
  ChurnPredictionSortField,
  HistoricalCohortSummaryDto,
  ListChurnPredictionsParams,
  ListPredictionRunsParams,
  PagedChurnPredictionsResponse,
  PagedPredictionRunsResponse,
  PredictionRunDto,
} from "@/types/prediction-run";

export const SIMULATION_CLIENT_TIMEOUT_MS = 125_000;

export const PREDICTION_RUN_STATUS_FILTER_OPTIONS = [
  { value: "", label: "Tümü" },
  { value: "running", label: "Devam ediyor" },
  { value: "completed", label: "Tamamlandı" },
  { value: "failed", label: "Başarısız" },
] as const;

const integerFormatter = new Intl.NumberFormat("tr-TR");
const dateTimeFormatter = new Intl.DateTimeFormat("tr-TR", {
  dateStyle: "medium",
  timeStyle: "short",
});

export function formatInteger(value: number): string {
  return integerFormatter.format(value);
}

export function formatIsoDateToDisplay(isoDate: string): string {
  const parts = isoDate.split("-");
  if (parts.length !== 3) {
    return isoDate;
  }

  const [year, month, day] = parts;
  return `${day}.${month}.${year}`;
}

export function formatDateTimeToDisplay(isoDateTime: string): string {
  const parsed = new Date(isoDateTime);
  if (Number.isNaN(parsed.getTime())) {
    return isoDateTime;
  }

  return dateTimeFormatter.format(parsed);
}

export function getPredictionRunStatusMeta(status: string): {
  label: string;
  tone: StatusTone;
} {
  switch (status.trim().toLowerCase()) {
    case "pending":
      return { label: "Bekliyor", tone: "neutral" };
    case "running":
      return { label: "Devam ediyor", tone: "info" };
    case "completed":
      return { label: "Tamamlandı", tone: "success" };
    case "failed":
      return { label: "Başarısız", tone: "danger" };
    default:
      return { label: "Bilinmeyen Durum", tone: "neutral" };
  }
}

export function formatPredictionRunType(runType: string): string {
  switch (runType.trim().toLowerCase()) {
    case "historical_simulation":
      return "Tarihsel Simülasyon";
    case "historical_demo":
      return "Tarihsel Demo";
    default:
      return "Diğer Çalıştırma";
  }
}

export function getModelValidationStatusMeta(validationStatus: string): {
  label: string;
  tone: StatusTone;
} {
  switch (validationStatus.trim()) {
    case "validated":
      return { label: "Doğrulanmış", tone: "success" };
    case "prototype_historical_demo_candidate":
      return { label: "Tarihsel Prototip", tone: "warning" };
    default:
      return { label: "Doğrulanmamış", tone: "neutral" };
  }
}

function isExactJsonContentType(response: Response): boolean {
  const rawContentType = response.headers.get("content-type") ?? "";
  const mediaType = rawContentType.split(";", 1)[0]?.trim().toLowerCase() ?? "";
  return mediaType === "application/json";
}

export function isAbortError(error: unknown): boolean {
  if (typeof error !== "object" || error === null) {
    return false;
  }

  return (error as { name?: unknown }).name === "AbortError";
}

function buildPredictionRunsQueryUrl(params: ListPredictionRunsParams): string {
  const searchParams = new URLSearchParams({
    page: String(params.page ?? 1),
    pageSize: String(params.pageSize ?? 20),
  });

  if (params.status) {
    searchParams.set("status", params.status);
  }

  if (params.runType) {
    searchParams.set("runType", params.runType);
  }

  if (params.modelVersionId) {
    searchParams.set("modelVersionId", params.modelVersionId);
  }

  return `/api/prediction-runs?${searchParams.toString()}`;
}

export type FetchPredictionRunsResult =
  | { status: "ok"; data: PagedPredictionRunsResponse }
  | { status: "unauthorized" }
  | { status: "error"; message: string };

export async function fetchPredictionRunsRequest(
  params: ListPredictionRunsParams,
  signal: AbortSignal
): Promise<FetchPredictionRunsResult> {
  let response: Response;
  try {
    response = await fetch(buildPredictionRunsQueryUrl(params), {
      method: "GET",
      credentials: "same-origin",
      cache: "no-store",
      signal,
    });
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return {
      status: "error",
      message:
        "Sunucu ile bağlantı kurulamadı. İnternet bağlantınızı kontrol edip tekrar deneyin.",
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (!response.ok) {
    if (response.status === 400) {
      return {
        status: "error",
        message:
          "Liste sorgu parametreleri geçersiz. Filtrelerinizi kontrol edip tekrar deneyin.",
      };
    }

    if (response.status === 403) {
      return {
        status: "error",
        message: "Tahmin çalıştırmalarını görüntüleme yetkiniz bulunmuyor.",
      };
    }

    if (response.status === 429) {
      return {
        status: "error",
        message:
          "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.",
      };
    }

    return {
      status: "error",
      message:
        "Uygulama servisine şu anda ulaşılamıyor. Lütfen daha sonra tekrar deneyin.",
    };
  }

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen çalıştırma listesi yanıtı alınamadı.",
    };
  }

  let payload: unknown;
  try {
    payload = await response.json();
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return {
      status: "error",
      message: "Çalıştırma listesi yanıtı okunamadı. Lütfen tekrar deneyin.",
    };
  }

  const parsed = pagedPredictionRunsResponseSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message:
        "Çalıştırma listesi doğrulanamadı. Lütfen daha sonra tekrar deneyin.",
    };
  }

  return { status: "ok", data: parsed.data };
}

export type FetchHistoricalCohortPreviewResult =
  | { status: "ok"; summary: HistoricalCohortSummaryDto }
  | { status: "unauthorized" }
  | { status: "no-active-model"; message: string }
  | { status: "active-model-not-validated"; message: string }
  | { status: "multiple-active-models"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export type FetchHistoricalDemoPreviewResult =
  | { status: "ok"; summary: HistoricalCohortSummaryDto }
  | { status: "unauthorized" }
  | { status: "demo-unavailable"; message: string }
  | { status: "multiple-demo-candidates"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

async function tryReadProblemTitle(response: Response): Promise<string | null> {
  try {
    const json: unknown = await response.json();
    if (
      json &&
      typeof json === "object" &&
      !Array.isArray(json) &&
      typeof (json as Record<string, unknown>).title === "string"
    ) {
      return ((json as Record<string, unknown>).title as string).trim();
    }
  } catch {
    return null;
  }

  return null;
}

export async function fetchHistoricalCohortPreviewRequest(
  signal: AbortSignal
): Promise<FetchHistoricalCohortPreviewResult> {
  let response: Response;
  try {
    response = await fetch("/api/prediction-runs/historical-cohort/preview", {
      method: "GET",
      credentials: "same-origin",
      cache: "no-store",
      signal,
    });
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return {
      status: "error",
      message:
        "Kohort önizlemesi alınırken sunucu ile bağlantı kurulamadı. Lütfen tekrar deneyin.",
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (response.status === 403) {
    return {
      status: "forbidden",
      message: "Tarihsel kohort önizlemesini görüntüleme yetkiniz bulunmuyor.",
    };
  }

  if (response.status === 404) {
    return {
      status: "no-active-model",
      message:
        "Aktif ve doğrulanmış bir model sürümü bulunamadı.",
    };
  }

  if (response.status === 409) {
    const problemTitle = await tryReadProblemTitle(response);
    if (problemTitle?.toLowerCase().includes("not validated")) {
      return {
        status: "active-model-not-validated",
        message:
          "Aktif model sürümü henüz üretim doğrulamasından geçmediği için standart tarihsel simülasyon çalıştırılamaz.",
      };
    }

    return {
      status: "multiple-active-models",
      message:
        "Birden fazla aktif model sürümü tespit edildi. Kohort önizlemesi ve simülasyon için yalnızca tek bir aktif model sürümü tanımlı olmalıdır.",
    };
  }

  if (response.status === 429) {
    return {
      status: "error",
      message:
        "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.",
    };
  }

  if (!response.ok) {
    return {
      status: "error",
      message:
        "Tarihsel kohort önizlemesi şu anda hazırlanamadı. Lütfen daha sonra tekrar deneyin.",
    };
  }

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen kohort önizleme yanıtı alınamadı.",
    };
  }

  let payload: unknown;
  try {
    payload = await response.json();
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return {
      status: "error",
      message: "Kohort önizleme yanıtı okunamadı. Lütfen tekrar deneyin.",
    };
  }

  const parsed = historicalCohortSummaryDtoSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message:
        "Kohort önizleme verisi doğrulanamadı. Lütfen daha sonra tekrar deneyin.",
    };
  }

  return { status: "ok", summary: parsed.data };
}

export async function fetchHistoricalDemoPreviewRequest(
  signal: AbortSignal
): Promise<FetchHistoricalDemoPreviewResult> {
  let response: Response;
  try {
    response = await fetch("/api/prediction-runs/historical-demo/preview", {
      method: "GET",
      credentials: "same-origin",
      cache: "no-store",
      signal,
    });
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return {
      status: "error",
      message:
        "Tarihsel demo önizlemesi alınırken sunucu ile bağlantı kurulamadı.",
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (response.status === 403) {
    return {
      status: "forbidden",
      message: "Tarihsel demo önizlemesini görüntüleme yetkiniz bulunmuyor.",
    };
  }

  if (response.status === 404) {
    return {
      status: "demo-unavailable",
      message:
        "Tarihsel prototip demo modu etkin değil veya uygun pasif prototip model adayı bulunamadı.",
    };
  }

  if (response.status === 409) {
    return {
      status: "multiple-demo-candidates",
      message:
        "Birden fazla pasif tarihsel prototip demo adayı tespit edildi. Demo modu için yalnızca tek bir aday model bulunmalıdır.",
    };
  }

  if (response.status === 429) {
    return {
      status: "error",
      message:
        "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.",
    };
  }

  if (!response.ok) {
    return {
      status: "error",
      message:
        "Tarihsel demo önizlemesi şu anda hazırlanamadı. Lütfen daha sonra tekrar deneyin.",
    };
  }

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen tarihsel demo önizleme yanıtı alınamadı.",
    };
  }

  let payload: unknown;
  try {
    payload = await response.json();
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return {
      status: "error",
      message: "Tarihsel demo önizleme yanıtı okunamadı. Lütfen tekrar deneyin.",
    };
  }

  const parsed = historicalCohortSummaryDtoSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message:
        "Tarihsel demo önizleme verisi doğrulanamadı. Lütfen daha sonra tekrar deneyin.",
    };
  }

  return { status: "ok", summary: parsed.data };
}

export type ExecuteHistoricalSimulationResult =
  | { status: "ok"; run: PredictionRunDto }
  | { status: "unauthorized" }
  | { status: "forbidden"; message: string }
  | { status: "no-active-model"; message: string }
  | { status: "multiple-active-models"; message: string }
  | { status: "timeout-or-unavailable"; message: string }
  | { status: "error"; message: string };

const SIMULATION_TIMEOUT_GUIDANCE =
  "İstek zaman aşımına uğradı veya servis yanıt vermedi. Çalıştırmanın arka planda oluşup oluşmadığını kontrol etmek için çalıştırma geçmişini yenileyin; durum netleşmeden işlemi tekrar başlatmayın.";

async function executeHistoricalRunRequest(
  endpoint:
    | "/api/prediction-runs/historical-simulation"
    | "/api/prediction-runs/historical-demo",
  isDemo: boolean,
  callerSignal?: AbortSignal
): Promise<ExecuteHistoricalSimulationResult> {
  const controller = new AbortController();
  let didTimeout = false;
  let attachedListener = false;

  const onCallerAbort = () => {
    controller.abort(callerSignal?.reason);
  };

  if (callerSignal) {
    if (callerSignal.aborted) {
      controller.abort(callerSignal.reason);
    } else {
      callerSignal.addEventListener("abort", onCallerAbort, { once: true });
      attachedListener = true;
    }
  }

  const timeoutId = controller.signal.aborted
    ? undefined
    : setTimeout(() => {
        didTimeout = true;
        controller.abort();
      }, SIMULATION_CLIENT_TIMEOUT_MS);

  const actionLabel = isDemo ? "Tarihsel demo" : "Tarihsel simülasyon";

  try {
    let response: Response;
    try {
      response = await fetch(endpoint, {
        method: "POST",
        credentials: "same-origin",
        cache: "no-store",
        signal: controller.signal,
      });
    } catch (error) {
      if (didTimeout) {
        return {
          status: "timeout-or-unavailable",
          message: SIMULATION_TIMEOUT_GUIDANCE,
        };
      }

      if (callerSignal?.aborted || isAbortError(error)) {
        throw error;
      }

      return {
        status: "timeout-or-unavailable",
        message: SIMULATION_TIMEOUT_GUIDANCE,
      };
    }

    if (response.status === 401) {
      return { status: "unauthorized" };
    }

    if (response.status === 403) {
      return {
        status: "forbidden",
        message: `${actionLabel} başlatma yetkiniz bulunmuyor veya güvenlik doğrulaması başarısız oldu.`,
      };
    }

    if (response.status === 404) {
      return {
        status: "no-active-model",
        message: isDemo
          ? "Tarihsel demo modu etkin değil veya uygun prototip model adayı bulunamadı."
          : "Aktif ve doğrulanmış bir model sürümü bulunamadığı için simülasyon başlatılamadı.",
      };
    }

    if (response.status === 409) {
      return {
        status: "multiple-active-models",
        message: isDemo
          ? "Birden fazla prototip demo adayı bulunduğu için demo çalıştırılamadı."
          : "Aktif model doğrulanmamış veya birden fazla aktif model sürümü bulunduğu için simülasyon başlatılamadı.",
      };
    }

    if (response.status === 429) {
      return {
        status: "error",
        message:
          "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.",
      };
    }

    if (response.status === 503) {
      return {
        status: "timeout-or-unavailable",
        message: SIMULATION_TIMEOUT_GUIDANCE,
      };
    }

    if (!response.ok) {
      return {
        status: "error",
        message: `${actionLabel} başlatılamadı. Lütfen çalıştırma geçmişini kontrol edip daha sonra tekrar deneyin.`,
      };
    }

    if (response.status !== 201 || !isExactJsonContentType(response)) {
      return {
        status: "error",
        message: "Sunucudan beklenen çalıştırma yanıtı alınamadı.",
      };
    }

    let payload: unknown;
    try {
      payload = await response.json();
    } catch (error) {
      if (didTimeout) {
        return {
          status: "timeout-or-unavailable",
          message: SIMULATION_TIMEOUT_GUIDANCE,
        };
      }

      if (callerSignal?.aborted || isAbortError(error)) {
        throw error;
      }

      return {
        status: "error",
        message:
          "Çalıştırma yanıtı okunamadı. Çalıştırma geçmişini yenileyerek durumu kontrol edin.",
      };
    }

    const parsed = predictionRunDtoSchema.safeParse(payload);
    if (!parsed.success) {
      return {
        status: "error",
        message:
          "Çalıştırma yanıtı doğrulanamadı. Çalıştırma geçmişini yenileyerek durumu kontrol edin.",
      };
    }

    return { status: "ok", run: parsed.data };
  } finally {
    if (timeoutId !== undefined) {
      clearTimeout(timeoutId);
    }
    if (callerSignal && attachedListener) {
      callerSignal.removeEventListener("abort", onCallerAbort);
    }
  }
}

export function executeHistoricalSimulationRequest(
  callerSignal?: AbortSignal
): Promise<ExecuteHistoricalSimulationResult> {
  return executeHistoricalRunRequest(
    "/api/prediction-runs/historical-simulation",
    false,
    callerSignal
  );
}

export function executeHistoricalDemoRequest(
  callerSignal?: AbortSignal
): Promise<ExecuteHistoricalSimulationResult> {
  return executeHistoricalRunRequest(
    "/api/prediction-runs/historical-demo",
    true,
    callerSignal
  );
}

export function isHistoricalDemoPredictionRun(run: PredictionRunDto): boolean {
  return (
    run.runType.trim().toLowerCase() === "historical_demo" ||
    run.modelVersion.validationStatus.trim() ===
      "prototype_historical_demo_candidate"
  );
}

export function shouldShowDemoInterventionPreviewShortcut(
  run: PredictionRunDto | null | undefined
): boolean {
  if (!run) {
    return false;
  }

  return (
    run.runType.trim().toLowerCase() === "historical_demo" &&
    run.status.trim().toLowerCase() === "completed" &&
    run.totalScored > 0
  );
}

export function buildDemoInterventionPreviewHref(runId: string): string {
  return `/interventions?runId=${encodeURIComponent(runId)}`;
}

const GENERIC_PREDICTION_RUN_ERROR_MESSAGE =
  "Çalıştırma sırasında bir hata oluştu. Teknik ayrıntılar güvenlik nedeniyle gizlenmiştir.";

const UNSAFE_ERROR_MESSAGE_PATTERNS: readonly RegExp[] = [
  /[\r\n]/,
  /\b(?:exception|traceback|stack\s*trace|inner\s*exception)\b/i,
  /\bat\s+[A-Z_a-z0-9.]+\(/,
  /(?:\/[a-zA-Z0-9._-]+){2,}/,
  /[a-zA-Z]:\\/,
  /\.(?:cs|py|ts|tsx|js|joblib|dll|sql)\b/i,
  /\b(?:https?:\/\/|localhost|127\.0\.0\.1|bearer\s+|npgsql|postgres|select\s+|insert\s+|update\s+|delete\s+|sha-?256|connection\s*string)\b/i,
  /(?:host|password|pwd|token|secret)\s*=/i,
];

export function sanitizePredictionRunErrorMessage(
  errorMessage: string | null
): string | null {
  if (errorMessage === null) {
    return null;
  }

  const trimmed = errorMessage.trim();
  if (trimmed.length === 0) {
    return null;
  }

  if (trimmed.length > 200) {
    return GENERIC_PREDICTION_RUN_ERROR_MESSAGE;
  }

  for (const pattern of UNSAFE_ERROR_MESSAGE_PATTERNS) {
    if (pattern.test(trimmed)) {
      return GENERIC_PREDICTION_RUN_ERROR_MESSAGE;
    }
  }

  return trimmed;
}

export type FetchPredictionRunDetailResult =
  | { status: "ok"; run: PredictionRunDto }
  | { status: "unauthorized" }
  | { status: "not-found"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export async function fetchPredictionRunDetailRequest(
  runId: string,
  signal: AbortSignal
): Promise<FetchPredictionRunDetailResult> {
  const parsedId = predictionRunIdSchema.safeParse(runId);
  if (!parsedId.success) {
    return {
      status: "not-found",
      message: "Geçersiz tahmin çalıştırması kimliği.",
    };
  }

  let response: Response;
  try {
    response = await fetch(
      `/api/prediction-runs/${encodeURIComponent(parsedId.data)}`,
      {
        method: "GET",
        credentials: "same-origin",
        cache: "no-store",
        signal,
      }
    );
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return {
      status: "error",
      message:
        "Sunucu ile bağlantı kurulamadı. İnternet bağlantınızı kontrol edip tekrar deneyin.",
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (response.status === 403) {
    return {
      status: "forbidden",
      message: "Bu tahmin çalıştırmasını görüntüleme yetkiniz bulunmuyor.",
    };
  }

  if (response.status === 404) {
    return {
      status: "not-found",
      message:
        "Tahmin çalıştırması bulunamadı veya aktif çalışma alanınıza ait değil.",
    };
  }

  if (!response.ok) {
    if (response.status === 429) {
      return {
        status: "error",
        message:
          "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.",
      };
    }

    return {
      status: "error",
      message:
        "Uygulama servisine şu anda ulaşılamıyor. Lütfen daha sonra tekrar deneyin.",
    };
  }

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen çalıştırma detayı yanıtı alınamadı.",
    };
  }

  let payload: unknown;
  try {
    payload = await response.json();
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return {
      status: "error",
      message: "Sunucudan gelen çalıştırma detayı yanıtı okunamadı.",
    };
  }

  const parsed = predictionRunDtoSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Sunucudan gelen çalıştırma detayı beklenen biçimde değil.",
    };
  }

  return { status: "ok", run: parsed.data };
}

const probabilityPercentFormatter = new Intl.NumberFormat("tr-TR", {
  style: "percent",
  minimumFractionDigits: 1,
  maximumFractionDigits: 1,
});

const mrrAmountFormatter = new Intl.NumberFormat("tr-TR", {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
});

export function formatProbabilityPercent(probability: number): string {
  return probabilityPercentFormatter.format(probability);
}

export function formatMrrAmount(amount: number): string {
  return mrrAmountFormatter.format(amount);
}

export const CHURN_PREDICTION_SORT_BY_OPTIONS: readonly {
  value: ChurnPredictionSortField;
  label: string;
}[] = [
  { value: "rank", label: "Sıra" },
  { value: "churnProbability", label: "Kayıp Olasılığı" },
  { value: "mrr", label: "MRR" },
  { value: "scoredAt", label: "Skorlama Zamanı" },
];

export const CHURN_PREDICTION_SORT_DIRECTION_OPTIONS: readonly {
  value: ChurnPredictionSortDirection;
  label: string;
}[] = [
  { value: "asc", label: "Artan" },
  { value: "desc", label: "Azalan" },
];

export function getDefaultChurnPredictionSortDirection(
  sortBy: ChurnPredictionSortField
): ChurnPredictionSortDirection {
  return sortBy === "rank" ? "asc" : "desc";
}

export interface ChurnPredictionsQueryState {
  page: number;
  pageSize: number;
  search: string;
  minProbability: number | undefined;
  maxProbability: number | undefined;
  sortBy: ChurnPredictionSortField;
  sortDirection: ChurnPredictionSortDirection;
}

export function createDefaultChurnPredictionsQueryState(
  pageSize = 20
): ChurnPredictionsQueryState {
  return {
    page: 1,
    pageSize,
    search: "",
    minProbability: undefined,
    maxProbability: undefined,
    sortBy: "rank",
    sortDirection: "asc",
  };
}

export function applyChurnPredictionsFilter(
  state: ChurnPredictionsQueryState,
  filters: {
    search: string;
    minProbability: number | undefined;
    maxProbability: number | undefined;
  }
): ChurnPredictionsQueryState {
  return {
    ...state,
    page: 1,
    search: filters.search,
    minProbability: filters.minProbability,
    maxProbability: filters.maxProbability,
  };
}

export function applyChurnPredictionsSort(
  state: ChurnPredictionsQueryState,
  sortBy: ChurnPredictionSortField,
  sortDirection?: ChurnPredictionSortDirection
): ChurnPredictionsQueryState {
  return {
    ...state,
    page: 1,
    sortBy,
    sortDirection:
      sortDirection ?? getDefaultChurnPredictionSortDirection(sortBy),
  };
}

export function applyChurnPredictionsPage(
  state: ChurnPredictionsQueryState,
  nextPage: number
): ChurnPredictionsQueryState {
  if (!Number.isInteger(nextPage) || nextPage < 1) {
    return state;
  }

  return {
    ...state,
    page: nextPage,
  };
}

export function resetChurnPredictionsQueryState(
  pageSize = 20
): ChurnPredictionsQueryState {
  return createDefaultChurnPredictionsQueryState(pageSize);
}

export function hasActiveChurnPredictionFilters(
  state: Pick<
    ChurnPredictionsQueryState,
    "search" | "minProbability" | "maxProbability"
  >
): boolean {
  return (
    state.search.trim().length > 0 ||
    state.minProbability !== undefined ||
    state.maxProbability !== undefined
  );
}

export function hasNonDefaultChurnPredictionQuery(
  state: Pick<
    ChurnPredictionsQueryState,
    "search" | "minProbability" | "maxProbability" | "sortBy" | "sortDirection"
  >
): boolean {
  return (
    hasActiveChurnPredictionFilters(state) ||
    state.sortBy !== "rank" ||
    state.sortDirection !== "asc"
  );
}

const PERCENT_INPUT_PATTERN = /^-?(?:\d+(?:[.,]\d+)?|[.,]\d+)$/;

export type ParseProbabilityPercentResult =
  | { valid: true; value: number | undefined }
  | { valid: false; message: string };

export function parseProbabilityPercentInput(
  raw: string,
  fieldLabel: string
): ParseProbabilityPercentResult {
  const trimmed = raw.trim();
  if (trimmed.length === 0) {
    return { valid: true, value: undefined };
  }

  if (!PERCENT_INPUT_PATTERN.test(trimmed)) {
    return {
      valid: false,
      message: `${fieldLabel} 0 ile 100 arasında geçerli bir sayı olmalıdır.`,
    };
  }

  const normalized = trimmed.replace(",", ".");
  const parsedPercent = Number(normalized);
  if (!Number.isFinite(parsedPercent) || parsedPercent < 0 || parsedPercent > 100) {
    return {
      valid: false,
      message: `${fieldLabel} 0 ile 100 arasında olmalıdır.`,
    };
  }

  const probability = Number((parsedPercent / 100).toFixed(6));
  return { valid: true, value: probability };
}

export type ValidateChurnPredictionFilterDraftResult =
  | {
      valid: true;
      search: string;
      minProbability: number | undefined;
      maxProbability: number | undefined;
    }
  | {
      valid: false;
      message: string;
    };

export function validateChurnPredictionFilterDraft(draft: {
  search: string;
  minProbabilityPercent: string;
  maxProbabilityPercent: string;
}): ValidateChurnPredictionFilterDraftResult {
  const trimmedSearch = draft.search.trim();
  if (trimmedSearch.length > MAX_CHURN_PREDICTION_SEARCH_LENGTH) {
    return {
      valid: false,
      message: `Arama metni en fazla ${MAX_CHURN_PREDICTION_SEARCH_LENGTH} karakter olabilir.`,
    };
  }

  const parsedMin = parseProbabilityPercentInput(
    draft.minProbabilityPercent,
    "Minimum olasılık"
  );
  if (!parsedMin.valid) {
    return parsedMin;
  }

  const parsedMax = parseProbabilityPercentInput(
    draft.maxProbabilityPercent,
    "Maksimum olasılık"
  );
  if (!parsedMax.valid) {
    return parsedMax;
  }

  if (
    parsedMin.value !== undefined &&
    parsedMax.value !== undefined &&
    parsedMin.value > parsedMax.value
  ) {
    return {
      valid: false,
      message: "Minimum olasılık, maksimum olasılıktan büyük olamaz.",
    };
  }

  return {
    valid: true,
    search: trimmedSearch,
    minProbability: parsedMin.value,
    maxProbability: parsedMax.value,
  };
}

export function buildChurnPredictionsQueryUrl(
  runId: string,
  params: ListChurnPredictionsParams
): string {
  const searchParams = new URLSearchParams({
    page: String(params.page ?? 1),
    pageSize: String(params.pageSize ?? 20),
  });

  if (params.search && params.search.trim().length > 0) {
    searchParams.set("search", params.search.trim());
  }

  if (params.minProbability !== undefined) {
    searchParams.set("minProbability", String(params.minProbability));
  }

  if (params.maxProbability !== undefined) {
    searchParams.set("maxProbability", String(params.maxProbability));
  }

  if (params.sortBy) {
    searchParams.set("sortBy", params.sortBy);
  }

  if (params.sortDirection) {
    searchParams.set("sortDirection", params.sortDirection);
  }

  return `/api/prediction-runs/${encodeURIComponent(runId)}/predictions?${searchParams.toString()}`;
}

export type FetchChurnPredictionsByRunResult =
  | { status: "ok"; data: PagedChurnPredictionsResponse }
  | { status: "unauthorized" }
  | { status: "not-found"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export async function fetchChurnPredictionsByRunRequest(
  runId: string,
  params: ListChurnPredictionsParams,
  signal: AbortSignal
): Promise<FetchChurnPredictionsByRunResult> {
  const parsedId = predictionRunIdSchema.safeParse(runId);
  if (!parsedId.success) {
    return {
      status: "not-found",
      message: "Geçersiz tahmin çalıştırması kimliği.",
    };
  }

  const url = buildChurnPredictionsQueryUrl(parsedId.data, params);

  let response: Response;
  try {
    response = await fetch(url, {
      method: "GET",
      credentials: "same-origin",
      cache: "no-store",
      signal,
    });
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return {
      status: "error",
      message:
        "Sunucu ile bağlantı kurulamadı. İnternet bağlantınızı kontrol edip tekrar deneyin.",
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (response.status === 403) {
    return {
      status: "forbidden",
      message: "Bu çalıştırmanın tahmin sonuçlarını görüntüleme yetkiniz bulunmuyor.",
    };
  }

  if (response.status === 404) {
    return {
      status: "not-found",
      message:
        "Tahmin çalıştırması bulunamadı veya aktif çalışma alanınıza ait değil.",
    };
  }

  if (!response.ok) {
    if (response.status === 400) {
      return {
        status: "error",
        message: "Sonuç listesi sorgu parametreleri geçersiz.",
      };
    }

    if (response.status === 429) {
      return {
        status: "error",
        message:
          "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.",
      };
    }

    return {
      status: "error",
      message:
        "Uygulama servisine şu anda ulaşılamıyor. Lütfen daha sonra tekrar deneyin.",
    };
  }

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen tahmin sonuçları yanıtı alınamadı.",
    };
  }

  let payload: unknown;
  try {
    payload = await response.json();
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return {
      status: "error",
      message: "Sunucudan gelen tahmin sonuçları yanıtı okunamadı.",
    };
  }

  const parsed = pagedChurnPredictionsResponseSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Sunucudan gelen tahmin sonuçları beklenen biçimde değil.",
    };
  }

  return { status: "ok", data: parsed.data };
}
