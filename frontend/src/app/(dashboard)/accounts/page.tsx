import type { Metadata } from "next";
import { AccountList } from "@/features/accounts/components/account-list";

export const metadata: Metadata = {
  title: "Hesaplar",
};

export default async function AccountsPage({
  searchParams,
}: {
  searchParams: Promise<{ deleted?: string | string[] }>;
}) {
  const resolvedSearchParams = await searchParams;
  const deleted = resolvedSearchParams.deleted === "1";

  return <AccountList deleted={deleted} />;
}
