import type { Metadata } from "next";
import { TenantMembersWorkspace } from "@/features/tenants/components/tenant-members-workspace";

export const metadata: Metadata = {
  title: "Üye Yönetimi",
};

export default function SettingsMembersPage() {
  return <TenantMembersWorkspace />;
}
