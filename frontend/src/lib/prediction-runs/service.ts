import "server-only";

import {
  BACKEND_API_PATHS,
  backendFetchJson,
  buildPredictionRunDetailPath,
  buildPredictionRunPredictionsPath,
} from "@/lib/api/backend-client";
import { BackendUnavailableError } from "@/lib/api/backend-errors";
import {
  historicalCohortSummaryDtoSchema,
  pagedChurnPredictionsResponseSchema,
  pagedPredictionRunsResponseSchema,
  predictionRunDtoSchema,
} from "@/lib/validation/prediction-run-schemas";
import type {
  HistoricalCohortSummaryDto,
  ListChurnPredictionsParams,
  ListPredictionRunsParams,
  PagedChurnPredictionsResponse,
  PagedPredictionRunsResponse,
  PredictionRunDto,
} from "@/types/prediction-run";

export const HISTORICAL_SIMULATION_TIMEOUT_MS = 120_000;

const REDACTED_PREDICTION_RUN_ERROR_MESSAGE =
  "Çalıştırma başarısız oldu. Teknik ayrıntılar güvenlik nedeniyle gizlenmiştir.";

function redactPredictionRunErrorMessage(
  errorMessage: string | null
): string | null {
  if (errorMessage === null || errorMessage.trim().length === 0) {
    return null;
  }

  return REDACTED_PREDICTION_RUN_ERROR_MESSAGE;
}

export function sanitizePredictionRunForBff(
  run: PredictionRunDto
): PredictionRunDto {
  return {
    ...run,
    errorMessage: redactPredictionRunErrorMessage(run.errorMessage),
  };
}

export async function listPredictionRuns(
  accessToken: string,
  tenantId: string,
  params: ListPredictionRunsParams = {}
): Promise<PagedPredictionRunsResponse> {
  const result = await backendFetchJson(BACKEND_API_PATHS.predictionRuns, {
    method: "GET",
    accessToken,
    tenantId,
    query: {
      page: params.page,
      pageSize: params.pageSize,
      status: params.status,
      runType: params.runType,
      modelVersionId: params.modelVersionId,
    },
  });

  const parsed = pagedPredictionRunsResponseSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli tahmin çalıştırması listesi alınamadı."
    );
  }

  return {
    ...parsed.data,
    items: parsed.data.items.map(sanitizePredictionRunForBff),
  };
}

export async function getHistoricalCohortPreview(
  accessToken: string,
  tenantId: string
): Promise<HistoricalCohortSummaryDto> {
  const result = await backendFetchJson(
    BACKEND_API_PATHS.historicalCohortPreview,
    {
      method: "GET",
      accessToken,
      tenantId,
    }
  );

  const parsed = historicalCohortSummaryDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli tarihsel kohort önizlemesi alınamadı."
    );
  }

  return parsed.data;
}

export async function getHistoricalDemoPreview(
  accessToken: string,
  tenantId: string
): Promise<HistoricalCohortSummaryDto> {
  const result = await backendFetchJson(
    BACKEND_API_PATHS.historicalDemoPreview,
    {
      method: "GET",
      accessToken,
      tenantId,
    }
  );

  const parsed = historicalCohortSummaryDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli tarihsel demo önizlemesi alınamadı."
    );
  }

  return parsed.data;
}

export async function executeHistoricalSimulation(
  accessToken: string,
  tenantId: string
): Promise<PredictionRunDto> {
  const result = await backendFetchJson(
    BACKEND_API_PATHS.historicalSimulation,
    {
      method: "POST",
      accessToken,
      tenantId,
      timeoutMs: HISTORICAL_SIMULATION_TIMEOUT_MS,
    }
  );

  const parsed = predictionRunDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli tahmin çalıştırması yanıtı alınamadı."
    );
  }

  return sanitizePredictionRunForBff(parsed.data);
}

export async function executeHistoricalDemo(
  accessToken: string,
  tenantId: string
): Promise<PredictionRunDto> {
  const result = await backendFetchJson(
    BACKEND_API_PATHS.historicalDemo,
    {
      method: "POST",
      accessToken,
      tenantId,
      timeoutMs: HISTORICAL_SIMULATION_TIMEOUT_MS,
    }
  );

  const parsed = predictionRunDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli tarihsel demo yanıtı alınamadı."
    );
  }

  return sanitizePredictionRunForBff(parsed.data);
}

export async function getPredictionRunById(
  accessToken: string,
  tenantId: string,
  runId: string
): Promise<PredictionRunDto> {
  const result = await backendFetchJson(buildPredictionRunDetailPath(runId), {
    method: "GET",
    accessToken,
    tenantId,
  });

  const parsed = predictionRunDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli tahmin çalıştırması detayı alınamadı."
    );
  }

  return sanitizePredictionRunForBff(parsed.data);
}

export async function listChurnPredictionsByRun(
  accessToken: string,
  tenantId: string,
  runId: string,
  params: ListChurnPredictionsParams = {}
): Promise<PagedChurnPredictionsResponse> {
  const result = await backendFetchJson(
    buildPredictionRunPredictionsPath(runId),
    {
      method: "GET",
      accessToken,
      tenantId,
      query: {
        page: params.page,
        pageSize: params.pageSize,
        search: params.search,
        minProbability: params.minProbability,
        maxProbability: params.maxProbability,
        sortBy: params.sortBy,
        sortDirection: params.sortDirection,
      },
    }
  );

  const parsed = pagedChurnPredictionsResponseSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli tahmin sonuçları listesi alınamadı."
    );
  }

  return parsed.data;
}
