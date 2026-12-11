import {
  createTenantApiResponseSchema,
  selectTenantApiResponseSchema,
  tenantsListApiResponseSchema,
  type CreateTenantInput,
} from "@/lib/validation/tenant-schemas";
import type {
  CreateTenantResponse,
  TenantContextResponse,
  TenantSummaryResponse,
} from "@/types/tenant";

export interface CreateTenantFieldErrors {
  name?: string;
  slug?: string;
}

export type FetchTenantsResult =
  | { status: "ok"; tenants: TenantSummaryResponse[] }
  | { status: "unauthorized" }
  | { status: "error"; message: string };

export type CreateTenantResult =
  | { status: "ok"; tenant: CreateTenantResponse }
  | { status: "unauthorized" }
  | { status: "error"; message: string; fieldErrors: CreateTenantFieldErrors };

export type SelectTenantResult =
  | { status: "ok"; context: TenantContextResponse }
  | { status: "unauthorized" }
  | { status: "error"; message: string };

function isExactJsonContentType(response: Response): boolean {
  const rawContentType = response.headers.get("content-type") ?? "";
  const mediaType = rawContentType.split(";", 1)[0]?.trim().toLowerCase() ?? "";
  return mediaType === "application/json";
}

async function safeParseJson(response: Response): Promise<unknown | null> {
  try {
    return await response.json();
  } catch {
    return null;
  }
}

function extractCreateFieldErrors(rawErrors: unknown): CreateTenantFieldErrors {
  if (!rawErrors || typeof rawErrors !== "object" || Array.isArray(rawErrors)) {
    return {};
  }

  const fieldErrors: CreateTenantFieldErrors = {};
  for (const [key, value] of Object.entries(rawErrors)) {
    if (!Array.isArray(value)) {
      continue;
    }

    const firstMessage = value.find(
      (item): item is string =>
        typeof item === "string" && item.trim().length > 0
    );
    if (!firstMessage) {
      continue;
    }

    const normalizedKey = key.toLowerCase();
    if (normalizedKey === "name") {
      fieldErrors.name = firstMessage;
    } else if (normalizedKey === "slug") {
      fieldErrors.slug = firstMessage;
    }
  }

  return fieldErrors;
}

export async function fetchTenantsRequest(
  signal?: AbortSignal
): Promise<FetchTenantsResult> {
  let response: Response;
  try {
    response = await fetch("/api/tenants", {
      method: "GET",
      credentials: "same-origin",
      cache: "no-store",
      signal,
    });
  } catch (error) {
    if (error instanceof DOMException && error.name === "AbortError") {
      throw error;
    }
    return {
      status: "error",
      message:
        "Çalışma alanları yüklenemedi. İnternet bağlantınızı kontrol edip tekrar deneyin.",
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (!response.ok) {
    if (response.status === 403) {
      return {
        status: "error",
        message: "Çalışma alanı listesine erişim yetkiniz doğrulanamadı.",
      };
    }
    if (response.status === 429) {
      return {
        status: "error",
        message:
          "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.",
      };
    }
    return {
      status: "error",
      message:
        "Uygulama servisine şu anda ulaşılamıyor. Lütfen biraz sonra tekrar deneyin.",
    };
  }

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen çalışma alanı listesi alınamadı.",
    };
  }

  const payload = await safeParseJson(response);
  const parsed = tenantsListApiResponseSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Çalışma alanı listesi doğrulanamadı. Lütfen tekrar deneyin.",
    };
  }

  return {
    status: "ok",
    tenants: parsed.data.tenants,
  };
}

export async function createTenantRequest(
  input: CreateTenantInput
): Promise<CreateTenantResult> {
  let response: Response;
  try {
    response = await fetch("/api/tenants", {
      method: "POST",
      credentials: "same-origin",
      headers: {
        "Content-Type": "application/json",
      },
      body: JSON.stringify({
        name: input.name,
        slug: input.slug,
      }),
    });
  } catch {
    return {
      status: "error",
      message:
        "Sunucu ile bağlantı kurulamadı. İnternet bağlantınızı kontrol edip tekrar deneyin.",
      fieldErrors: {},
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (!response.ok) {
    const errorPayload = await safeParseJson(response);
    const rawErrors =
      errorPayload &&
      typeof errorPayload === "object" &&
      !Array.isArray(errorPayload)
        ? (errorPayload as Record<string, unknown>).errors
        : undefined;
    const fieldErrors = extractCreateFieldErrors(rawErrors);

    if (response.status === 400) {
      return {
        status: "error",
        message:
          Object.keys(fieldErrors).length > 0
            ? "Lütfen işaretlenen alanları kontrol edin."
            : "Çalışma alanı bilgileri doğrulanamadı. Lütfen kontrol edip tekrar deneyin.",
        fieldErrors,
      };
    }

    if (response.status === 403) {
      return {
        status: "error",
        message:
          "Güvenlik doğrulaması başarısız oldu. Sayfayı yenileyip tekrar deneyin.",
        fieldErrors: {},
      };
    }

    if (response.status === 409) {
      return {
        status: "error",
        message: "Bu çalışma alanı adresi (slug) zaten kullanılıyor.",
        fieldErrors: {
          slug: "Bu slug başka bir çalışma alanı tarafından kullanılıyor.",
        },
      };
    }

    if (response.status === 429) {
      return {
        status: "error",
        message:
          "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.",
        fieldErrors: {},
      };
    }

    return {
      status: "error",
      message:
        "Uygulama servisine şu anda ulaşılamıyor. Lütfen daha sonra tekrar deneyin.",
      fieldErrors: {},
    };
  }

  if (response.status !== 201 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen çalışma alanı oluşturma yanıtı alınamadı.",
      fieldErrors: {},
    };
  }

  const payload = await safeParseJson(response);
  const parsed = createTenantApiResponseSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Oluşturulan çalışma alanı yanıtı doğrulanamadı.",
      fieldErrors: {},
    };
  }

  return {
    status: "ok",
    tenant: parsed.data.tenant,
  };
}

export async function selectTenantRequest(
  tenantId: string
): Promise<SelectTenantResult> {
  let response: Response;
  try {
    response = await fetch("/api/tenants/select", {
      method: "POST",
      credentials: "same-origin",
      headers: {
        "Content-Type": "application/json",
      },
      body: JSON.stringify({ tenantId }),
    });
  } catch {
    return {
      status: "error",
      message:
        "Sunucu ile bağlantı kurulamadı. İnternet bağlantınızı kontrol edip tekrar deneyin.",
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (!response.ok) {
    if (response.status === 400 || response.status === 404) {
      return {
        status: "error",
        message:
          "Seçilen çalışma alanına erişilemiyor veya üyeliğiniz artık aktif değil.",
      };
    }

    if (response.status === 403) {
      return {
        status: "error",
        message:
          "Güvenlik doğrulaması başarısız oldu. Sayfayı yenileyip tekrar deneyin.",
      };
    }

    if (response.status === 429) {
      return {
        status: "error",
        message:
          "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.",
      };
    }

    return {
      status: "error",
      message:
        "Uygulama servisine şu anda ulaşılamıyor. Lütfen biraz sonra tekrar deneyin.",
    };
  }

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen çalışma alanı seçim yanıtı alınamadı.",
    };
  }

  const payload = await safeParseJson(response);
  const parsed = selectTenantApiResponseSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Çalışma alanı seçim yanıtı doğrulanamadı.",
    };
  }

  if (parsed.data.context.tenantId.toLowerCase() !== tenantId.toLowerCase()) {
    return {
      status: "error",
      message: "Seçilen çalışma alanı kimliği sunucu yanıtıyla eşleşmiyor.",
    };
  }

  return {
    status: "ok",
    context: parsed.data.context,
  };
}
