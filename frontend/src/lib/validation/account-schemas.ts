import { z } from "zod";
import type {
  AccountDto,
  CreateAccountPayload,
  ListAccountsParams,
  PagedAccountsResponse,
  UpdateAccountPayload,
} from "@/types/account";

const NIL_UUID = "00000000-0000-0000-0000-000000000000";
const ISO_DATE_REGEX = /^\d{4}-\d{2}-\d{2}$/;

export function isValidIsoDate(value: string): boolean {
  if (!ISO_DATE_REGEX.test(value) || value === "0001-01-01") {
    return false;
  }

  const [yearStr, monthStr, dayStr] = value.split("-");
  const year = Number(yearStr);
  const month = Number(monthStr);
  const day = Number(dayStr);

  if (year < 1 || year > 9999 || month < 1 || month > 12 || day < 1) {
    return false;
  }

  const isLeapYear =
    year % 4 === 0 && (year % 100 !== 0 || year % 400 === 0);

  const daysInMonth = [
    31,
    isLeapYear ? 29 : 28,
    31,
    30,
    31,
    30,
    31,
    31,
    30,
    31,
    30,
    31,
  ] as const;

  return day <= daysInMonth[month - 1];
}

export function isValidJsonString(value: string): boolean {
  try {
    JSON.parse(value);
    return true;
  } catch {
    return false;
  }
}

export const accountIdSchema = z
  .string({ error: "Hesap kimliği zorunludur." })
  .pipe(z.uuid("Geçerli bir hesap kimliği (UUID) girin."))
  .refine((value) => value.toLowerCase() !== NIL_UUID, {
    message: "Hesap kimliği boş UUID olamaz.",
  });

const isoDateField = z
  .string({ error: "Tarih alanı zorunludur." })
  .trim()
  .refine(isValidIsoDate, {
    message: "Tarih geçerli bir YYYY-MM-DD biçiminde olmalıdır.",
  });

const nullableTrimmedText = z
  .string()
  .trim()
  .nullable()
  .optional()
  .transform((value) => (value === undefined || value === "" ? null : value));

const nullableMetadataField = z
  .string()
  .nullable()
  .optional()
  .transform((value) => (value === undefined ? null : value))
  .refine((value) => value === null || isValidJsonString(value), {
    message: "Metadata alanı geçerli bir JSON metni veya null olmalıdır.",
  });

const accountWriteBaseSchema = z
  .object({
    externalAccountId: z
      .string({ error: "Harici hesap kimliği zorunludur." })
      .trim()
      .min(1, "Harici hesap kimliği boş olamaz."),
    accountName: nullableTrimmedText,
    segment: z
      .string({ error: "Segment alanı zorunludur." })
      .trim()
      .min(1, "Segment alanı boş olamaz."),
    acquisitionChannel: z
      .string({ error: "Kazanım kanalı zorunludur." })
      .trim()
      .min(1, "Kazanım kanalı boş olamaz."),
    region: nullableTrimmedText,
    accountCreatedDate: isoDateField,
    metadata: nullableMetadataField,
  })
  .strict();

export const createAccountSchema: z.ZodType<CreateAccountPayload> =
  accountWriteBaseSchema;

export const updateAccountSchema: z.ZodType<UpdateAccountPayload> =
  accountWriteBaseSchema;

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

export const listAccountsQuerySchema = z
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
    segment: z
      .string()
      .trim()
      .nullable()
      .optional()
      .transform((value) => (value ? value : undefined)),
    acquisitionChannel: z
      .string()
      .trim()
      .nullable()
      .optional()
      .transform((value) => (value ? value : undefined)),
  })
  .transform(
    (data): Required<Pick<ListAccountsParams, "page" | "pageSize">> &
      Pick<ListAccountsParams, "segment" | "acquisitionChannel"> => ({
      page: data.page,
      pageSize: data.pageSize,
      ...(data.segment ? { segment: data.segment } : {}),
      ...(data.acquisitionChannel
        ? { acquisitionChannel: data.acquisitionChannel }
        : {}),
    })
  );

export const accountDtoSchema: z.ZodType<AccountDto> = z.object({
  id: accountIdSchema,
  tenantId: z.uuid(),
  externalAccountId: z.string().min(1),
  accountName: z.string().nullable(),
  segment: z.string().min(1),
  acquisitionChannel: z.string().min(1),
  region: z.string().nullable(),
  accountCreatedDate: isoDateField,
  metadata: z.string().nullable(),
  createdAt: z.string().min(1),
  updatedAt: z.string().min(1),
});

export const pagedAccountsResponseSchema: z.ZodType<PagedAccountsResponse> =
  z.object({
    items: z.array(accountDtoSchema),
    page: z.number().int().min(1),
    pageSize: z.number().int().min(1).max(100),
    totalCount: z.number().int().min(0),
  });
