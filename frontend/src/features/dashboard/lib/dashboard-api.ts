import { dashboardSummarySchema } from "@/lib/validation/dashboard-schemas";
import type { DashboardSummaryDto } from "@/types/dashboard";

export type FetchDashboardSummaryResult =
  | { status: "ok"; summary: DashboardSummaryDto }
  | { status: "unauthorized" }
  | { status: "error"; message: string };

function isExactJsonContentType(response: Response): boolean {
  const rawContentType = response.headers.get("content-type") ?? "";
  const mediaType = rawContentType.split(";", 1)[0]?.trim().toLowerCase() ?? "";
  return mediaType === "application/json" || mediaType === "application/problem+json";
}

export async function fetchDashboardSummaryClient(
  fetchImpl: typeof fetch = fetch
): Promise<FetchDashboardSummaryResult> {
  let response: Response;
  try {
    response = await fetchImpl("/api/dashboard/summary", {
      method: "GET",
      credentials: "same-origin",
      cache: "no-store",
    });
  } catch {
    return {
      status: "error",
      message:
        "Pano özeti yüklenirken ağ hatası oluştu. Lütfen tekrar deneyin.",
    };
  }

  if (response.status === 401) {
    return { status: "unauthorized" };
  }

  if (!response.ok) {
    return {
      status: "error",
      message:
        response.status === 403
          ? "Bu çalışma alanının pano verilerini görüntüleme yetkiniz yok."
          : "Pano verileri şu anda uygulama servisinden alınamıyor.",
    };
  }

  if (!isExactJsonContentType(response)) {
    return {
      status: "error",
      message: "Uygulama servisinden geçersiz yanıt biçimi alındı.",
    };
  }

  try {
    const raw: unknown = await response.json();
    const parsed = dashboardSummarySchema.safeParse(raw);
    if (!parsed.success) {
      return {
        status: "error",
        message: "Pano özeti yanıtı beklenen sözleşmeye uymuyor.",
      };
    }

    return { status: "ok", summary: parsed.data };
  } catch {
    return {
      status: "error",
      message: "Pano özeti çözümlenemedi.",
    };
  }
}

export function formatRunStatus(status: string): {
  label: string;
  tone: "success" | "warning" | "danger" | "info" | "neutral";
} {
  switch (status) {
    case "completed":
      return { label: "Tamamlandı", tone: "success" };
    case "running":
      return { label: "Çalışıyor", tone: "info" };
    case "pending":
      return { label: "Bekliyor", tone: "warning" };
    case "failed":
      return { label: "Başarısız", tone: "danger" };
    default:
      return { label: status, tone: "neutral" };
  }
}

export function formatRunType(runType: string): string {
  switch (runType) {
    case "historical_simulation":
      return "Tarihsel Simülasyon";
    case "historical_demo":
      return "Tarihsel Demo";
    default:
      return runType;
  }
}

export function formatInterventionStatus(status: string): {
  label: string;
  tone: "success" | "warning" | "danger" | "info" | "neutral";
} {
  switch (status) {
    case "pending":
      return { label: "Beklemede", tone: "warning" };
    case "in_progress":
      return { label: "İşlemde", tone: "info" };
    case "completed":
      return { label: "Tamamlandı", tone: "success" };
    case "dismissed":
      return { label: "Reddedildi", tone: "neutral" };
    default:
      return { label: status, tone: "neutral" };
  }
}
