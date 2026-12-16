import type { StatusTone } from "@/components/shared/status-badge";
import {
  fetchPredictionRunDetailRequest,
  fetchPredictionRunsRequest,
  isAbortError,
  isHistoricalDemoPredictionRun,
} from "@/features/prediction-runs/lib/prediction-run-api";
import {
  generateTopKRecommendationsResponseSchema,
  interventionEventDtoSchema,
  interventionRecommendationDtoSchema,
  pagedInterventionEventsResponseSchema,
  pagedInterventionRecommendationsResponseSchema,
  predictionIdSchema,
  predictionOutcomeDtoSchema,
  recommendationIdSchema,
} from "@/lib/validation/intervention-schemas";
import {
  churnPredictionDtoSchema,
  predictionRunIdSchema,
} from "@/lib/validation/prediction-run-schemas";
import type {
  CreateInterventionEventInput,
  CreatePredictionOutcomeInput,
  GenerateTopKRecommendationsResponseDto,
  InterventionEventDto,
  InterventionRecommendationDto,
  InterventionRecommendationStatus,
  InterventionUserEventChannel,
  InterventionUserEventType,
  ListInterventionEventsParams,
  ListInterventionRecommendationsParams,
  PagedInterventionEventsResponse,
  PagedInterventionRecommendationsResponse,
  PredictionOutcomeDto,
  TopKCapacityPct,
} from "@/types/intervention";
import type {
  ChurnPredictionDto,
  PredictionRunDto,
} from "@/types/prediction-run";

export const INTERVENTION_RUN_LIST_PAGE_SIZE = 20;
export const ELIGIBLE_RUN_SEARCH_PAGE_SIZE = 100;
export const MAX_ELIGIBLE_RUN_SEARCH_PAGES = 5;

export function isEligibleInterventionRun(run: PredictionRunDto): boolean {
  return (
    run.status.trim().toLowerCase() === "completed" &&
    run.totalScored > 0 &&
    !isHistoricalDemoPredictionRun(run) &&
    run.modelVersion.validationStatus.trim() === "validated"
  );
}

export function selectDefaultInterventionRunId(
  runs: readonly PredictionRunDto[],
  initialRunId?: string,
  previousSelectedRunId?: string
): string {
  if (
    previousSelectedRunId &&
    runs.some((run) => run.id === previousSelectedRunId)
  ) {
    return previousSelectedRunId;
  }

  if (initialRunId && initialRunId.trim().length > 0) {
    return initialRunId;
  }

  const latestEligibleCompleted = runs.find(isEligibleInterventionRun);
  return latestEligibleCompleted?.id ?? "";
}

export type ResolveInterventionRunsResult =
  | { status: "unauthorized" }
  | { status: "error"; message: string }
  | {
      status: "ready";
      runs: PredictionRunDto[];
      selectedRunId: string;
      searchLimitReached: boolean;
      requestedRunError?: {
        status: "not-found" | "forbidden" | "error";
        message: string;
      };
    };

export interface ResolveInterventionRunsOptions {
  initialRunId?: string;
  previousSelectedRunId?: string;
  signal: AbortSignal;
  fetchRuns?: typeof fetchPredictionRunsRequest;
  fetchRunDetail?: typeof fetchPredictionRunDetailRequest;
}

export async function resolveInterventionRunsAndSelection({
  initialRunId,
  previousSelectedRunId,
  signal,
  fetchRuns = fetchPredictionRunsRequest,
  fetchRunDetail = fetchPredictionRunDetailRequest,
}: ResolveInterventionRunsOptions): Promise<ResolveInterventionRunsResult> {
  const firstPageResult = await fetchRuns(
    { page: 1, pageSize: INTERVENTION_RUN_LIST_PAGE_SIZE },
    signal
  );

  if (signal.aborted) {
    return { status: "error", message: "İstek iptal edildi." };
  }

  if (firstPageResult.status === "unauthorized") {
    return { status: "unauthorized" };
  }

  if (firstPageResult.status === "error") {
    return { status: "error", message: firstPageResult.message };
  }

  const runs = [...firstPageResult.data.items];
  const trimmedInitialRunId = initialRunId?.trim();

  // 1. Explicit deep-linked run (?runId=...)
  if (trimmedInitialRunId) {
    const inFirstPage = runs.find(
      (run) => run.id.toLowerCase() === trimmedInitialRunId.toLowerCase()
    );
    if (inFirstPage) {
      return {
        status: "ready",
        runs,
        selectedRunId: inFirstPage.id,
        searchLimitReached: false,
      };
    }

    const detailResult = await fetchRunDetail(trimmedInitialRunId, signal);
    if (signal.aborted) {
      return { status: "error", message: "İstek iptal edildi." };
    }

    if (detailResult.status === "unauthorized") {
      return { status: "unauthorized" };
    }

    if (detailResult.status !== "ok") {
      return {
        status: "ready",
        runs,
        selectedRunId: "",
        searchLimitReached: false,
        requestedRunError: {
          status: detailResult.status,
          message: detailResult.message,
        },
      };
    }

    if (
      detailResult.run.id.toLowerCase() !== trimmedInitialRunId.toLowerCase()
    ) {
      return {
        status: "ready",
        runs,
        selectedRunId: "",
        searchLimitReached: false,
        requestedRunError: {
          status: "not-found",
          message: "İstenen tahmin çalıştırması bulunamadı.",
        },
      };
    }

    return {
      status: "ready",
      runs: [detailResult.run, ...runs],
      selectedRunId: detailResult.run.id,
      searchLimitReached: false,
    };
  }

  // 2. Preserve user's intentional manual selection if still present
  if (
    previousSelectedRunId &&
    runs.some((run) => run.id === previousSelectedRunId)
  ) {
    return {
      status: "ready",
      runs,
      selectedRunId: previousSelectedRunId,
      searchLimitReached: false,
    };
  }

  // 3. Check first page for latest eligible operational run
  const firstPageEligible = runs.find(isEligibleInterventionRun);
  if (firstPageEligible) {
    return {
      status: "ready",
      runs,
      selectedRunId: firstPageEligible.id,
      searchLimitReached: false,
    };
  }

  // 4. Bounded server-side filtered search for older eligible completed operational runs
  let searchLimitReached = false;
  const maxSearchedRecords =
    MAX_ELIGIBLE_RUN_SEARCH_PAGES * ELIGIBLE_RUN_SEARCH_PAGE_SIZE;

  if (firstPageResult.data.totalCount > runs.length) {
    for (let searchPage = 1; searchPage <= MAX_ELIGIBLE_RUN_SEARCH_PAGES; searchPage++) {
      const searchResult = await fetchRuns(
        {
          page: searchPage,
          pageSize: ELIGIBLE_RUN_SEARCH_PAGE_SIZE,
          status: "completed",
          runType: "historical_simulation",
        },
        signal
      );

      if (signal.aborted) {
        return { status: "error", message: "İstek iptal edildi." };
      }

      if (searchResult.status === "unauthorized") {
        return { status: "unauthorized" };
      }

      if (searchResult.status === "error") {
        break;
      }

      const eligibleOlderRun = searchResult.data.items.find(
        isEligibleInterventionRun
      );
      if (eligibleOlderRun) {
        const mergedRuns = runs.some((r) => r.id === eligibleOlderRun.id)
          ? runs
          : [...runs, eligibleOlderRun];
        return {
          status: "ready",
          runs: mergedRuns,
          selectedRunId: eligibleOlderRun.id,
          searchLimitReached: false,
        };
      }

      if (
        searchResult.data.items.length === 0 ||
        searchPage * ELIGIBLE_RUN_SEARCH_PAGE_SIZE >= searchResult.data.totalCount
      ) {
        break;
      }

      if (
        searchPage === MAX_ELIGIBLE_RUN_SEARCH_PAGES &&
        searchResult.data.totalCount > maxSearchedRecords
      ) {
        searchLimitReached = true;
      }
    }
  }

  return {
    status: "ready",
    runs,
    selectedRunId: "",
    searchLimitReached,
  };
}

export const RECOMMENDATION_STATUS_FILTER_OPTIONS: readonly {
  value: "" | InterventionRecommendationStatus;
  label: string;
}[] = [
  { value: "", label: "Tümü" },
  { value: "pending", label: "Beklemede" },
  { value: "in_progress", label: "İşlemde" },
  { value: "completed", label: "Tamamlandı" },
  { value: "dismissed", label: "Reddedildi" },
];

export const TOP_K_CAPACITY_OPTIONS: readonly {
  value: TopKCapacityPct;
  label: string;
}[] = [
  { value: 5, label: "%5 Kapasite (Top-5%)" },
  { value: 10, label: "%10 Kapasite (Top-10%)" },
  { value: 15, label: "%15 Kapasite (Top-15%)" },
  { value: 20, label: "%20 Kapasite (Top-20%)" },
];

export const INTERVENTION_USER_EVENT_TYPE_OPTIONS: readonly {
  value: InterventionUserEventType;
  label: string;
}[] = [
  { value: "contacted", label: "Müşteriyle İletişime Geçildi" },
  { value: "offer_sent", label: "Teklif Gönderildi" },
];

export const INTERVENTION_USER_EVENT_CHANNEL_OPTIONS: readonly {
  value: InterventionUserEventChannel;
  label: string;
}[] = [
  { value: "email", label: "E-posta" },
  { value: "call", label: "Telefon" },
  { value: "meeting", label: "Toplantı" },
  { value: "in_app", label: "Uygulama İçi" },
];

export function getRecommendationStatusMeta(status: string): {
  label: string;
  tone: StatusTone;
} {
  switch (status.trim().toLowerCase()) {
    case "pending":
      return { label: "Beklemede", tone: "warning" };
    case "in_progress":
      return { label: "İşlemde", tone: "info" };
    case "completed":
      return { label: "Tamamlandı", tone: "success" };
    case "dismissed":
      return { label: "Reddedildi", tone: "neutral" };
    default:
      return { label: status, tone: "neutral" };
  }
}

export function isTerminalRecommendationStatus(status: string): boolean {
  const normalized = status.trim().toLowerCase();
  return normalized === "completed" || normalized === "dismissed";
}

export function canAssignRecommendation(status: string): boolean {
  const normalized = status.trim().toLowerCase();
  return normalized === "pending" || normalized === "in_progress";
}

export function getAllowedNextRecommendationStatuses(
  currentStatus: string
): readonly InterventionRecommendationStatus[] {
  switch (currentStatus.trim().toLowerCase()) {
    case "pending":
      return ["in_progress", "dismissed"];
    case "in_progress":
      return ["completed", "dismissed"];
    default:
      return [];
  }
}

export function getInterventionEventTypeMeta(eventType: string): {
  label: string;
  tone: StatusTone;
} {
  switch (eventType.trim().toLowerCase()) {
    case "created":
      return { label: "Oluşturuldu", tone: "neutral" };
    case "assigned":
      return { label: "Atama Güncellendi", tone: "info" };
    case "status_changed":
      return { label: "Durum Değişti", tone: "info" };
    case "contacted":
      return { label: "İletişim Kuruldu", tone: "info" };
    case "offer_sent":
      return { label: "Teklif Gönderildi", tone: "warning" };
    case "completed":
      return { label: "Tamamlandı", tone: "success" };
    case "dismissed":
      return { label: "Reddedildi", tone: "neutral" };
    case "outcome_recorded":
      return { label: "Sonuç Kaydedildi", tone: "success" };
    default:
      return { label: eventType, tone: "neutral" };
  }
}

export function formatInterventionChannel(channel: string | null): string {
  if (!channel) {
    return "—";
  }

  switch (channel.trim().toLowerCase()) {
    case "email":
      return "E-posta";
    case "call":
      return "Telefon";
    case "meeting":
      return "Toplantı";
    case "in_app":
      return "Uygulama İçi";
    case "system":
      return "Sistem";
    default:
      return channel;
  }
}

function isExactJsonContentType(response: Response): boolean {
  const rawContentType = response.headers.get("content-type") ?? "";
  const mediaType = rawContentType.split(";", 1)[0]?.trim().toLowerCase() ?? "";
  return mediaType === "application/json";
}

async function readProblemDetail(response: Response): Promise<string | null> {
  if (!isExactJsonContentType(response)) {
    return null;
  }

  try {
    const json: unknown = await response.json();
    if (!json || typeof json !== "object" || Array.isArray(json)) {
      return null;
    }

    const record = json as Record<string, unknown>;
    if (typeof record.errors === "object" && record.errors !== null) {
      const firstFieldErrors = Object.values(
        record.errors as Record<string, unknown>
      ).find((v) => Array.isArray(v) && v.length > 0 && typeof v[0] === "string");
      if (Array.isArray(firstFieldErrors) && typeof firstFieldErrors[0] === "string") {
        return firstFieldErrors[0];
      }
    }

    if (typeof record.detail === "string" && record.detail.trim().length > 0) {
      return record.detail.trim();
    }

    if (typeof record.title === "string" && record.title.trim().length > 0) {
      return record.title.trim();
    }
  } catch {
    return null;
  }

  return null;
}

export type ApiReadResult<T> =
  | { status: "ok"; data: T }
  | { status: "unauthorized" }
  | { status: "forbidden"; message: string }
  | { status: "not-found"; message: string }
  | { status: "error"; message: string };

export type ApiWriteResult<T> =
  | { status: "ok"; data: T }
  | { status: "unauthorized" }
  | { status: "forbidden"; message: string }
  | { status: "not-found"; message: string }
  | { status: "conflict"; message: string }
  | { status: "validation-error"; message: string }
  | { status: "error"; message: string };

async function executeReadRequest<T>(
  url: string,
  signal: AbortSignal,
  parse: (payload: unknown) => T | null,
  messages: {
    forbidden: string;
    notFound: string;
    invalidResponse: string;
  }
): Promise<ApiReadResult<T>> {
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
    return { status: "forbidden", message: messages.forbidden };
  }

  if (response.status === 404) {
    return { status: "not-found", message: messages.notFound };
  }

  if (!response.ok) {
    const detail = await readProblemDetail(response);
    if (response.status === 429) {
      return {
        status: "error",
        message: "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.",
      };
    }

    return {
      status: "error",
      message:
        detail ??
        "Uygulama servisine şu anda ulaşılamıyor. Lütfen daha sonra tekrar deneyin.",
    };
  }

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return { status: "error", message: messages.invalidResponse };
  }

  let payload: unknown;
  try {
    payload = await response.json();
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return { status: "error", message: messages.invalidResponse };
  }

  const parsed = parse(payload);
  if (!parsed) {
    return { status: "error", message: messages.invalidResponse };
  }

  return { status: "ok", data: parsed };
}

async function executeWriteRequest<T>(
  url: string,
  method: "POST" | "PATCH",
  body: unknown,
  parse: (payload: unknown) => T | null,
  messages: {
    forbidden: string;
    notFound: string;
    conflict: string;
    validationError: string;
    invalidResponse: string;
  },
  signal?: AbortSignal
): Promise<ApiWriteResult<T>> {
  let response: Response;
  try {
    response = await fetch(url, {
      method,
      credentials: "same-origin",
      cache: "no-store",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
      signal,
    });
  } catch (error) {
    if (signal?.aborted || isAbortError(error)) {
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
    return { status: "forbidden", message: messages.forbidden };
  }

  if (response.status === 404) {
    return { status: "not-found", message: messages.notFound };
  }

  if (response.status === 409) {
    const detail = await readProblemDetail(response);
    return { status: "conflict", message: detail ?? messages.conflict };
  }

  if (response.status === 400) {
    const detail = await readProblemDetail(response);
    return {
      status: "validation-error",
      message: detail ?? messages.validationError,
    };
  }

  if (!response.ok) {
    if (response.status === 429) {
      return {
        status: "error",
        message: "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.",
      };
    }

    return {
      status: "error",
      message:
        "İşlem sırasında bir sunucu hatası oluştu. Lütfen daha sonra tekrar deneyin.",
    };
  }

  if (!isExactJsonContentType(response)) {
    return { status: "error", message: messages.invalidResponse };
  }

  let payload: unknown;
  try {
    payload = await response.json();
  } catch (error) {
    if (signal?.aborted || isAbortError(error)) {
      throw error;
    }

    return { status: "error", message: messages.invalidResponse };
  }

  const parsed = parse(payload);
  if (!parsed) {
    return { status: "error", message: messages.invalidResponse };
  }

  return { status: "ok", data: parsed };
}

export function fetchRecommendationsByRunRequest(
  runId: string,
  params: ListInterventionRecommendationsParams,
  signal: AbortSignal
): Promise<ApiReadResult<PagedInterventionRecommendationsResponse>> {
  const parsedRunId = predictionRunIdSchema.safeParse(runId);
  if (!parsedRunId.success) {
    return Promise.resolve({
      status: "not-found",
      message: "Geçersiz tahmin çalıştırması kimliği.",
    });
  }

  const searchParams = new URLSearchParams({
    page: String(params.page ?? 1),
    pageSize: String(params.pageSize ?? 20),
  });

  if (params.status) {
    searchParams.set("status", params.status);
  }

  return executeReadRequest(
    `/api/prediction-runs/${encodeURIComponent(parsedRunId.data)}/recommendations?${searchParams.toString()}`,
    signal,
    (payload) => {
      const parsed = pagedInterventionRecommendationsResponseSchema.safeParse(payload);
      return parsed.success ? parsed.data : null;
    },
    {
      forbidden: "Müdahale önerilerini görüntüleme yetkiniz bulunmuyor.",
      notFound: "Tahmin çalıştırması bulunamadı veya aktif çalışma alanınıza ait değil.",
      invalidResponse: "Sunucudan beklenen müdahale önerisi listesi alınamadı.",
    }
  );
}

export function generateTopKRecommendationsRequest(
  runId: string,
  capacityPct: TopKCapacityPct
): Promise<ApiWriteResult<GenerateTopKRecommendationsResponseDto>> {
  const parsedRunId = predictionRunIdSchema.safeParse(runId);
  if (!parsedRunId.success) {
    return Promise.resolve({
      status: "not-found",
      message: "Geçersiz tahmin çalıştırması kimliği.",
    });
  }

  return executeWriteRequest(
    `/api/prediction-runs/${encodeURIComponent(parsedRunId.data)}/recommendations/generate`,
    "POST",
    { capacityPct },
    (payload) => {
      const parsed = generateTopKRecommendationsResponseSchema.safeParse(payload);
      return parsed.success ? parsed.data : null;
    },
    {
      forbidden: "Müdahale önerisi üretme yetkiniz bulunmuyor.",
      notFound: "Tahmin çalıştırması bulunamadı.",
      conflict:
        "Bu tahmin çalıştırması için öneri üretilemiyor (tamamlanmamış, boş veya operasyonel olmayan demo/doğrulanmamış çalıştırma).",
      validationError: "Geçersiz kapasite yüzdesi seçildi.",
      invalidResponse: "Öneri üretimi yanıtı doğrulanamadı.",
    }
  );
}

export function fetchRecommendationDetailRequest(
  runId: string,
  recommendationId: string,
  signal: AbortSignal
): Promise<ApiReadResult<InterventionRecommendationDto>> {
  const parsedRunId = predictionRunIdSchema.safeParse(runId);
  const parsedRecId = recommendationIdSchema.safeParse(recommendationId);
  if (!parsedRunId.success || !parsedRecId.success) {
    return Promise.resolve({
      status: "not-found",
      message: "Geçersiz çalıştırma veya müdahale önerisi kimliği.",
    });
  }

  return executeReadRequest(
    `/api/prediction-runs/${encodeURIComponent(parsedRunId.data)}/recommendations/${encodeURIComponent(parsedRecId.data)}`,
    signal,
    (payload) => {
      const parsed = interventionRecommendationDtoSchema.safeParse(payload);
      return parsed.success ? parsed.data : null;
    },
    {
      forbidden: "Müdahale önerisini görüntüleme yetkiniz bulunmuyor.",
      notFound: "Müdahale önerisi bulunamadı veya aktif çalışma alanınıza ait değil.",
      invalidResponse: "Müdahale önerisi detayı doğrulanamadı.",
    }
  );
}

export function updateRecommendationAssigneeRequest(
  runId: string,
  recommendationId: string,
  assignedToUserId: string | null
): Promise<ApiWriteResult<InterventionRecommendationDto>> {
  const parsedRunId = predictionRunIdSchema.safeParse(runId);
  const parsedRecId = recommendationIdSchema.safeParse(recommendationId);
  if (!parsedRunId.success || !parsedRecId.success) {
    return Promise.resolve({
      status: "not-found",
      message: "Geçersiz çalıştırma veya müdahale önerisi kimliği.",
    });
  }

  return executeWriteRequest(
    `/api/prediction-runs/${encodeURIComponent(parsedRunId.data)}/recommendations/${encodeURIComponent(parsedRecId.data)}/assignee`,
    "PATCH",
    { assignedToUserId },
    (payload) => {
      const parsed = interventionRecommendationDtoSchema.safeParse(payload);
      return parsed.success ? parsed.data : null;
    },
    {
      forbidden: "Müdahale ataması yapma yetkiniz bulunmuyor.",
      notFound: "Müdahale önerisi bulunamadı.",
      conflict:
        "Tamamlanmış, reddedilmiş veya operasyonel olmayan çalıştırmaya ait önerilerde atama güncellenemez.",
      validationError: "Geçersiz veya bu çalışma alanında aktif olmayan kullanıcı kimliği.",
      invalidResponse: "Atama güncelleme yanıtı doğrulanamadı.",
    }
  );
}

export function updateRecommendationStatusRequest(
  runId: string,
  recommendationId: string,
  status: InterventionRecommendationStatus,
  notes?: string | null
): Promise<ApiWriteResult<InterventionRecommendationDto>> {
  const parsedRunId = predictionRunIdSchema.safeParse(runId);
  const parsedRecId = recommendationIdSchema.safeParse(recommendationId);
  if (!parsedRunId.success || !parsedRecId.success) {
    return Promise.resolve({
      status: "not-found",
      message: "Geçersiz çalıştırma veya müdahale önerisi kimliği.",
    });
  }

  return executeWriteRequest(
    `/api/prediction-runs/${encodeURIComponent(parsedRunId.data)}/recommendations/${encodeURIComponent(parsedRecId.data)}/status`,
    "PATCH",
    { status, notes: notes ?? null },
    (payload) => {
      const parsed = interventionRecommendationDtoSchema.safeParse(payload);
      return parsed.success ? parsed.data : null;
    },
    {
      forbidden: "Müdahale durumunu güncelleme yetkiniz bulunmuyor.",
      notFound: "Müdahale önerisi bulunamadı.",
      conflict:
        "Bu durum geçişi desteklenmiyor veya çalıştırma operasyonel değil.",
      validationError: "Durum güncelleme bilgileri geçersiz.",
      invalidResponse: "Durum güncelleme yanıtı doğrulanamadı.",
    }
  );
}

export function fetchInterventionEventsRequest(
  runId: string,
  recommendationId: string,
  params: ListInterventionEventsParams,
  signal: AbortSignal
): Promise<ApiReadResult<PagedInterventionEventsResponse>> {
  const parsedRunId = predictionRunIdSchema.safeParse(runId);
  const parsedRecId = recommendationIdSchema.safeParse(recommendationId);
  if (!parsedRunId.success || !parsedRecId.success) {
    return Promise.resolve({
      status: "not-found",
      message: "Geçersiz çalıştırma veya müdahale önerisi kimliği.",
    });
  }

  const searchParams = new URLSearchParams({
    page: String(params.page ?? 1),
    pageSize: String(params.pageSize ?? 20),
  });

  return executeReadRequest(
    `/api/prediction-runs/${encodeURIComponent(parsedRunId.data)}/recommendations/${encodeURIComponent(parsedRecId.data)}/events?${searchParams.toString()}`,
    signal,
    (payload) => {
      const parsed = pagedInterventionEventsResponseSchema.safeParse(payload);
      return parsed.success ? parsed.data : null;
    },
    {
      forbidden: "Müdahale olay geçmişini görüntüleme yetkiniz bulunmuyor.",
      notFound: "Müdahale önerisi bulunamadı.",
      invalidResponse: "Müdahale olay geçmişi doğrulanamadı.",
    }
  );
}

export function createInterventionEventRequest(
  runId: string,
  recommendationId: string,
  input: CreateInterventionEventInput
): Promise<ApiWriteResult<InterventionEventDto>> {
  const parsedRunId = predictionRunIdSchema.safeParse(runId);
  const parsedRecId = recommendationIdSchema.safeParse(recommendationId);
  if (!parsedRunId.success || !parsedRecId.success) {
    return Promise.resolve({
      status: "not-found",
      message: "Geçersiz çalıştırma veya müdahale önerisi kimliği.",
    });
  }

  return executeWriteRequest(
    `/api/prediction-runs/${encodeURIComponent(parsedRunId.data)}/recommendations/${encodeURIComponent(parsedRecId.data)}/events`,
    "POST",
    input,
    (payload) => {
      const parsed = interventionEventDtoSchema.safeParse(payload);
      return parsed.success ? parsed.data : null;
    },
    {
      forbidden: "Müdahale olayı kaydetme yetkiniz bulunmuyor.",
      notFound: "Müdahale önerisi bulunamadı.",
      conflict:
        "Tamamlanmış, reddedilmiş veya operasyonel olmayan çalıştırmaya ait öneriye olay eklenemez.",
      validationError: "Müdahale olayı bilgileri geçersiz.",
      invalidResponse: "Kaydedilen müdahale olayı doğrulanamadı.",
    }
  );
}

export function fetchChurnPredictionDetailRequest(
  runId: string,
  predictionId: string,
  signal: AbortSignal
): Promise<ApiReadResult<ChurnPredictionDto>> {
  const parsedRunId = predictionRunIdSchema.safeParse(runId);
  const parsedPredictionId = predictionIdSchema.safeParse(predictionId);
  if (!parsedRunId.success || !parsedPredictionId.success) {
    return Promise.resolve({
      status: "not-found",
      message: "Geçersiz çalıştırma veya tahmin kimliği.",
    });
  }

  return executeReadRequest(
    `/api/prediction-runs/${encodeURIComponent(parsedRunId.data)}/predictions/${encodeURIComponent(parsedPredictionId.data)}`,
    signal,
    (payload) => {
      const parsed = churnPredictionDtoSchema.safeParse(payload);
      return parsed.success ? parsed.data : null;
    },
    {
      forbidden: "Tahmin detayını görüntüleme yetkiniz bulunmuyor.",
      notFound: "Tahmin kaydı bulunamadı veya aktif çalışma alanınıza ait değil.",
      invalidResponse: "Tahmin detayı yanıtı doğrulanamadı.",
    }
  );
}

export function fetchPredictionOutcomeRequest(
  runId: string,
  predictionId: string,
  signal: AbortSignal
): Promise<ApiReadResult<PredictionOutcomeDto>> {
  const parsedRunId = predictionRunIdSchema.safeParse(runId);
  const parsedPredictionId = predictionIdSchema.safeParse(predictionId);
  if (!parsedRunId.success || !parsedPredictionId.success) {
    return Promise.resolve({
      status: "not-found",
      message: "Geçersiz çalıştırma veya tahmin kimliği.",
    });
  }

  return executeReadRequest(
    `/api/prediction-runs/${encodeURIComponent(parsedRunId.data)}/predictions/${encodeURIComponent(parsedPredictionId.data)}/outcome`,
    signal,
    (payload) => {
      const parsed = predictionOutcomeDtoSchema.safeParse(payload);
      return parsed.success ? parsed.data : null;
    },
    {
      forbidden: "Tahmin sonucunu görüntüleme yetkiniz bulunmuyor.",
      notFound: "Bu tahmin için henüz kaydedilmiş bir gerçekleşme sonucu yok.",
      invalidResponse: "Tahmin sonucu yanıtı doğrulanamadı.",
    }
  );
}

export function createPredictionOutcomeRequest(
  runId: string,
  predictionId: string,
  input: CreatePredictionOutcomeInput
): Promise<ApiWriteResult<PredictionOutcomeDto>> {
  const parsedRunId = predictionRunIdSchema.safeParse(runId);
  const parsedPredictionId = predictionIdSchema.safeParse(predictionId);
  if (!parsedRunId.success || !parsedPredictionId.success) {
    return Promise.resolve({
      status: "not-found",
      message: "Geçersiz çalıştırma veya tahmin kimliği.",
    });
  }

  return executeWriteRequest(
    `/api/prediction-runs/${encodeURIComponent(parsedRunId.data)}/predictions/${encodeURIComponent(parsedPredictionId.data)}/outcome`,
    "POST",
    input,
    (payload) => {
      const parsed = predictionOutcomeDtoSchema.safeParse(payload);
      return parsed.success ? parsed.data : null;
    },
    {
      forbidden: "Tahmin sonucu kaydetme yetkiniz bulunmuyor.",
      notFound: "Tahmin kaydı bulunamadı.",
      conflict:
        "Bu tahmin için sonuç zaten kaydedilmiş, gözlem penceresi tamamlanmamış veya çalıştırma operasyonel değil.",
      validationError: "Tahmin sonucu bilgileri geçersiz.",
      invalidResponse: "Kaydedilen tahmin sonucu doğrulanamadı.",
    }
  );
}
