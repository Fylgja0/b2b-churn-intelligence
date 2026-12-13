import type { StatusTone } from "@/components/shared/status-badge";
import { isAbortError } from "@/features/prediction-runs/lib/prediction-run-api";
import {
  tenantMemberDtoSchema,
  tenantMembersListResponseSchema,
} from "@/lib/validation/tenant-schemas";
import type {
  AddTenantMemberInput,
  AssignableTenantRole,
  TenantMemberDto,
  TenantRole,
} from "@/types/tenant";

export const ASSIGNABLE_ROLE_OPTIONS_FOR_OWNER: readonly {
  value: AssignableTenantRole;
  label: string;
}[] = [
  { value: "admin", label: "Yönetici (Admin)" },
  { value: "analyst", label: "Analist" },
  { value: "viewer", label: "Görüntüleyici" },
];

export const ASSIGNABLE_ROLE_OPTIONS_FOR_ADMIN: readonly {
  value: AssignableTenantRole;
  label: string;
}[] = [
  { value: "analyst", label: "Analist" },
  { value: "viewer", label: "Görüntüleyici" },
];

export function getAssignableRoleOptionsForActor(
  actorRole: TenantRole
): readonly { value: AssignableTenantRole; label: string }[] {
  if (actorRole === "owner") {
    return ASSIGNABLE_ROLE_OPTIONS_FOR_OWNER;
  }
  if (actorRole === "admin") {
    return ASSIGNABLE_ROLE_OPTIONS_FOR_ADMIN;
  }
  return [];
}

export function canActorManageTargetMember(
  actorRole: TenantRole,
  targetMember: Pick<TenantMemberDto, "role" | "status">
): boolean {
  if (targetMember.status !== "active") {
    return false;
  }
  if (targetMember.role === "owner") {
    return false;
  }
  if (actorRole === "owner") {
    return true;
  }
  if (actorRole === "admin") {
    return targetMember.role === "analyst" || targetMember.role === "viewer";
  }
  return false;
}

export function getTenantRoleMeta(role: TenantRole): {
  label: string;
  tone: StatusTone;
} {
  switch (role) {
    case "owner":
      return { label: "Sahip (Owner)", tone: "info" };
    case "admin":
      return { label: "Yönetici (Admin)", tone: "info" };
    case "analyst":
      return { label: "Analist", tone: "success" };
    case "viewer":
      return { label: "Görüntüleyici", tone: "neutral" };
  }
}

export function getTenantMemberStatusMeta(status: string): {
  label: string;
  tone: StatusTone;
} {
  switch (status) {
    case "active":
      return { label: "Aktif", tone: "success" };
    case "invited":
      return { label: "Davetli", tone: "warning" };
    case "disabled":
      return { label: "Devre Dışı", tone: "neutral" };
    default:
      return { label: status, tone: "neutral" };
  }
}

function isExactJsonContentType(response: Response): boolean {
  const rawContentType = response.headers.get("content-type") ?? "";
  const mediaType = rawContentType.split(";", 1)[0]?.trim().toLowerCase() ?? "";
  return mediaType === "application/json";
}

async function readProblemDetail(response: Response): Promise<string | null> {
  if (!isExactJsonContentType(response)) {
    return null;
  }

  try {
    const json: unknown = await response.json();
    if (!json || typeof json !== "object" || Array.isArray(json)) {
      return null;
    }

    const record = json as Record<string, unknown>;
    if (typeof record.errors === "object" && record.errors !== null) {
      const firstFieldErrors = Object.values(
        record.errors as Record<string, unknown>
      ).find((v) => Array.isArray(v) && v.length > 0 && typeof v[0] === "string");
      if (Array.isArray(firstFieldErrors) && typeof firstFieldErrors[0] === "string") {
        return firstFieldErrors[0];
      }
    }

    if (typeof record.detail === "string" && record.detail.trim().length > 0) {
      return record.detail.trim();
    }

    if (typeof record.title === "string" && record.title.trim().length > 0) {
      return record.title.trim();
    }
  } catch {
    return null;
  }

  return null;
}

export type FetchTenantMembersResult =
  | { status: "ok"; members: TenantMemberDto[] }
  | { status: "unauthorized" }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export type MutateTenantMemberResult =
  | { status: "ok"; member: TenantMemberDto }
  | { status: "unauthorized" }
  | { status: "forbidden"; message: string }
  | { status: "not-found"; message: string }
  | { status: "conflict"; message: string }
  | { status: "validation-error"; message: string }
  | { status: "error"; message: string };

export async function fetchTenantMembersRequest(
  signal: AbortSignal
): Promise<FetchTenantMembersResult> {
  let response: Response;
  try {
    response = await fetch("/api/tenancy/members", {
      method: "GET",
      credentials: "same-origin",
      cache: "no-store",
      signal,
    });
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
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
      message: "Çalışma alanı üyelerini yalnızca Sahip ve Yönetici rolleri görüntüleyebilir.",
    };
  }

  if (!response.ok) {
    const detail = await readProblemDetail(response);
    return {
      status: "error",
      message:
        detail ??
        "Üye listesi yüklenirken bir sunucu hatası oluştu.",
    };
  }

  if (response.status !== 200 || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Sunucudan beklenen üye listesi yanıtı alınamadı.",
    };
  }

  let payload: unknown;
  try {
    payload = await response.json();
  } catch (error) {
    if (signal.aborted || isAbortError(error)) {
      throw error;
    }

    return {
      status: "error",
      message: "Üye listesi yanıtı okunamadı.",
    };
  }

  if (
    !payload ||
    typeof payload !== "object" ||
    Array.isArray(payload) ||
    !("members" in payload)
  ) {
    return {
      status: "error",
      message: "Üye listesi yanıtı doğrulanamadı.",
    };
  }

  const parsed = tenantMembersListResponseSchema.safeParse(
    (payload as { members: unknown }).members
  );
  if (!parsed.success) {
    return {
      status: "error",
      message: "Üye listesi verisi doğrulanamadı.",
    };
  }

  return { status: "ok", members: parsed.data };
}

async function mutateMemberRequest(
  url: string,
  method: "POST" | "PATCH" | "DELETE",
  body: unknown,
  fallbackMessages: {
    forbidden: string;
    notFound: string;
    conflict: string;
    validationError: string;
  }
): Promise<MutateTenantMemberResult> {
  let response: Response;
  try {
    response = await fetch(url, {
      method,
      credentials: "same-origin",
      cache: "no-store",
      headers: body !== undefined ? { "Content-Type": "application/json" } : undefined,
      body: body !== undefined ? JSON.stringify(body) : undefined,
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

  if (response.status === 403) {
    const detail = await readProblemDetail(response);
    return { status: "forbidden", message: detail ?? fallbackMessages.forbidden };
  }

  if (response.status === 404) {
    const detail = await readProblemDetail(response);
    return { status: "not-found", message: detail ?? fallbackMessages.notFound };
  }

  if (response.status === 409) {
    const detail = await readProblemDetail(response);
    return { status: "conflict", message: detail ?? fallbackMessages.conflict };
  }

  if (response.status === 400) {
    const detail = await readProblemDetail(response);
    return {
      status: "validation-error",
      message: detail ?? fallbackMessages.validationError,
    };
  }

  if (!response.ok || !isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "İşlem sırasında beklenmeyen bir sunucu hatası oluştu.",
    };
  }

  let payload: unknown;
  try {
    payload = await response.json();
  } catch {
    return {
      status: "error",
      message: "Sunucudan gelen üye yanıtı okunamadı.",
    };
  }

  const parsed = tenantMemberDtoSchema.safeParse(payload);
  if (!parsed.success) {
    return {
      status: "error",
      message: "Sunucudan gelen üye bilgisi doğrulanamadı.",
    };
  }

  return { status: "ok", member: parsed.data };
}

export function addTenantMemberRequest(
  input: AddTenantMemberInput
): Promise<MutateTenantMemberResult> {
  return mutateMemberRequest("/api/tenancy/members", "POST", input, {
    forbidden: "Bu rolü ekleme yetkiniz bulunmuyor.",
    notFound: "Bu e-posta adresiyle kayıtlı bir kullanıcı bulunamadı.",
    conflict: "Bu kullanıcı zaten çalışma alanının aktif bir üyesi.",
    validationError: "Lütfen geçerli bir e-posta ve rol seçin.",
  });
}

export function updateTenantMemberRoleRequest(
  userId: string,
  role: AssignableTenantRole
): Promise<MutateTenantMemberResult> {
  return mutateMemberRequest(
    `/api/tenancy/members/${encodeURIComponent(userId)}`,
    "PATCH",
    { role },
    {
      forbidden: "Bu üyenin rolünü değiştirme yetkiniz bulunmuyor.",
      notFound: "Aktif çalışma alanı üyesi bulunamadı.",
      conflict: "Sahip (Owner) üyeliği değiştirilemez.",
      validationError: "Geçersiz rol seçimi.",
    }
  );
}

export function removeTenantMemberRequest(
  userId: string
): Promise<MutateTenantMemberResult> {
  return mutateMemberRequest(
    `/api/tenancy/members/${encodeURIComponent(userId)}`,
    "DELETE",
    undefined,
    {
      forbidden: "Bu üyeyi çıkarma yetkiniz bulunmuyor.",
      notFound: "Aktif çalışma alanı üyesi bulunamadı.",
      conflict: "Sahip (Owner) üyeliği kaldırılamaz.",
      validationError: "Geçersiz kullanıcı kimliği.",
    }
  );
}
