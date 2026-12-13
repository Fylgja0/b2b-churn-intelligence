import type { StatusTone } from "@/components/shared/status-badge";
import { pagedAccountsResponseSchema } from "@/lib/validation/account-schemas";
import { subscriptionDtoSchema } from "@/lib/validation/subscription-schemas";
import type { PagedAccountsResponse } from "@/types/account";
import type {
  CreateSubscriptionPayload,
  SubscriptionDto,
  SubscriptionStatus,
  UpdateSubscriptionPayload,
} from "@/types/subscription";

export const SUBSCRIPTION_STATUS_META: Record<
  SubscriptionStatus,
  { label: string; tone: StatusTone }
> = {
  active: { label: "Aktif", tone: "success" },
  cancelled: { label: "İptal Edildi", tone: "danger" },
  paused: { label: "Duraklatıldı", tone: "warning" },
  trial: { label: "Deneme", tone: "info" },
};

const mrrNumberFormatter = new Intl.NumberFormat("tr-TR", {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
});

const integerFormatter = new Intl.NumberFormat("tr-TR");

export interface SubscriptionFormFieldErrors {
  accountId?: string;
  externalSubscriptionId?: string;
  planName?: string;
  status?: string;
  mrrAmount?: string;
  seats?: string;
  subscriptionStartDate?: string;
  subscriptionEndDate?: string;
  metadata?: string;
}

export type FetchAccountOptionsResult =
  | { status: "ok"; data: PagedAccountsResponse }
  | { status: "unauthorized" }
  | { status: "error"; message: string };

export type FetchSubscriptionDetailResult =
  | { status: "ok"; subscription: SubscriptionDto }
  | { status: "unauthorized" }
  | { status: "forbidden"; message: string }
  | { status: "not-found"; message: string }
  | { status: "error"; message: string };

export type CreateSubscriptionResult =
  | { status: "ok"; subscription: SubscriptionDto }
  | { status: "unauthorized" }
  | {
      status: "error";
      message: string;
      fieldErrors: SubscriptionFormFieldErrors;
    };

export type UpdateSubscriptionResult =
  | { status: "ok"; subscription: SubscriptionDto }
  | { status: "unauthorized" }
  | { status: "not-found"; message: string }
  | {
      status: "error";
      message: string;
      fieldErrors: SubscriptionFormFieldErrors;
    };

export type DeleteSubscriptionResult =
  | { status: "ok" }
  | { status: "unauthorized" }
  | { status: "error"; message: string };

export function formatMrrAmount(amount: number): string {
  return mrrNumberFormatter.format(amount);
}

export function formatSeatsCount(seats: number | null): string {
  return seats !== null ? integerFormatter.format(seats) : "—";
}

export function formatIsoDateToDisplay(isoDate: string): string {
  const parts = isoDate.split("-");
  if (parts.length !== 3) {
    return isoDate;
  }

  const [year, month, day] = parts;
  return `${day}.${month}.${year}`;
}

export function formatSubscriptionMetadata(
  metadata: string | null
): string | null {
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

function extractSubscriptionFieldErrors(
  rawErrors: unknown
): SubscriptionFormFieldErrors {
  if (!rawErrors || typeof rawErrors !== "object" || Array.isArray(rawErrors)) {
    return {};
  }

  const fieldErrors: SubscriptionFormFieldErrors = {};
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
      case "accountid":
        fieldErrors.accountId = firstMessage;
        break;
      case "externalsubscriptionid":
        fieldErrors.externalSubscriptionId = firstMessage;
        break;
      case "planname":
        fieldErrors.planName = firstMessage;
        break;
      case "status":
        fieldErrors.status = firstMessage;
        break;
      case "mrramount":
        fieldErrors.mrrAmount = firstMessage;
        break;
      case "seats":
        fieldErrors.seats = firstMessage;
        break;
      case "subscriptionstartdate":
        fieldErrors.subscriptionStartDate = firstMessage;
        break;
      case "subscriptionenddate":
        fieldErrors.subscriptionEndDate = firstMessage;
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

export async function fetchAccountOptionsRequest(
  page: number,
  signal?: AbortSignal
): Promise<FetchAccountOptionsResult> {
  const params = new URLSearchParams({
    page: String(page),
    pageSize: "100",
  });

  let response: Response;
  try {
    response = await fetch(`/api/accounts?${params.toString()}`, {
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
        "Hesap seçenekleri yüklenemedi. İnternet bağlantınızı kontrol edip tekrar deneyin.",
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (!response.ok) {
    if (response.status === 403) {
      return {
        status: "error",
        message: "Hesap listesini görüntüleme yetkiniz bulunmuyor.",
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

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen hesap listesi alınamadı.",
    };
  }

  const payload = await safeParseJson(response);
  const parsed = pagedAccountsResponseSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Hesap seçenekleri doğrulanamadı. Lütfen tekrar deneyin.",
    };
  }

  return {
    status: "ok",
    data: parsed.data,
  };
}

export async function fetchSubscriptionDetailRequest(
  subscriptionId: string,
  signal?: AbortSignal
): Promise<FetchSubscriptionDetailResult> {
  let response: Response;
  try {
    response = await fetch(
      `/api/subscriptions/${encodeURIComponent(subscriptionId)}`,
      {
        method: "GET",
        credentials: "same-origin",
        cache: "no-store",
        signal,
      }
    );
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
      message: "Bu abonelik kaydını görüntüleme yetkiniz bulunmuyor.",
    };
  }

  if (response.status === 404 || response.status === 400) {
    return {
      status: "not-found",
      message: "Aradığınız abonelik kaydı bulunamadı veya geçersiz.",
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
      message: "Sunucudan beklenen abonelik bilgisi alınamadı.",
    };
  }

  const payload = await safeParseJson(response);
  const parsed = subscriptionDtoSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message:
        "Abonelik bilgisi doğrulanamadı. Lütfen daha sonra tekrar deneyin.",
    };
  }

  return {
    status: "ok",
    subscription: parsed.data,
  };
}

export async function createSubscriptionRequest(
  payload: CreateSubscriptionPayload
): Promise<CreateSubscriptionResult> {
  let response: Response;
  try {
    response = await fetch("/api/subscriptions", {
      method: "POST",
      credentials: "same-origin",
      cache: "no-store",
      headers: {
        "Content-Type": "application/json",
      },
      body: JSON.stringify({
        accountId: payload.accountId,
        externalSubscriptionId: payload.externalSubscriptionId,
        planName: payload.planName,
        status: payload.status,
        mrrAmount: payload.mrrAmount,
        seats: payload.seats,
        subscriptionStartDate: payload.subscriptionStartDate,
        subscriptionEndDate: payload.subscriptionEndDate,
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
    const fieldErrors = extractSubscriptionFieldErrors(rawErrors);

    if (response.status === 400) {
      return {
        status: "error",
        message:
          Object.keys(fieldErrors).length > 0
            ? "Lütfen işaretlenen alanları kontrol edin."
            : "Abonelik bilgileri doğrulanamadı. Lütfen kontrol edip tekrar deneyin.",
        fieldErrors,
      };
    }

    if (response.status === 403) {
      return {
        status: "error",
        message: "Yeni abonelik oluşturma yetkiniz bulunmuyor.",
        fieldErrors: {},
      };
    }

    if (response.status === 404) {
      return {
        status: "error",
        message: "Seçilen hesap aktif çalışma alanında bulunamadı.",
        fieldErrors: {
          accountId: "Seçilen hesap aktif çalışma alanında bulunamadı.",
        },
      };
    }

    if (response.status === 409) {
      return {
        status: "error",
        message:
          "Bu harici abonelik kimliği aktif çalışma alanında zaten kullanılıyor.",
        fieldErrors: {
          externalSubscriptionId:
            "Bu harici abonelik kimliği zaten kullanılıyor.",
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
      message: "Sunucudan beklenen abonelik oluşturma yanıtı alınamadı.",
      fieldErrors: {},
    };
  }

  const responsePayload = await safeParseJson(response);
  const parsed = subscriptionDtoSchema.safeParse(responsePayload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Oluşturulan abonelik bilgisi doğrulanamadı.",
      fieldErrors: {},
    };
  }

  return {
    status: "ok",
    subscription: parsed.data,
  };
}

export async function updateSubscriptionRequest(
  subscriptionId: string,
  payload: UpdateSubscriptionPayload
): Promise<UpdateSubscriptionResult> {
  let response: Response;
  try {
    response = await fetch(
      `/api/subscriptions/${encodeURIComponent(subscriptionId)}`,
      {
        method: "PUT",
        credentials: "same-origin",
        cache: "no-store",
        headers: {
          "Content-Type": "application/json",
        },
        body: JSON.stringify({
          externalSubscriptionId: payload.externalSubscriptionId,
          planName: payload.planName,
          status: payload.status,
          mrrAmount: payload.mrrAmount,
          seats: payload.seats,
          subscriptionStartDate: payload.subscriptionStartDate,
          subscriptionEndDate: payload.subscriptionEndDate,
          metadata: payload.metadata,
        }),
      }
    );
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
      message: "Düzenlemek istediğiniz abonelik kaydı bulunamadı.",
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
    const fieldErrors = extractSubscriptionFieldErrors(rawErrors);

    if (response.status === 400) {
      return {
        status: "error",
        message:
          Object.keys(fieldErrors).length > 0
            ? "Lütfen işaretlenen alanları kontrol edin."
            : "Abonelik bilgileri doğrulanamadı. Lütfen kontrol edip tekrar deneyin.",
        fieldErrors,
      };
    }

    if (response.status === 403) {
      return {
        status: "error",
        message: "Bu aboneliği düzenleme yetkiniz bulunmuyor.",
        fieldErrors: {},
      };
    }

    if (response.status === 409) {
      return {
        status: "error",
        message:
          "Bu harici abonelik kimliği aktif çalışma alanında başka bir abonelik tarafından kullanılıyor.",
        fieldErrors: {
          externalSubscriptionId:
            "Bu harici abonelik kimliği zaten kullanılıyor.",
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
  const parsed = subscriptionDtoSchema.safeParse(responsePayload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Güncellenen abonelik bilgisi doğrulanamadı.",
      fieldErrors: {},
    };
  }

  return {
    status: "ok",
    subscription: parsed.data,
  };
}

export async function deleteSubscriptionRequest(
  subscriptionId: string
): Promise<DeleteSubscriptionResult> {
  let response: Response;
  try {
    response = await fetch(
      `/api/subscriptions/${encodeURIComponent(subscriptionId)}`,
      {
        method: "DELETE",
        credentials: "same-origin",
        cache: "no-store",
      }
    );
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
      message: "Bu aboneliği silme yetkiniz bulunmuyor.",
    };
  }

  if (response.status === 404) {
    return {
      status: "error",
      message: "Abonelik bulunamadı veya daha önce silinmiş.",
    };
  }

  if (response.status === 409) {
    return {
      status: "error",
      message:
        "Bu abonelik, tahmin veya müdahale kayıtları tarafından referans edildiği için silinemiyor.",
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
