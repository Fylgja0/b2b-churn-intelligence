import { sessionResponseSchema } from "@/lib/validation/auth-schemas";

export const LOGIN_TIMEOUT_ERROR_MESSAGE =
  "Giriş isteği zaman aşımına uğradı. Lütfen tekrar deneyin.";

export const AUTH_NETWORK_ERROR_MESSAGE =
  "Sunucu ile bağlantı kurulamadı. İnternet bağlantınızı kontrol edip tekrar deneyin.";

export interface AuthFieldErrors {
  email?: string;
  password?: string;
}

export interface ParsedAuthError {
  formError: string;
  fieldErrors: AuthFieldErrors;
}

function extractFieldErrors(rawErrors: unknown): AuthFieldErrors {
  if (!rawErrors || typeof rawErrors !== "object" || Array.isArray(rawErrors)) {
    return {};
  }

  const fieldErrors: AuthFieldErrors = {};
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
    if (normalizedKey === "email") {
      fieldErrors.email = firstMessage;
    } else if (normalizedKey === "password") {
      fieldErrors.password = firstMessage;
    }
  }

  return fieldErrors;
}

function isAbortError(error: unknown): boolean {
  if (typeof error !== "object" || error === null) {
    return false;
  }

  return (error as { name?: unknown }).name === "AbortError";
}

export async function parseAuthApiError(
  response: Response,
  mode: "login" | "register"
): Promise<ParsedAuthError> {
  let payload: Record<string, unknown> | null = null;

  try {
    const json: unknown = await response.json();
    if (json && typeof json === "object" && !Array.isArray(json)) {
      payload = json as Record<string, unknown>;
    }
  } catch (error) {
    if (isAbortError(error)) {
      throw error;
    }
    payload = null;
  }

  const fieldErrors = payload ? extractFieldErrors(payload.errors) : {};

  if (mode === "login" && response.status === 401) {
    return {
      formError: "E-posta adresi veya parola hatalı.",
      fieldErrors: {},
    };
  }

  if (mode === "register" && response.status === 409) {
    return {
      formError: "Bu e-posta adresiyle kayıtlı bir hesap zaten bulunuyor.",
      fieldErrors: {
        email: "Bu e-posta adresi zaten kullanılıyor.",
      },
    };
  }

  if (response.status === 400) {
    return {
      formError:
        Object.keys(fieldErrors).length > 0
          ? "Lütfen işaretlenen alanları kontrol edin."
          : "Girdiğiniz bilgiler doğrulanamadı. Lütfen kontrol edip tekrar deneyin.",
      fieldErrors,
    };
  }

  if (response.status === 403) {
    return {
      formError:
        "Güvenlik doğrulaması başarısız oldu. Sayfayı yenileyip tekrar deneyin.",
      fieldErrors: {},
    };
  }

  if (response.status === 429) {
    return {
      formError:
        "Çok fazla deneme yapıldı. Lütfen biraz sonra tekrar deneyin.",
      fieldErrors: {},
    };
  }

  if (response.status === 503) {
    return {
      formError:
        "Uygulama servisine şu anda ulaşılamıyor veya istek zaman aşımına uğradı. Lütfen tekrar deneyin.",
      fieldErrors: {},
    };
  }

  if (response.status >= 500) {
    return {
      formError:
        "Sunucu tarafında beklenmeyen bir hata oluştu. Lütfen daha sonra tekrar deneyin.",
      fieldErrors: {},
    };
  }

  return {
    formError:
      mode === "login"
        ? "Giriş işlemi tamamlanamadı. Lütfen tekrar deneyin."
        : "Kayıt işlemi tamamlanamadı. Lütfen tekrar deneyin.",
    fieldErrors,
  };
}

export async function parseAuthSuccessResponse(
  response: Response,
  expectedStatus: 200 | 201
): Promise<
  | { ok: true; data: import("@/types/auth").SessionResponse }
  | { ok: false; error: string }
> {
  if (response.status !== expectedStatus) {
    return {
      ok: false,
      error: "Oturum yanıtı doğrulanamadı. Lütfen tekrar deneyin.",
    };
  }

  const rawContentType = response.headers.get("content-type") ?? "";
  const mediaType = rawContentType.split(";", 1)[0]?.trim().toLowerCase() ?? "";
  if (mediaType !== "application/json") {
    return {
      ok: false,
      error: "Sunucudan beklenen JSON oturum yanıtı alınamadı.",
    };
  }

  let payload: unknown;
  try {
    payload = await response.json();
  } catch (error) {
    if (isAbortError(error)) {
      throw error;
    }
    return {
      ok: false,
      error: "Oturum yanıtı okunamadı. Lütfen tekrar deneyin.",
    };
  }

  const parsed = sessionResponseSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      ok: false,
      error: "Sunucudan geçerli kullanıcı oturum bilgisi alınamadı.",
    };
  }

  return { ok: true, data: parsed.data };
}

export async function validateAuthSuccessResponse(
  response: Response,
  expectedStatus: 200 | 201
): Promise<string | null> {
  const result = await parseAuthSuccessResponse(response, expectedStatus);
  return result.ok ? null : result.error;
}
