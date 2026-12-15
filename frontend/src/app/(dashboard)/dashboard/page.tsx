import type { Metadata } from "next";
import { DashboardOverview } from "@/features/dashboard/components/dashboard-overview";
import { getAccessTokenCookie, getActiveTenantCookie } from "@/lib/auth/cookies";
import { getDashboardSummary } from "@/lib/dashboard/service";
import type { DashboardSummaryDto } from "@/types/dashboard";

export const metadata: Metadata = {
  title: "Genel Bakış",
};

export default async function DashboardPage() {
  const accessToken = await getAccessTokenCookie();
  const tenantId = await getActiveTenantCookie();

  let initialSummary: DashboardSummaryDto | null = null;
  let initialError: string | null = null;

  if (accessToken && tenantId) {
    try {
      initialSummary = await getDashboardSummary(accessToken, tenantId);
    } catch {
      initialError =
        "Pano verileri şu anda uygulama servisinden alınamıyor. Lütfen tekrar deneyin.";
    }
  } else {
    initialError = "Aktif oturum veya çalışma alanı bilgisi bulunamadı.";
  }

  return (
    <DashboardOverview
      initialSummary={initialSummary}
      initialError={initialError}
    />
  );
}
