import { z } from "zod";

const NIL_UUID = "00000000-0000-0000-0000-000000000000";
const ISO_DATE_PATTERN = /^\d{4}-\d{2}-\d{2}$/;

export const modelVersionIdSchema = z
  .string()
  .trim()
  .uuid("Geçerli bir model sürümü kimliği girin.")
  .refine(
    (value) => value.toLowerCase() !== NIL_UUID,
    "Geçerli bir model sürümü kimliği girin."
  );

export const modelVersionDtoSchema = z.object({
  id: modelVersionIdSchema,
  version: z.string().min(1),
  modelName: z.string().min(1),
  configurationKey: z.string().min(1),
  targetName: z.string().min(1),
  calibrationMethod: z.string().min(1),
  scenario: z.string().min(1),
  observationDate: z.string().regex(ISO_DATE_PATTERN),
  datasetCutoffDate: z.string().regex(ISO_DATE_PATTERN),
  validationStatus: z.string().min(1),
  isActive: z.boolean(),
  createdAt: z.string().min(1),
});

export const pagedModelVersionsResponseSchema = z.object({
  items: z.array(modelVersionDtoSchema),
  page: z.number().int().min(1),
  pageSize: z.number().int().min(1),
  totalCount: z.number().int().min(0),
});

function emptyToUndefined(value: unknown): unknown {
  if (typeof value !== "string") {
    return value ?? undefined;
  }

  const trimmed = value.trim();
  return trimmed.length === 0 ? undefined : trimmed;
}

function parseOptionalBoolean(value: unknown): unknown {
  const normalized = emptyToUndefined(value);
  if (normalized === undefined) {
    return undefined;
  }

  if (typeof normalized === "boolean") {
    return normalized;
  }

  if (typeof normalized === "string") {
    const lower = normalized.toLowerCase();
    if (lower === "true") return true;
    if (lower === "false") return false;
  }

  return value;
}

export const listModelVersionsQuerySchema = z.object({
  page: z.preprocess(
    emptyToUndefined,
    z.coerce
      .number()
      .int("Sayfa numarası tam sayı olmalıdır.")
      .min(1, "Sayfa numarası en az 1 olmalıdır.")
      .default(1)
  ),
  pageSize: z.preprocess(
    emptyToUndefined,
    z.coerce
      .number()
      .int("Sayfa boyutu tam sayı olmalıdır.")
      .min(1, "Sayfa boyutu en az 1 olmalıdır.")
      .max(100, "Sayfa boyutu en fazla 100 olabilir.")
      .default(20)
  ),
  modelName: z.preprocess(
    emptyToUndefined,
    z.string().max(128, "Model adı en fazla 128 karakter olabilir.").optional()
  ),
  configurationKey: z.preprocess(
    emptyToUndefined,
    z
      .string()
      .max(128, "Konfigürasyon anahtarı en fazla 128 karakter olabilir.")
      .optional()
  ),
  isActive: z.preprocess(
    parseOptionalBoolean,
    z
      .boolean({
        error: "Aktiflik filtresi yalnızca true veya false olabilir.",
      })
      .optional()
  ),
});
