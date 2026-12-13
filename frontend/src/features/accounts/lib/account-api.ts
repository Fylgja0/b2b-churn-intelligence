import { accountDtoSchema } from "@/lib/validation/account-schemas";
import type {
  AccountDto,
  CreateAccountPayload,
  UpdateAccountPayload,
} from "@/types/account";

export interface AccountFormFieldErrors {
  externalAccountId?: string;
  accountName?: string;
  segment?: string;
  acquisitionChannel?: string;
  region?: string;
  accountCreatedDate?: string;
  metadata?: string;
}

export type FetchAccountDetailResult =
  | { status: "ok"; account: AccountDto }
  | { status: "unauthorized" }
  | { status: "forbidden"; message: string }
  | { status: "not-found"; message: string }
  | { status: "error"; message: string };

export type CreateAccountResult =
  | { status: "ok"; account: AccountDto }
  | { status: "unauthorized" }
  | { status: "error"; message: string; fieldErrors: AccountFormFieldErrors };

export type UpdateAccountResult =
  | { status: "ok"; account: AccountDto }
  | { status: "unauthorized" }
  | { status: "not-found"; message: string }
  | { status: "error"; message: string; fieldErrors: AccountFormFieldErrors };

export type DeleteAccountResult =
  | { status: "ok" }
  | { status: "unauthorized" }
  | { status: "error"; message: string };

export function formatIsoDateToDisplay(isoDate: string): string {
  const parts = isoDate.split("-");
  if (parts.length !== 3) {
    return isoDate;
  }

  const [year, month, day] = parts;
  return `${day}.${month}.${year}`;
}

export function formatAccountMetadata(metadata: string | null): string | null {
  if (metadata === null || metadata.trim() === "") {
    return null;
  }

  try {
    const parsed: unknown = JSON.parse(metadata);
    return JSON.stringify(parsed, null, 2);
  } catch {
    return metadata;
  }
}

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

function extractAccountFieldErrors(rawErrors: unknown): AccountFormFieldErrors {
  if (!rawErrors || typeof rawErrors !== "object" || Array.isArray(rawErrors)) {
    return {};
  }

  const fieldErrors: AccountFormFieldErrors = {};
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

    switch (key.toLowerCase()) {
      case "externalaccountid":
        fieldErrors.externalAccountId = firstMessage;
        break;
      case "accountname":
        fieldErrors.accountName = firstMessage;
        break;
      case "segment":
        fieldErrors.segment = firstMessage;
        break;
      case "acquisitionchannel":
        fieldErrors.acquisitionChannel = firstMessage;
        break;
      case "region":
        fieldErrors.region = firstMessage;
        break;
      case "accountcreateddate":
        fieldErrors.accountCreatedDate = firstMessage;
        break;
      case "metadata":
        fieldErrors.metadata = firstMessage;
        break;
      default:
        break;
    }
  }

  return fieldErrors;
}

export async function fetchAccountDetailRequest(
  accountId: string,
  signal?: AbortSignal
): Promise<FetchAccountDetailResult> {
  let response: Response;
  try {
    response = await fetch(`/api/accounts/${encodeURIComponent(accountId)}`, {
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
        "Sunucu ile bağlantı kurulamadı. İnternet bağlantınızı kontrol edip tekrar deneyin.",
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (response.status === 403) {
    return {
      status: "forbidden",
      message: "Bu hesap kaydını görüntüleme yetkiniz bulunmuyor.",
    };
  }

  if (response.status === 404 || response.status === 400) {
    return {
      status: "not-found",
      message: "Aradığınız hesap kaydı bulunamadı veya geçersiz.",
    };
  }

  if (!response.ok) {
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
        "Uygulama servisine şu anda ulaşılamıyor. Lütfen daha sonra tekrar deneyin.",
    };
  }

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen hesap bilgisi alınamadı.",
    };
  }

  const payload = await safeParseJson(response);
  const parsed = accountDtoSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Hesap bilgisi doğrulanamadı. Lütfen daha sonra tekrar deneyin.",
    };
  }

  return {
    status: "ok",
    account: parsed.data,
  };
}

export async function updateAccountRequest(
  accountId: string,
  payload: UpdateAccountPayload
): Promise<UpdateAccountResult> {
  let response: Response;
  try {
    response = await fetch(`/api/accounts/${encodeURIComponent(accountId)}`, {
      method: "PUT",
      credentials: "same-origin",
      cache: "no-store",
      headers: {
        "Content-Type": "application/json",
      },
      body: JSON.stringify({
        externalAccountId: payload.externalAccountId,
        accountName: payload.accountName,
        segment: payload.segment,
        acquisitionChannel: payload.acquisitionChannel,
        region: payload.region,
        accountCreatedDate: payload.accountCreatedDate,
        metadata: payload.metadata,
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

  if (response.status === 404) {
    return {
      status: "not-found",
      message: "Düzenlemek istediğiniz hesap kaydı bulunamadı.",
    };
  }

  if (!response.ok) {
    const errorPayload = await safeParseJson(response);
    const rawErrors =
      errorPayload &&
      typeof errorPayload === "object" &&
      !Array.isArray(errorPayload)
        ? (errorPayload as Record<string, unknown>).errors
        : undefined;
    const fieldErrors = extractAccountFieldErrors(rawErrors);

    if (response.status === 400) {
      return {
        status: "error",
        message:
          Object.keys(fieldErrors).length > 0
            ? "Lütfen işaretlenen alanları kontrol edin."
            : "Hesap bilgileri doğrulanamadı. Lütfen kontrol edip tekrar deneyin.",
        fieldErrors,
      };
    }

    if (response.status === 403) {
      return {
        status: "error",
        message: "Bu hesabı düzenleme yetkiniz bulunmuyor.",
        fieldErrors: {},
      };
    }

    if (response.status === 409) {
      return {
        status: "error",
        message:
          "Bu harici hesap kimliği aktif çalışma alanında başka bir hesap tarafından kullanılıyor.",
        fieldErrors: {
          externalAccountId: "Bu harici hesap kimliği zaten kullanılıyor.",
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

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen güncelleme yanıtı alınamadı.",
      fieldErrors: {},
    };
  }

  const responsePayload = await safeParseJson(response);
  const parsed = accountDtoSchema.safeParse(responsePayload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Güncellenen hesap bilgisi doğrulanamadı.",
      fieldErrors: {},
    };
  }

  return {
    status: "ok",
    account: parsed.data,
  };
}

export async function createAccountRequest(
  payload: CreateAccountPayload
): Promise<CreateAccountResult> {
  let response: Response;
  try {
    response = await fetch("/api/accounts", {
      method: "POST",
      credentials: "same-origin",
      cache: "no-store",
      headers: {
        "Content-Type": "application/json",
      },
      body: JSON.stringify({
        externalAccountId: payload.externalAccountId,
        accountName: payload.accountName,
        segment: payload.segment,
        acquisitionChannel: payload.acquisitionChannel,
        region: payload.region,
        accountCreatedDate: payload.accountCreatedDate,
        metadata: payload.metadata,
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
    const fieldErrors = extractAccountFieldErrors(rawErrors);

    if (response.status === 400) {
      return {
        status: "error",
        message:
          Object.keys(fieldErrors).length > 0
            ? "Lütfen işaretlenen alanları kontrol edin."
            : "Hesap bilgileri doğrulanamadı. Lütfen kontrol edip tekrar deneyin.",
        fieldErrors,
      };
    }

    if (response.status === 403) {
      return {
        status: "error",
        message: "Yeni hesap oluşturma yetkiniz bulunmuyor.",
        fieldErrors: {},
      };
    }

    if (response.status === 409) {
      return {
        status: "error",
        message:
          "Bu harici hesap kimliği aktif çalışma alanında zaten kullanılıyor.",
        fieldErrors: {
          externalAccountId: "Bu harici hesap kimliği zaten kullanılıyor.",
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
      message: "Sunucudan beklenen hesap oluşturma yanıtı alınamadı.",
      fieldErrors: {},
    };
  }

  const responsePayload = await safeParseJson(response);
  const parsed = accountDtoSchema.safeParse(responsePayload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Oluşturulan hesap bilgisi doğrulanamadı.",
      fieldErrors: {},
    };
  }

  return {
    status: "ok",
    account: parsed.data,
  };
}

export async function deleteAccountRequest(
  accountId: string
): Promise<DeleteAccountResult> {
  let response: Response;
  try {
    response = await fetch(`/api/accounts/${encodeURIComponent(accountId)}`, {
      method: "DELETE",
      credentials: "same-origin",
      cache: "no-store",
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

  if (response.status === 204) {
    return { status: "ok" };
  }

  if (response.status === 403) {
    return {
      status: "error",
      message: "Bu hesabı silme yetkiniz bulunmuyor.",
    };
  }

  if (response.status === 404) {
    return {
      status: "error",
      message: "Hesap bulunamadı veya daha önce silinmiş.",
    };
  }

  if (response.status === 409) {
    return {
      status: "error",
      message:
        "Bu hesap, bağlı abonelik kayıtları bulunduğu için silinemiyor. Önce ilişkili abonelikleri kaldırın.",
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
      "Uygulama servisine şu anda ulaşılamıyor. Lütfen daha sonra tekrar deneyin.",
  };
}
