import type { ApiErrorResponse } from "@/types/auth";

export class BackendConfigurationError extends Error {
  readonly status = 500;

  constructor(message: string) {
    super(message);
    this.name = "BackendConfigurationError";
  }
}

export class BackendUnavailableError extends Error {
  readonly status = 503;

  constructor(
    message = "Uygulama servisine şu anda ulaşılamıyor. Lütfen daha sonra tekrar deneyin."
  ) {
    super(message);
    this.name = "BackendUnavailableError";
  }
}

export class BackendApiError extends Error {
  readonly status: number;
  readonly title: string;
  readonly detail?: string;
  readonly errors?: Record<string, string[]>;

  constructor(params: {
    status: number;
    title: string;
    detail?: string;
    errors?: Record<string, string[]>;
  }) {
    super(params.detail ?? params.title);
    this.name = "BackendApiError";
    this.status = params.status;
    this.title = params.title;
    this.detail = params.detail;
    this.errors = params.errors;
  }
}

function getDefaultTitleForStatus(status: number): string {
  switch (status) {
    case 400:
      return "Geçersiz istek.";
    case 401:
      return "Kimlik doğrulama başarısız.";
    case 403:
      return "Bu işlem için yetkiniz yok.";
    case 404:
      return "İstenen kaynak bulunamadı.";
    case 409:
      return "Kayıt çakışması oluştu.";
    case 429:
      return "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.";
    default:
      return status >= 500
        ? "Sunucu tarafında beklenmeyen bir hata oluştu."
        : "İstek işlenemedi.";
  }
}

function extractValidationErrors(
  rawErrors: unknown
): Record<string, string[]> | undefined {
  if (!rawErrors || typeof rawErrors !== "object" || Array.isArray(rawErrors)) {
    return undefined;
  }

  const normalized: Record<string, string[]> = {};
  for (const [field, value] of Object.entries(rawErrors)) {
    if (Array.isArray(value)) {
      const messages = value.filter(
        (item): item is string => typeof item === "string" && item.trim().length > 0
      );
      if (messages.length > 0) {
        normalized[field] = messages;
      }
    }
  }

  return Object.keys(normalized).length > 0 ? normalized : undefined;
}

export async function parseBackendProblemDetails(
  response: Response
): Promise<BackendApiError> {
  const status = response.status;
  const fallbackTitle = getDefaultTitleForStatus(status);

  if (status >= 500) {
    return new BackendApiError({
      status,
      title: fallbackTitle,
      detail: "Uygulama servisi isteği tamamlayamadı.",
    });
  }

  let parsedBody: unknown = null;
  const mediaType = (response.headers.get("content-type") ?? "")
    .split(";", 1)[0]
    ?.trim()
    .toLowerCase();

  if (
    mediaType === "application/json" ||
    mediaType === "application/problem+json"
  ) {
    try {
      parsedBody = await response.json();
    } catch {
      parsedBody = null;
    }
  }

  if (parsedBody && typeof parsedBody === "object" && !Array.isArray(parsedBody)) {
    const record = parsedBody as Record<string, unknown>;
    const title =
      typeof record.title === "string" && record.title.trim().length > 0
        ? record.title.trim()
        : fallbackTitle;
    const detail =
      typeof record.detail === "string" && record.detail.trim().length > 0
        ? record.detail.trim()
        : undefined;
    const errors = extractValidationErrors(record.errors);

    return new BackendApiError({
      status,
      title,
      detail,
      errors,
    });
  }

  return new BackendApiError({
    status,
    title: fallbackTitle,
  });
}

export function toApiErrorResponse(error: unknown): {
  status: number;
  body: ApiErrorResponse;
} {
  if (error instanceof BackendApiError) {
    return {
      status: error.status,
      body: {
        status: error.status,
        title: error.title,
        ...(error.detail ? { detail: error.detail } : {}),
        ...(error.errors ? { errors: error.errors } : {}),
      },
    };
  }

  if (error instanceof BackendConfigurationError) {
    return {
      status: error.status,
      body: {
        status: error.status,
        title: "Sunucu yapılandırma hatası.",
        detail: "Uygulama sunucu ayarları eksik veya geçersiz.",
      },
    };
  }

  if (error instanceof BackendUnavailableError) {
    return {
      status: error.status,
      body: {
        status: error.status,
        title: "Servis kullanılamıyor.",
        detail: error.message,
      },
    };
  }

  return {
    status: 500,
    body: {
      status: 500,
      title: "Beklenmeyen sunucu hatası.",
      detail: "İstek işlenirken beklenmeyen bir hata oluştu.",
    },
  };
}
