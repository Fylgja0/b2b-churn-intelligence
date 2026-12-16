import type { StatusTone } from "@/components/shared/status-badge";
import {
  modelVersionDtoSchema,
  modelVersionIdSchema,
  pagedModelVersionsResponseSchema,
} from "@/lib/validation/model-version-schemas";
import type {
  ListModelVersionsParams,
  ModelVersionDto,
  PagedModelVersionsResponse,
} from "@/types/model-version";

export const MODEL_ACTIVE_FILTER_OPTIONS = [
  { value: "", label: "Tümü" },
  { value: "true", label: "Yalnızca Aktif" },
  { value: "false", label: "Pasif Sürümler" },
] as const;

const dateTimeFormatter = new Intl.DateTimeFormat("tr-TR", {
  dateStyle: "medium",
  timeStyle: "short",
});

export function formatIsoDateToDisplay(isoDate: string): string {
  const parts = isoDate.split("-");
  if (parts.length !== 3) {
    return isoDate;
  }

  const [year, month, day] = parts;
  return `${day}.${month}.${year}`;
}

export function formatDateTimeToDisplay(isoDateTime: string): string {
  const parsed = new Date(isoDateTime);
  if (Number.isNaN(parsed.getTime())) {
    return isoDateTime;
  }

  return dateTimeFormatter.format(parsed);
}

export function getModelGovernanceStatusMeta(validationStatus: string): {
  label: string;
  tone: StatusTone;
  description: string;
} {
  switch (validationStatus.trim()) {
    case "validated":
      return {
        label: "Yönetişim: Doğrulanmış (validated)",
        tone: "success",
        description:
          "Kayıt defterinde terfi için uygun işaretlenmiştir; ancak bu etiket tek başına bağımsız zamansal doğrulama veya üretim kabulü anlamına gelmez.",
      };
    case "prototype_historical_demo_candidate":
      return {
        label: "Deneysel Prototip (demo adayı)",
        tone: "warning",
        description:
          "Tarihsel demo adayı olarak işaretlenmiştir. Bağımsız dış doğrulama veya üretim kabulü yoktur.",
      };
    case "unvalidated":
      return {
        label: "Doğrulanmamış",
        tone: "neutral",
        description:
          "Henüz yönetişim doğrulaması tamamlanmamış kayıt.",
      };
    default:
      return {
        label: validationStatus.trim() || "Bilinmeyen Durum",
        tone: "neutral",
        description:
          "Yönetişim durumu yalnızca kayıt defteri iş akışı bilgisini yansıtır.",
      };
  }
}

export function isPrototypeModelVersion(model: ModelVersionDto): boolean {
  return (
    model.validationStatus.trim() === "prototype_historical_demo_candidate" ||
    model.version.toLowerCase().includes("prototype")
  );
}

function isExactJsonContentType(response: Response): boolean {
  const rawContentType = response.headers.get("content-type") ?? "";
  const mediaType = rawContentType.split(";", 1)[0]?.trim().toLowerCase() ?? "";
  return mediaType === "application/json";
}

function buildModelVersionsQueryUrl(params: ListModelVersionsParams): string {
  const searchParams = new URLSearchParams({
    page: String(params.page ?? 1),
    pageSize: String(params.pageSize ?? 20),
  });

  if (params.modelName?.trim()) {
    searchParams.set("modelName", params.modelName.trim());
  }

  if (params.configurationKey?.trim()) {
    searchParams.set("configurationKey", params.configurationKey.trim());
  }

  if (typeof params.isActive === "boolean") {
    searchParams.set("isActive", String(params.isActive));
  }

  return `/api/model-versions?${searchParams.toString()}`;
}

export type FetchModelVersionsResult =
  | { status: "ok"; data: PagedModelVersionsResponse }
  | { status: "unauthorized" }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export async function fetchModelVersionsRequest(
  params: ListModelVersionsParams = {},
  signal?: AbortSignal
): Promise<FetchModelVersionsResult> {
  try {
    const response = await fetch(buildModelVersionsQueryUrl(params), {
      method: "GET",
      cache: "no-store",
      signal,
    });

    if (response.status === 401) {
      return { status: "unauthorized" };
    }

    let payload: unknown = null;
    if (isExactJsonContentType(response)) {
      try {
        payload = await response.json();
      } catch {
        payload = null;
      }
    }

    if (response.status === 403) {
      return {
        status: "forbidden",
        message: "Bu çalışma alanında model sürümlerini görüntüleme yetkiniz yok.",
      };
    }

    if (!response.ok) {
      const detail =
        typeof (payload as { detail?: unknown })?.detail === "string"
          ? (payload as { detail: string }).detail
          : "Model sürümleri yüklenemedi.";
      return { status: "error", message: detail };
    }

    const parsed = pagedModelVersionsResponseSchema.safeParse(payload);
    if (!parsed.success) {
      return {
        status: "error",
        message: "Sunucudan geçersiz model sürümü listesi yanıtı alındı.",
      };
    }

    return { status: "ok", data: parsed.data };
  } catch (error) {
    if ((error as { name?: string })?.name === "AbortError") {
      throw error;
    }

    return {
      status: "error",
      message: "Model sürümleri alınırken ağ hatası oluştu. Lütfen tekrar deneyin.",
    };
  }
}

export type FetchModelVersionDetailResult =
  | { status: "ok"; data: ModelVersionDto }
  | { status: "unauthorized" }
  | { status: "not-found"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export async function fetchModelVersionByIdRequest(
  id: string,
  signal?: AbortSignal
): Promise<FetchModelVersionDetailResult> {
  const parsedId = modelVersionIdSchema.safeParse(id);
  if (!parsedId.success) {
    return {
      status: "error",
      message: "Geçersiz model sürümü kimliği.",
    };
  }

  try {
    const response = await fetch(`/api/model-versions/${parsedId.data}`, {
      method: "GET",
      cache: "no-store",
      signal,
    });

    if (response.status === 401) {
      return { status: "unauthorized" };
    }

    if (response.status === 404) {
      return {
        status: "not-found",
        message: "Seçilen model sürümü bulunamadı.",
      };
    }

    if (response.status === 403) {
      return {
        status: "forbidden",
        message: "Bu model sürümü detayını görüntüleme yetkiniz yok.",
      };
    }

    let payload: unknown = null;
    if (isExactJsonContentType(response)) {
      try {
        payload = await response.json();
      } catch {
        payload = null;
      }
    }

    if (!response.ok) {
      const detail =
        typeof (payload as { detail?: unknown })?.detail === "string"
          ? (payload as { detail: string }).detail
          : "Model sürümü detayı yüklenemedi.";
      return { status: "error", message: detail };
    }

    const parsed = modelVersionDtoSchema.safeParse(payload);
    if (!parsed.success) {
      return {
        status: "error",
        message: "Sunucudan geçersiz model sürümü detayı alındı.",
      };
    }

    return { status: "ok", data: parsed.data };
  } catch (error) {
    if ((error as { name?: string })?.name === "AbortError") {
      throw error;
    }

    return {
      status: "error",
      message: "Model sürümü detayı alınırken ağ hatası oluştu.",
    };
  }
}
