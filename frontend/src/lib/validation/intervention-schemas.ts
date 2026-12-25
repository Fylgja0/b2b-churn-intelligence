import { z } from "zod";
import { isValidIsoDate } from "@/lib/validation/account-schemas";
import type {
  CreateInterventionEventInput,
  CreatePredictionOutcomeInput,
  GenerateTopKRecommendationsResponseDto,
  InterventionEventDto,
  InterventionRecommendationAccountSummaryDto,
  InterventionRecommendationDto,
  InterventionRecommendationPredictionSummaryDto,
  InterventionRecommendationSubscriptionSummaryDto,
  ListInterventionEventsParams,
  ListInterventionRecommendationsParams,
  PagedInterventionEventsResponse,
  PagedInterventionRecommendationsResponse,
  PredictionOutcomeDto,
  TopKCapacityPct,
} from "@/types/intervention";

const NIL_UUID = "00000000-0000-0000-0000-000000000000";

const nonNilUuidSchema = z
  .string()
  .pipe(z.uuid("Geçerli bir UUID kimliği girin."))
  .refine((value) => value.toLowerCase() !== NIL_UUID, {
    message: "UUID kimliği boş olamaz.",
  });

const isoDateField = z
  .string()
  .trim()
  .refine(isValidIsoDate, {
    message: "Tarih geçerli bir YYYY-MM-DD biçiminde olmalıdır.",
  });

const isoDateTimeOffsetField = z.iso.datetime({ offset: true });

export const INTERVENTION_RECOMMENDATION_STATUSES = [
  "pending",
  "in_progress",
  "completed",
  "dismissed",
] as const;

export const SUPPORTED_TOP_K_CAPACITIES = [5, 10, 15, 20] as const;

export const INTERVENTION_USER_EVENT_TYPES = [
  "contacted",
  "offer_sent",
] as const;

export const INTERVENTION_USER_EVENT_CHANNELS = [
  "email",
  "call",
  "meeting",
  "in_app",
] as const;

export const MAX_OUTCOME_SOURCE_LENGTH = 64;
export const MAX_INTERVENTION_NOTES_LENGTH = 1000;

export const predictionIdSchema = z
  .string({ error: "Tahmin kimliği zorunludur." })
  .pipe(z.uuid("Geçerli bir tahmin kimliği (UUID) girin."))
  .refine((value) => value.toLowerCase() !== NIL_UUID, {
    message: "Tahmin kimliği boş UUID olamaz.",
  });

export const recommendationIdSchema = z
  .string({ error: "Müdahale önerisi kimliği zorunludur." })
  .pipe(z.uuid("Geçerli bir müdahale önerisi kimliği (UUID) girin."))
  .refine((value) => value.toLowerCase() !== NIL_UUID, {
    message: "Müdahale önerisi kimliği boş UUID olamaz.",
  });

export const assignedToUserIdSchema = z
  .string({ error: "Kullanıcı kimliği zorunludur." })
  .trim()
  .pipe(z.uuid("Geçerli bir kullanıcı kimliği (UUID) girin."))
  .refine((value) => value.toLowerCase() !== NIL_UUID, {
    message: "Kullanıcı kimliği boş UUID olamaz.",
  });

function parsePositiveIntParam(
  raw: string | null | undefined,
  defaultValue: number,
  maxValue?: number
): number {
  if (raw === null || raw === undefined || raw.trim() === "") {
    return defaultValue;
  }

  const trimmed = raw.trim();
  if (!/^\d+$/.test(trimmed)) {
    return Number.NaN;
  }

  const parsed = Number.parseInt(trimmed, 10);
  if (!Number.isSafeInteger(parsed) || parsed < 1) {
    return Number.NaN;
  }

  if (maxValue !== undefined && parsed > maxValue) {
    return Number.NaN;
  }

  return parsed;
}

function normalizeOptionalQueryString(
  raw: string | null | undefined
): string | undefined {
  if (raw === null || raw === undefined) {
    return undefined;
  }

  const trimmed = raw.trim();
  return trimmed.length > 0 ? trimmed : undefined;
}

function normalizeOptionalNullableText(
  raw: string | null | undefined
): string | null | undefined {
  if (raw === undefined) {
    return undefined;
  }

  if (raw === null) {
    return null;
  }

  const trimmed = raw.trim();
  return trimmed.length > 0 ? trimmed : null;
}

export const interventionRecommendationAccountSummarySchema: z.ZodType<InterventionRecommendationAccountSummaryDto> =
  z.object({
    id: nonNilUuidSchema,
    externalAccountId: z.string().min(1),
    accountName: z.string().nullable(),
    segment: z.string().min(1),
    region: z.string().nullable(),
  });

export const interventionRecommendationSubscriptionSummarySchema: z.ZodType<InterventionRecommendationSubscriptionSummaryDto> =
  z.object({
    id: nonNilUuidSchema,
    externalSubscriptionId: z.string().min(1),
    planName: z.string().min(1),
    status: z.string().min(1),
    mrrAmount: z.number().min(0),
    seats: z.number().int().nullable(),
    subscriptionStartDate: isoDateField,
    subscriptionEndDate: isoDateField.nullable(),
    account: interventionRecommendationAccountSummarySchema,
  });

export const interventionRecommendationPredictionSummarySchema: z.ZodType<InterventionRecommendationPredictionSummaryDto> =
  z.object({
    id: nonNilUuidSchema,
    predictionRunId: nonNilUuidSchema,
    churnProbability: z.number().min(0).max(1),
    rankPosition: z.number().int().min(1),
    subscription: interventionRecommendationSubscriptionSummarySchema,
  });

export const interventionRecommendationDtoSchema: z.ZodType<InterventionRecommendationDto> =
  z.object({
    id: nonNilUuidSchema,
    tenantId: nonNilUuidSchema,
    churnPredictionId: nonNilUuidSchema,
    assignedToUserId: nonNilUuidSchema.nullable(),
    recommendationType: z.string().min(1),
    ruleCode: z.string().min(1),
    priorityRank: z.number().int().min(1),
    topKCutoffPct: z.number().nullable(),
    status: z.string().min(1),
    ruleContext: z.string().nullable(),
    recommendedAt: isoDateTimeOffsetField,
    updatedAt: isoDateTimeOffsetField,
    prediction: interventionRecommendationPredictionSummarySchema,
    matchedRuleCode: z.string().min(1).optional(),
    priorityLevel: z.string().min(1).optional(),
    recommendationTitle: z.string().min(1).optional(),
    recommendationReason: z.string().min(1).optional(),
    suggestedAction: z.string().min(1).optional(),
  });

export const pagedInterventionRecommendationsResponseSchema: z.ZodType<PagedInterventionRecommendationsResponse> =
  z.object({
    items: z.array(interventionRecommendationDtoSchema),
    page: z.number().int().min(1),
    pageSize: z.number().int().min(1).max(100),
    totalCount: z.number().int().min(0),
  });

export const listInterventionRecommendationsQuerySchema: z.ZodType<
  ListInterventionRecommendationsParams,
  {
    page?: string | null;
    pageSize?: string | null;
    status?: string | null;
  }
> = z.object({
  page: z
    .string()
    .nullable()
    .optional()
    .transform((value) => parsePositiveIntParam(value, 1))
    .refine((value) => Number.isInteger(value) && value >= 1, {
      message: "Sayfa numarası en az 1 olmalıdır.",
    }),
  pageSize: z
    .string()
    .nullable()
    .optional()
    .transform((value) => parsePositiveIntParam(value, 20, 100))
    .refine((value) => Number.isInteger(value) && value >= 1 && value <= 100, {
      message: "Sayfa boyutu 1 ile 100 arasında olmalıdır.",
    }),
  status: z
    .string()
    .nullable()
    .optional()
    .transform((value) => normalizeOptionalQueryString(value))
    .pipe(
      z
        .enum(INTERVENTION_RECOMMENDATION_STATUSES, {
          error:
            "Durum pending, in_progress, completed veya dismissed olmalıdır.",
        })
        .optional()
    ),
});

export const generateTopKRecommendationsRequestSchema = z.object({
  capacityPct: z
    .number({ error: "Kapasite yüzdesi sayı olmalıdır." })
    .int("Kapasite yüzdesi tam sayı olmalıdır.")
    .refine(
      (value): value is TopKCapacityPct =>
        (SUPPORTED_TOP_K_CAPACITIES as readonly number[]).includes(value),
      {
        message: "Kapasite yüzdesi 5, 10, 15 veya 20 olmalıdır.",
      }
    ),
});

export const generateTopKRecommendationsResponseSchema: z.ZodType<GenerateTopKRecommendationsResponseDto> =
  z.object({
    predictionRunId: nonNilUuidSchema,
    capacityPct: z.number().int().min(1).max(100),
    ruleCode: z.string().min(1),
    totalScored: z.number().int().min(0),
    selectedCount: z.number().int().min(0),
    createdCount: z.number().int().min(0),
    alreadyGenerated: z.boolean(),
    cutoffProbability: z.number().min(0).max(1),
  });

export const updateRecommendationAssigneeRequestSchema = z.object({
  assignedToUserId: assignedToUserIdSchema.nullable(),
});

export const updateRecommendationStatusRequestSchema = z.object({
  status: z.enum(INTERVENTION_RECOMMENDATION_STATUSES, {
    error: "Durum pending, in_progress, completed veya dismissed olmalıdır.",
  }),
  notes: z
    .string()
    .max(
      MAX_INTERVENTION_NOTES_LENGTH,
      `Notlar en fazla ${MAX_INTERVENTION_NOTES_LENGTH} karakter olabilir.`
    )
    .nullable()
    .optional()
    .transform((value) => normalizeOptionalNullableText(value)),
});

export const interventionEventDtoSchema: z.ZodType<InterventionEventDto> =
  z.object({
    id: nonNilUuidSchema,
    tenantId: nonNilUuidSchema,
    recommendationId: nonNilUuidSchema.nullable(),
    actorUserId: nonNilUuidSchema.nullable(),
    eventType: z.string().min(1),
    channel: z.string().nullable(),
    notes: z.string().nullable(),
    eventPayload: z.string().nullable(),
    occurredAt: isoDateTimeOffsetField,
    createdAt: isoDateTimeOffsetField,
  });

export const pagedInterventionEventsResponseSchema: z.ZodType<PagedInterventionEventsResponse> =
  z.object({
    items: z.array(interventionEventDtoSchema),
    page: z.number().int().min(1),
    pageSize: z.number().int().min(1).max(100),
    totalCount: z.number().int().min(0),
  });

export const listInterventionEventsQuerySchema: z.ZodType<
  ListInterventionEventsParams,
  {
    page?: string | null;
    pageSize?: string | null;
  }
> = z.object({
  page: z
    .string()
    .nullable()
    .optional()
    .transform((value) => parsePositiveIntParam(value, 1))
    .refine((value) => Number.isInteger(value) && value >= 1, {
      message: "Sayfa numarası en az 1 olmalıdır.",
    }),
  pageSize: z
    .string()
    .nullable()
    .optional()
    .transform((value) => parsePositiveIntParam(value, 20, 100))
    .refine((value) => Number.isInteger(value) && value >= 1 && value <= 100, {
      message: "Sayfa boyutu 1 ile 100 arasında olmalıdır.",
    }),
});

export const createInterventionEventRequestSchema: z.ZodType<
  CreateInterventionEventInput,
  {
    eventType: string;
    channel: string;
    notes?: string | null;
    eventPayload?: string | null;
  }
> = z.object({
  eventType: z.enum(INTERVENTION_USER_EVENT_TYPES, {
    error: "Olay türü contacted veya offer_sent olmalıdır.",
  }),
  channel: z.enum(INTERVENTION_USER_EVENT_CHANNELS, {
    error: "Kanal email, call, meeting veya in_app olmalıdır.",
  }),
  notes: z
    .string()
    .max(
      MAX_INTERVENTION_NOTES_LENGTH,
      `Notlar en fazla ${MAX_INTERVENTION_NOTES_LENGTH} karakter olabilir.`
    )
    .nullable()
    .optional()
    .transform((value) => normalizeOptionalNullableText(value)),
  eventPayload: z
    .string()
    .nullable()
    .optional()
    .transform((value) => normalizeOptionalNullableText(value)),
});

export const predictionOutcomeDtoSchema: z.ZodType<PredictionOutcomeDto> =
  z.object({
    id: nonNilUuidSchema,
    tenantId: nonNilUuidSchema,
    churnPredictionId: nonNilUuidSchema,
    observedChurn: z.boolean(),
    outcomeDate: isoDateField.nullable(),
    observedAt: isoDateTimeOffsetField,
    outcomeSource: z.string().min(1),
    createdAt: isoDateTimeOffsetField,
  });

export const createPredictionOutcomeRequestSchema: z.ZodType<
  CreatePredictionOutcomeInput,
  {
    observedChurn: boolean;
    outcomeDate: string | null;
    outcomeSource: string;
  }
> = z
  .object({
    observedChurn: z.boolean({
      error: "Gözlemlenen kayıp durumu (Evet/Hayır) zorunludur.",
    }),
    outcomeDate: z
      .string()
      .nullable()
      .transform((value) => {
        if (value === null) {
          return null;
        }
        const trimmed = value.trim();
        return trimmed.length > 0 ? trimmed : null;
      })
      .refine((value) => value === null || isValidIsoDate(value), {
        message: "Sonuç tarihi geçerli bir YYYY-MM-DD biçiminde olmalıdır.",
      }),
    outcomeSource: z
      .string({ error: "Sonuç kaynağı zorunludur." })
      .trim()
      .min(1, "Sonuç kaynağı boş olamaz.")
      .max(
        MAX_OUTCOME_SOURCE_LENGTH,
        `Sonuç kaynağı en fazla ${MAX_OUTCOME_SOURCE_LENGTH} karakter olabilir.`
      ),
  })
  .superRefine((data, ctx) => {
    if (data.observedChurn && data.outcomeDate === null) {
      ctx.addIssue({
        code: "custom",
        path: ["outcomeDate"],
        message: "Kayıp gözlemlendiğinde sonuç tarihi zorunludur.",
      });
    }

    if (!data.observedChurn && data.outcomeDate !== null) {
      ctx.addIssue({
        code: "custom",
        path: ["outcomeDate"],
        message: "Kayıp gözlemlenmediğinde sonuç tarihi boş bırakılmalıdır.",
      });
    }
  });

export const demoRecommendationPreviewItemSchema = z.object({
  priorityRank: z.number().int().min(1),
  churnPredictionId: nonNilUuidSchema,
  subscriptionId: nonNilUuidSchema,
  externalSubscriptionId: z.string().min(1),
  accountId: nonNilUuidSchema,
  externalAccountId: z.string().min(1),
  accountName: z.string().nullable(),
  accountSegment: z.string().nullable(),
  accountRegion: z.string().nullable(),
  planName: z.string().min(1),
  mrrAmount: z.number(),
  seats: z.number().int().nullable(),
  churnProbability: z.number().min(0).max(1),
  recommendationType: z.string().min(1),
  ruleCode: z.string().min(1),
  isReadOnlyPreview: z.literal(true),
  matchedRuleCode: z.string().min(1).optional(),
  priorityLevel: z.string().min(1).optional(),
  recommendationTitle: z.string().min(1).optional(),
  recommendationReason: z.string().min(1).optional(),
  suggestedAction: z.string().min(1).optional(),
});

export const demoRecommendationPreviewSchema = z.object({
  predictionRunId: nonNilUuidSchema,
  isPreviewOnly: z.literal(true),
  isDemo: z.literal(true),
  runType: z.literal("historical_demo"),
  modelVersion: z.string().min(1),
  observationDate: isoDateField,
  datasetCutoffDate: isoDateField,
  validationStatus: z.string().min(1),
  policyName: z.string().min(1),
  policyVersion: z.string().min(1),
  ruleCode: z.string().min(1),
  capacityPct: z.number().int().refine(
    (v) => SUPPORTED_TOP_K_CAPACITIES.includes(v as (typeof SUPPORTED_TOP_K_CAPACITIES)[number]),
    { message: "Desteklenmeyen kapasite yüzdesi." }
  ),
  totalScored: z.number().int().min(1),
  selectedCount: z.number().int().min(1),
  cutoffProbability: z.number().min(0).max(1),
  recommendationType: z.string().min(1),
  items: z.array(demoRecommendationPreviewItemSchema),
});
