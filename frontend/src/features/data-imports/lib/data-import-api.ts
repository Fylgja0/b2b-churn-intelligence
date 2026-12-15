import { tenantDataImportReportSchema } from "@/lib/validation/data-import-schemas";
import type { SelectedImportFiles } from "@/lib/validation/data-import-schemas";
import type { TenantDataImportReport } from "@/types/data-import";

export type DataImportActionResult =
  | { status: "ok"; report: TenantDataImportReport }
  | { status: "unauthorized" }
  | { status: "forbidden"; message: string }
  | { status: "conflict"; message: string }
  | { status: "error"; message: string };

function isExactJsonContentType(response: Response): boolean {
  const rawContentType = response.headers.get("content-type") ?? "";
  const mediaType = rawContentType.split(";", 1)[0]?.trim().toLowerCase() ?? "";
  return mediaType === "application/json" || mediaType === "application/problem+json";
}

async function readProblemDetail(response: Response): Promise<string | null> {
  if (!isExactJsonContentType(response)) {
    return null;
  }

  try {
    const body = (await response.json()) as {
      detail?: unknown;
      title?: unknown;
    };
    if (typeof body.detail === "string" && body.detail.trim().length > 0) {
      return body.detail.trim();
    }
    if (typeof body.title === "string" && body.title.trim().length > 0) {
      return body.title.trim();
    }
  } catch {
    return null;
  }

  return null;
}

export function buildImportFormData(files: SelectedImportFiles): FormData {
  const formData = new FormData();
  if (files.plansFile) {
    formData.append("plansFile", files.plansFile, files.plansFile.name);
  }
  if (files.accountsFile) {
    formData.append("accountsFile", files.accountsFile, files.accountsFile.name);
  }
  if (files.subscriptionsFile) {
    formData.append(
      "subscriptionsFile",
      files.subscriptionsFile,
      files.subscriptionsFile.name
    );
  }
  return formData;
}

export async function submitDataImportRequest(
  mode: "preview" | "apply",
  files: SelectedImportFiles,
  fetchImpl: typeof fetch = fetch
): Promise<DataImportActionResult> {
  const endpoint =
    mode === "apply" ? "/api/data-imports/apply" : "/api/data-imports/preview";

  let response: Response;
  try {
    response = await fetchImpl(endpoint, {
      method: "POST",
      body: buildImportFormData(files),
      credentials: "same-origin",
      cache: "no-store",
    });
  } catch {
    return {
      status: "error",
      message:
        "Ağ hatası nedeniyle veri içe aktarma isteği gönderilemedi. Bağlantınızı kontrol edip tekrar deneyin.",
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (!response.ok) {
    const detail = await readProblemDetail(response);

    if (response.status === 403) {
      return {
        status: "forbidden",
        message:
          detail ??
          "Bu çalışma alanında CSV veri içe aktarma yetkiniz bulunmuyor.",
      };
    }

    if (response.status === 404) {
      return {
        status: "error",
        message:
          detail ??
          "Aktif çalışma alanı bulunamadı veya bu işlem için erişiminiz yok.",
      };
    }

    if (response.status === 409) {
      return {
        status: "conflict",
        message:
          detail ??
          "Eşzamanlı bir içe aktarma veya mevcut kayıtlarla çakışma oluştu. Lütfen yeni bir önizleme alarak tekrar deneyin.",
      };
    }

    if (response.status === 413) {
      return {
        status: "error",
        message:
          detail ??
          "Toplam multipart yük boyutu 10 MiB sınırını aşıyor.",
      };
    }

    return {
      status: "error",
      message:
        detail ??
        (response.status === 400
          ? "Yüklenen CSV dosyaları doğrulanamadı. Başlıkları ve alan biçimlerini kontrol edin."
          : "Veri içe aktarma işlemi sırasında beklenmeyen bir hata oluştu."),
    };
  }

  if (!isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan geçerli JSON yanıtı alınamadı.",
    };
  }

  try {
    const raw: unknown = await response.json();
    const parsed = tenantDataImportReportSchema.safeParse(raw);
    if (!parsed.success) {
      return {
        status: "error",
        message: "Sunucudan beklenen içe aktarma raporu biçimi alınamadı.",
      };
    }

    return { status: "ok", report: parsed.data };
  } catch {
    return {
      status: "error",
      message: "Sunucu yanıtı çözümlenemedi.",
    };
  }
}
