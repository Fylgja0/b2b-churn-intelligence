import type { Metadata } from "next";
import { TenantWorkspace } from "@/features/tenants/components/tenant-workspace";

export const metadata: Metadata = {
  title: "Çalışma Alanı Seçimi",
};

export default function TenantsPage() {
  return <TenantWorkspace />;
}
