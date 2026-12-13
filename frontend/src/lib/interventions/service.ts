import "server-only";

import {
  backendFetchJson,
  buildPredictionRunPredictionDetailPath,
  buildPredictionRunPredictionOutcomePath,
  buildPredictionRunRecommendationAssigneePath,
  buildPredictionRunRecommendationDetailPath,
  buildPredictionRunRecommendationEventsPath,
  buildPredictionRunRecommendationsGeneratePath,
  buildPredictionRunRecommendationsPath,
  buildPredictionRunRecommendationStatusPath,
} from "@/lib/api/backend-client";
import { BackendUnavailableError } from "@/lib/api/backend-errors";
import {
  generateTopKRecommendationsResponseSchema,
  interventionEventDtoSchema,
  interventionRecommendationDtoSchema,
  pagedInterventionEventsResponseSchema,
  pagedInterventionRecommendationsResponseSchema,
  predictionOutcomeDtoSchema,
} from "@/lib/validation/intervention-schemas";
import { churnPredictionDtoSchema } from "@/lib/validation/prediction-run-schemas";
import type {
  CreateInterventionEventInput,
  CreatePredictionOutcomeInput,
  GenerateTopKRecommendationsResponseDto,
  InterventionEventDto,
  InterventionRecommendationDto,
  InterventionRecommendationStatus,
  ListInterventionEventsParams,
  ListInterventionRecommendationsParams,
  PagedInterventionEventsResponse,
  PagedInterventionRecommendationsResponse,
  PredictionOutcomeDto,
  TopKCapacityPct,
} from "@/types/intervention";
import type { ChurnPredictionDto } from "@/types/prediction-run";

export async function getChurnPredictionById(
  accessToken: string,
  tenantId: string,
  runId: string,
  predictionId: string
): Promise<ChurnPredictionDto> {
  const result = await backendFetchJson(
    buildPredictionRunPredictionDetailPath(runId, predictionId),
    {
      method: "GET",
      accessToken,
      tenantId,
    }
  );

  const parsed = churnPredictionDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli tahmin detayı alınamadı."
    );
  }

  return parsed.data;
}

export async function getPredictionOutcome(
  accessToken: string,
  tenantId: string,
  runId: string,
  predictionId: string
): Promise<PredictionOutcomeDto> {
  const result = await backendFetchJson(
    buildPredictionRunPredictionOutcomePath(runId, predictionId),
    {
      method: "GET",
      accessToken,
      tenantId,
    }
  );

  const parsed = predictionOutcomeDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli tahmin sonucu yanıtı alınamadı."
    );
  }

  return parsed.data;
}

export async function createPredictionOutcome(
  accessToken: string,
  tenantId: string,
  runId: string,
  predictionId: string,
  input: CreatePredictionOutcomeInput
): Promise<PredictionOutcomeDto> {
  const result = await backendFetchJson(
    buildPredictionRunPredictionOutcomePath(runId, predictionId),
    {
      method: "POST",
      accessToken,
      tenantId,
      body: {
        observedChurn: input.observedChurn,
        outcomeDate: input.outcomeDate,
        outcomeSource: input.outcomeSource,
      },
    }
  );

  const parsed = predictionOutcomeDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden kaydedilen tahmin sonucu doğrulanamadı."
    );
  }

  return parsed.data;
}

export async function listRecommendationsByRun(
  accessToken: string,
  tenantId: string,
  runId: string,
  params: ListInterventionRecommendationsParams = {}
): Promise<PagedInterventionRecommendationsResponse> {
  const result = await backendFetchJson(
    buildPredictionRunRecommendationsPath(runId),
    {
      method: "GET",
      accessToken,
      tenantId,
      query: {
        page: params.page,
        pageSize: params.pageSize,
        status: params.status,
      },
    }
  );

  const parsed = pagedInterventionRecommendationsResponseSchema.safeParse(
    result.data
  );
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli müdahale önerisi listesi alınamadı."
    );
  }

  return parsed.data;
}

export async function generateTopKRecommendations(
  accessToken: string,
  tenantId: string,
  runId: string,
  capacityPct: TopKCapacityPct
): Promise<{ status: number; data: GenerateTopKRecommendationsResponseDto }> {
  const result = await backendFetchJson(
    buildPredictionRunRecommendationsGeneratePath(runId),
    {
      method: "POST",
      accessToken,
      tenantId,
      body: { capacityPct },
    }
  );

  const parsed = generateTopKRecommendationsResponseSchema.safeParse(
    result.data
  );
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli öneri üretim yanıtı alınamadı."
    );
  }

  return { status: result.status, data: parsed.data };
}

export async function getRecommendationById(
  accessToken: string,
  tenantId: string,
  runId: string,
  recommendationId: string
): Promise<InterventionRecommendationDto> {
  const result = await backendFetchJson(
    buildPredictionRunRecommendationDetailPath(runId, recommendationId),
    {
      method: "GET",
      accessToken,
      tenantId,
    }
  );

  const parsed = interventionRecommendationDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli müdahale önerisi detayı alınamadı."
    );
  }

  return parsed.data;
}

export async function updateRecommendationAssignee(
  accessToken: string,
  tenantId: string,
  runId: string,
  recommendationId: string,
  assignedToUserId: string | null
): Promise<InterventionRecommendationDto> {
  const result = await backendFetchJson(
    buildPredictionRunRecommendationAssigneePath(runId, recommendationId),
    {
      method: "PATCH",
      accessToken,
      tenantId,
      body: { assignedToUserId },
    }
  );

  const parsed = interventionRecommendationDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden güncellenen atama bilgisi doğrulanamadı."
    );
  }

  return parsed.data;
}

export async function updateRecommendationStatus(
  accessToken: string,
  tenantId: string,
  runId: string,
  recommendationId: string,
  status: InterventionRecommendationStatus,
  notes?: string | null
): Promise<InterventionRecommendationDto> {
  const result = await backendFetchJson(
    buildPredictionRunRecommendationStatusPath(runId, recommendationId),
    {
      method: "PATCH",
      accessToken,
      tenantId,
      body: {
        status,
        notes: notes ?? null,
      },
    }
  );

  const parsed = interventionRecommendationDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden güncellenen durum bilgisi doğrulanamadı."
    );
  }

  return parsed.data;
}

export async function listInterventionEvents(
  accessToken: string,
  tenantId: string,
  runId: string,
  recommendationId: string,
  params: ListInterventionEventsParams = {}
): Promise<PagedInterventionEventsResponse> {
  const result = await backendFetchJson(
    buildPredictionRunRecommendationEventsPath(runId, recommendationId),
    {
      method: "GET",
      accessToken,
      tenantId,
      query: {
        page: params.page,
        pageSize: params.pageSize,
      },
    }
  );

  const parsed = pagedInterventionEventsResponseSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden geçerli müdahale olay geçmişi alınamadı."
    );
  }

  return parsed.data;
}

export async function createInterventionEvent(
  accessToken: string,
  tenantId: string,
  runId: string,
  recommendationId: string,
  input: CreateInterventionEventInput
): Promise<InterventionEventDto> {
  const result = await backendFetchJson(
    buildPredictionRunRecommendationEventsPath(runId, recommendationId),
    {
      method: "POST",
      accessToken,
      tenantId,
      body: {
        eventType: input.eventType,
        channel: input.channel,
        notes: input.notes ?? null,
        eventPayload: input.eventPayload ?? null,
      },
    }
  );

  const parsed = interventionEventDtoSchema.safeParse(result.data);
  if (!parsed.success) {
    throw new BackendUnavailableError(
      "Uygulama servisinden kaydedilen müdahale olayı doğrulanamadı."
    );
  }

  return parsed.data;
}
