import { z } from "zod";

export const MAX_TOTAL_MULTIPART_BYTES = 10 * 1024 * 1024; // 10 MiB total HTTP request
export const MAX_CSV_ROWS_PER_FILE = 50_000;

const IMPORT_ALLOWED_ROLES = new Set(["owner", "admin", "analyst"]);

export function canImportForTenantRole(role: string): boolean {
  return IMPORT_ALLOWED_ROLES.has(role);
}

export const skippedRecordInfoSchema = z.object({
  entityType: z.string(),
  externalId: z.string(),
  reason: z.string(),
});

export const tenantDataImportReportSchema = z.object({
  tenantId: z.string().uuid(),
  applied: z.boolean(),
  totalPlanRows: z.number().int().nonnegative(),
  totalAccountRows: z.number().int().nonnegative(),
  importableAccounts: z.number().int().nonnegative(),
  existingAccounts: z.number().int().nonnegative(),
  accountsToCreate: z.number().int().nonnegative(),
  accountsCreated: z.number().int().nonnegative(),
  totalSubscriptionRows: z.number().int().nonnegative(),
  importableSubscriptions: z.number().int().nonnegative(),
  existingSubscriptions: z.number().int().nonnegative(),
  subscriptionsToCreate: z.number().int().nonnegative(),
  subscriptionsCreated: z.number().int().nonnegative(),
  skippedRecords: z.array(skippedRecordInfoSchema),
});

export interface SelectedImportFiles {
  plansFile: File | null;
  accountsFile: File | null;
  subscriptionsFile: File | null;
}

export interface FileSelectionValidationResult {
  valid: boolean;
  error?: string;
}

export function isCsvFileName(fileName: string): boolean {
  const trimmed = fileName.trim();
  return trimmed.length > 4 && trimmed.toLowerCase().endsWith(".csv");
}

export function validateSelectedImportFiles(
  files: SelectedImportFiles
): FileSelectionValidationResult {
  const entries: Array<[string, File | null]> = [
    ["plansFile (plans.csv)", files.plansFile],
    ["accountsFile (accounts.csv)", files.accountsFile],
    ["subscriptionsFile (subscriptions.csv)", files.subscriptionsFile],
  ];

  let totalBytes = 0;

  for (const [label, file] of entries) {
    if (!file) {
      return {
        valid: false,
        error: `${label} dosyası seçilmelidir.`,
      };
    }

    if (!isCsvFileName(file.name)) {
      return {
        valid: false,
        error: `${label} için yalnızca .csv uzantılı dosya seçilebilir.`,
      };
    }

    if (file.size <= 0) {
      return {
        valid: false,
        error: `${label} boş olamaz.`,
      };
    }

    totalBytes += file.size;
  }

  if (totalBytes > MAX_TOTAL_MULTIPART_BYTES) {
    return {
      valid: false,
      error:
        "Seçilen üç dosyanın toplam boyutu 10 MiB sınırını aşıyor. (Multipart başlık yükü de bu sınıra dahildir.)",
    };
  }

  return { valid: true };
}
