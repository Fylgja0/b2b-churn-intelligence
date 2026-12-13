import { z } from "zod";
import {
  accountIdSchema,
  isValidIsoDate,
  isValidJsonString,
} from "@/lib/validation/account-schemas";
import type {
  CreateSubscriptionPayload,
  ListSubscriptionsParams,
  PagedSubscriptionsResponse,
  SubscriptionDto,
  SubscriptionStatus,
  UpdateSubscriptionPayload,
} from "@/types/subscription";

const NIL_UUID = "00000000-0000-0000-0000-000000000000";
const MAX_MRR_AMOUNT = 9_999_999_999.99;

export const SUBSCRIPTION_STATUSES = [
  "active",
  "cancelled",
  "paused",
  "trial",
] as const satisfies readonly SubscriptionStatus[];

export const subscriptionStatusSchema: z.ZodType<SubscriptionStatus> = z.enum(
  SUBSCRIPTION_STATUSES,
  {
    error:
      "Durum yalnızca active, cancelled, paused veya trial değerlerinden biri olabilir.",
  }
);

export const subscriptionIdSchema = z
  .string({ error: "Abonelik kimliği zorunludur." })
  .pipe(z.uuid("Geçerli bir abonelik kimliği (UUID) girin."))
  .refine((value) => value.toLowerCase() !== NIL_UUID, {
    message: "Abonelik kimliği boş UUID olamaz.",
  });

function hasAtMostTwoDecimals(value: number): boolean {
  return Math.abs(Math.round(value * 100) - value * 100) < 1e-6;
}

const mrrAmountField = z
  .number({ error: "MRR tutarı geçerli bir sayı olmalıdır." })
  .finite("MRR tutarı geçerli bir sayı olmalıdır.")
  .min(0, "MRR tutarı 0 veya daha büyük olmalıdır.")
  .max(
    MAX_MRR_AMOUNT,
    "MRR tutarı en fazla 9.999.999.999,99 olabilir."
  )
  .refine(hasAtMostTwoDecimals, {
    message: "MRR tutarı en fazla iki ondalık basamak içerebilir.",
  });

const nullableSeatsField = z
  .number({ error: "Koltuk sayısı pozitif bir tam sayı olmalıdır." })
  .int("Koltuk sayısı tam sayı olmalıdır.")
  .positive("Koltuk sayısı pozitif bir tam sayı olmalıdır.")
  .nullable()
  .optional()
  .transform((value) => (value === undefined ? null : value));

const requiredIsoDateField = z
  .string({ error: "Başlangıç tarihi zorunludur." })
  .trim()
  .refine(isValidIsoDate, {
    message: "Başlangıç tarihi geçerli bir YYYY-MM-DD biçiminde olmalıdır.",
  });

const nullableIsoDateField = z
  .string()
  .trim()
  .nullable()
  .optional()
  .transform((value) => (value === undefined || value === "" ? null : value))
  .refine((value) => value === null || isValidIsoDate(value), {
    message: "Bitiş tarihi geçerli bir YYYY-MM-DD biçiminde olmalıdır.",
  });

const nullableMetadataField = z
  .string()
  .nullable()
  .optional()
  .transform((value) => (value === undefined ? null : value))
  .refine((value) => value === null || isValidJsonString(value), {
    message: "Metadata alanı geçerli bir JSON metni veya null olmalıdır.",
  });

const subscriptionMutableFields = {
  externalSubscriptionId: z
    .string({ error: "Harici abonelik kimliği zorunludur." })
    .trim()
    .min(1, "Harici abonelik kimliği boş olamaz."),
  planName: z
    .string({ error: "Plan adı zorunludur." })
    .trim()
    .min(1, "Plan adı boş olamaz."),
  status: subscriptionStatusSchema,
  mrrAmount: mrrAmountField,
  seats: nullableSeatsField,
  subscriptionStartDate: requiredIsoDateField,
  subscriptionEndDate: nullableIsoDateField,
  metadata: nullableMetadataField,
};

export const createSubscriptionSchema: z.ZodType<CreateSubscriptionPayload> = z
  .object({
    accountId: accountIdSchema,
    ...subscriptionMutableFields,
  })
  .strict()
  .refine(
    (data) =>
      data.subscriptionEndDate === null ||
      data.subscriptionEndDate >= data.subscriptionStartDate,
    {
      path: ["subscriptionEndDate"],
      message: "Bitiş tarihi başlangıç tarihinden önce olamaz.",
    }
  );

export const updateSubscriptionSchema: z.ZodType<UpdateSubscriptionPayload> = z
  .object(subscriptionMutableFields)
  .strict()
  .refine(
    (data) =>
      data.subscriptionEndDate === null ||
      data.subscriptionEndDate >= data.subscriptionStartDate,
    {
      path: ["subscriptionEndDate"],
      message: "Bitiş tarihi başlangıç tarihinden önce olamaz.",
    }
  );

function parsePositiveIntParam(
  raw: string | null | undefined,
  defaultValue: number,
  maxValue?: number
): number | typeof Number.NaN {
  if (raw === null || raw === undefined || raw.trim() === "") {
    return defaultValue;
  }

  if (!/^\d+$/.test(raw.trim())) {
    return Number.NaN;
  }

  const parsed = Number.parseInt(raw.trim(), 10);
  if (!Number.isSafeInteger(parsed) || parsed < 1) {
    return Number.NaN;
  }

  if (maxValue !== undefined && parsed > maxValue) {
    return Number.NaN;
  }

  return parsed;
}

export const listSubscriptionsQuerySchema = z
  .object({
    page: z
      .string()
      .nullable()
      .optional()
      .transform((value) => parsePositiveIntParam(value, 1))
      .refine((value) => Number.isSafeInteger(value) && value >= 1, {
        message: "Sayfa numarası en az 1 olmalıdır.",
      }),
    pageSize: z
      .string()
      .nullable()
      .optional()
      .transform((value) => parsePositiveIntParam(value, 20, 100))
      .refine(
        (value) => Number.isSafeInteger(value) && value >= 1 && value <= 100,
        {
          message: "Sayfa boyutu 1 ile 100 arasında olmalıdır.",
        }
      ),
    accountId: z
      .string()
      .trim()
      .nullable()
      .optional()
      .transform((value) => (value ? value : undefined))
      .refine(
        (value) =>
          value === undefined || accountIdSchema.safeParse(value).success,
        {
          message: "Geçerli bir hesap kimliği (UUID) girin.",
        }
      ),
    status: z
      .string()
      .trim()
      .nullable()
      .optional()
      .transform((value) => (value ? value : undefined))
      .refine(
        (value) =>
          value === undefined ||
          subscriptionStatusSchema.safeParse(value).success,
        {
          message:
            "Durum yalnızca active, cancelled, paused veya trial değerlerinden biri olabilir.",
        }
      ),
  })
  .transform(
    (data): Required<Pick<ListSubscriptionsParams, "page" | "pageSize">> &
      Pick<ListSubscriptionsParams, "accountId" | "status"> => ({
      page: data.page,
      pageSize: data.pageSize,
      ...(data.accountId ? { accountId: data.accountId } : {}),
      ...(data.status ? { status: data.status as SubscriptionStatus } : {}),
    })
  );

export const subscriptionDtoSchema: z.ZodType<SubscriptionDto> = z.object({
  id: subscriptionIdSchema,
  tenantId: z.uuid(),
  accountId: accountIdSchema,
  externalSubscriptionId: z.string().min(1),
  planName: z.string().min(1),
  status: subscriptionStatusSchema,
  mrrAmount: z.number().finite().min(0).max(MAX_MRR_AMOUNT),
  seats: z.number().int().positive().nullable(),
  subscriptionStartDate: requiredIsoDateField,
  subscriptionEndDate: z
    .string()
    .refine(isValidIsoDate)
    .nullable(),
  metadata: z.string().nullable(),
  createdAt: z.string().min(1),
  updatedAt: z.string().min(1),
});

export const pagedSubscriptionsResponseSchema: z.ZodType<PagedSubscriptionsResponse> =
  z.object({
    items: z.array(subscriptionDtoSchema),
    page: z.number().int().min(1),
    pageSize: z.number().int().min(1).max(100),
    totalCount: z.number().int().min(0),
  });
