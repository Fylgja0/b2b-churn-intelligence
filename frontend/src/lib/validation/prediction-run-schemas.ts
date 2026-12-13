import { z } from "zod";
import { isValidIsoDate } from "@/lib/validation/account-schemas";
import type {
  ChurnPredictionAccountSummaryDto,
  ChurnPredictionDto,
  ChurnPredictionSubscriptionSummaryDto,
  HistoricalCohortSummaryDto,
  ListChurnPredictionsParams,
  ListPredictionRunsParams,
  PagedChurnPredictionsResponse,
  PagedPredictionRunsResponse,
  PredictionRunDto,
  PredictionRunModelVersionSummaryDto,
} from "@/types/prediction-run";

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

export const modelVersionIdSchema = z
  .string({ error: "Model sürüm kimliği zorunludur." })
  .pipe(z.uuid("Geçerli bir model sürüm kimliği (UUID) girin."))
  .refine((value) => value.toLowerCase() !== NIL_UUID, {
    message: "Model sürüm kimliği boş UUID olamaz.",
  });

export const predictionRunIdSchema = z
  .string({ error: "Tahmin çalıştırması kimliği zorunludur." })
  .pipe(z.uuid("Geçerli bir tahmin çalıştırması kimliği (UUID) girin."))
  .refine((value) => value.toLowerCase() !== NIL_UUID, {
    message: "Tahmin çalıştırması kimliği boş UUID olamaz.",
  });

export const predictionRunModelVersionSummarySchema: z.ZodType<PredictionRunModelVersionSummaryDto> =
  z.object({
    version: z.string().min(1),
    modelName: z.string().min(1),
    configurationKey: z.string().min(1),
    targetName: z.string().min(1),
    calibrationMethod: z.string().min(1),
    scenario: z.string().min(1),
    validationStatus: z.string().min(1),
    isActive: z.boolean(),
  });

const SHA256_HEX_REGEX = /^[0-9a-f]{64}$/;

const isoDateTimeOffsetField = z.iso.datetime({ offset: true });

export const predictionRunDtoSchema: z.ZodType<PredictionRunDto> = z.object({
  id: nonNilUuidSchema,
  tenantId: nonNilUuidSchema,
  modelVersionId: nonNilUuidSchema,
  modelVersion: predictionRunModelVersionSummarySchema,
  runType: z.string().min(1),
  observationDate: isoDateField,
  status: z.string().min(1),
  totalScored: z.number().int().min(0),
  errorMessage: z.string().nullable(),
  startedAt: isoDateTimeOffsetField.nullable(),
  completedAt: isoDateTimeOffsetField.nullable(),
  createdAt: isoDateTimeOffsetField,
});

export const pagedPredictionRunsResponseSchema: z.ZodType<PagedPredictionRunsResponse> =
  z.object({
    items: z.array(predictionRunDtoSchema),
    page: z.number().int().min(1),
    pageSize: z.number().int().min(1).max(100),
    totalCount: z.number().int().min(0),
  });

export const historicalCohortSummaryDtoSchema: z.ZodType<HistoricalCohortSummaryDto> =
  z.object({
    modelVersion: z.string().min(1),
    artifactSha256: z
      .string()
      .regex(
        SHA256_HEX_REGEX,
        "Artifact SHA-256 değeri 64 karakterli küçük harfli hex olmalıdır."
      ),
    observationDate: isoDateField,
    datasetCutoffDate: isoDateField,
    totalSubscriptions: z.number().int().min(0),
    eligibleSubscriptions: z.number().int().min(0),
    excludedStartedAfterObservationDate: z.number().int().min(0),
    excludedEndedOnOrBeforeObservationDate: z.number().int().min(0),
    preparedRecordCount: z.number().int().min(0),
    validationStatus: z.string().min(1),
    runType: z.string().min(1),
    isDemo: z.boolean(),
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

export const listPredictionRunsQuerySchema: z.ZodType<
  ListPredictionRunsParams,
  {
    page?: string | null;
    pageSize?: string | null;
    status?: string | null;
    runType?: string | null;
    modelVersionId?: string | null;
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
    .transform((value) => normalizeOptionalQueryString(value)),
  runType: z
    .string()
    .nullable()
    .optional()
    .transform((value) => normalizeOptionalQueryString(value)),
  modelVersionId: z
    .string()
    .nullable()
    .optional()
    .transform((value) => normalizeOptionalQueryString(value))
    .refine(
      (value) =>
        value === undefined || modelVersionIdSchema.safeParse(value).success,
      {
        message: "Geçerli bir model sürüm kimliği (UUID) girin.",
      }
    ),
});

export const churnPredictionAccountSummarySchema: z.ZodType<ChurnPredictionAccountSummaryDto> =
  z.object({
    id: nonNilUuidSchema,
    externalAccountId: z.string().min(1),
    accountName: z.string().nullable(),
    segment: z.string().min(1),
    region: z.string().nullable(),
  });

export const churnPredictionSubscriptionSummarySchema: z.ZodType<ChurnPredictionSubscriptionSummaryDto> =
  z.object({
    id: nonNilUuidSchema,
    externalSubscriptionId: z.string().min(1),
    planName: z.string().min(1),
    status: z.string().min(1),
    mrrAmount: z.number().min(0),
    seats: z.number().int().nullable(),
    subscriptionStartDate: isoDateField,
    subscriptionEndDate: isoDateField.nullable(),
    account: churnPredictionAccountSummarySchema,
  });

export const churnPredictionDtoSchema: z.ZodType<ChurnPredictionDto> = z.object(
  {
    id: nonNilUuidSchema,
    tenantId: nonNilUuidSchema,
    predictionRunId: nonNilUuidSchema,
    subscriptionId: nonNilUuidSchema,
    churnProbability: z.number().min(0).max(1),
    rankPosition: z.number().int().min(1),
    scoredAt: isoDateTimeOffsetField,
    createdAt: isoDateTimeOffsetField,
    subscription: churnPredictionSubscriptionSummarySchema,
  }
);

export const pagedChurnPredictionsResponseSchema: z.ZodType<PagedChurnPredictionsResponse> =
  z.object({
    items: z.array(churnPredictionDtoSchema),
    page: z.number().int().min(1),
    pageSize: z.number().int().min(1).max(100),
    totalCount: z.number().int().min(0),
  });

export const MAX_CHURN_PREDICTION_SEARCH_LENGTH = 200;

export const CHURN_PREDICTION_SORT_FIELDS = [
  "rank",
  "churnProbability",
  "mrr",
  "scoredAt",
] as const;

export const CHURN_PREDICTION_SORT_DIRECTIONS = ["asc", "desc"] as const;

const STRICT_DECIMAL_PATTERN = /^-?(?:\d+(?:\.\d+)?|\.\d+)$/;

function parseOptionalProbabilityParam(
  raw: string | null | undefined
): number | undefined {
  if (raw === null || raw === undefined) {
    return undefined;
  }

  const trimmed = raw.trim();
  if (trimmed.length === 0) {
    return undefined;
  }

  if (!STRICT_DECIMAL_PATTERN.test(trimmed)) {
    return Number.NaN;
  }

  const parsed = Number(trimmed);
  return Number.isFinite(parsed) ? parsed : Number.NaN;
}

export const listChurnPredictionsQuerySchema: z.ZodType<
  ListChurnPredictionsParams,
  {
    page?: string | null;
    pageSize?: string | null;
    search?: string | null;
    minProbability?: string | null;
    maxProbability?: string | null;
    sortBy?: string | null;
    sortDirection?: string | null;
  }
> = z
  .object({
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
    search: z
      .string()
      .nullable()
      .optional()
      .transform((value) => normalizeOptionalQueryString(value))
      .refine(
        (value) =>
          value === undefined ||
          value.length <= MAX_CHURN_PREDICTION_SEARCH_LENGTH,
        {
          message: `Arama metni en fazla ${MAX_CHURN_PREDICTION_SEARCH_LENGTH} karakter olabilir.`,
        }
      ),
    minProbability: z
      .string()
      .nullable()
      .optional()
      .transform((value) => parseOptionalProbabilityParam(value))
      .refine(
        (value) =>
          value === undefined ||
          (Number.isFinite(value) && value >= 0 && value <= 1),
        {
          message: "Minimum olasılık 0 ile 1 arasında geçerli bir sayı olmalıdır.",
        }
      ),
    maxProbability: z
      .string()
      .nullable()
      .optional()
      .transform((value) => parseOptionalProbabilityParam(value))
      .refine(
        (value) =>
          value === undefined ||
          (Number.isFinite(value) && value >= 0 && value <= 1),
        {
          message: "Maksimum olasılık 0 ile 1 arasında geçerli bir sayı olmalıdır.",
        }
      ),
    sortBy: z
      .string()
      .nullable()
      .optional()
      .transform((value) => normalizeOptionalQueryString(value))
      .pipe(
        z
          .enum(CHURN_PREDICTION_SORT_FIELDS, {
            error:
              "Sıralama alanı rank, churnProbability, mrr veya scoredAt olmalıdır.",
          })
          .optional()
      ),
    sortDirection: z
      .string()
      .nullable()
      .optional()
      .transform((value) => normalizeOptionalQueryString(value))
      .pipe(
        z
          .enum(CHURN_PREDICTION_SORT_DIRECTIONS, {
            error: "Sıralama yönü asc veya desc olmalıdır.",
          })
          .optional()
      ),
  })
  .superRefine((data, ctx) => {
    if (
      data.minProbability !== undefined &&
      data.maxProbability !== undefined &&
      data.minProbability > data.maxProbability
    ) {
      ctx.addIssue({
        code: "custom",
        path: ["minProbability"],
        message: "Minimum olasılık, maksimum olasılıktan büyük olamaz.",
      });
    }
  });
