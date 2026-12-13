import type { Metadata } from "next";
import { AccountDetail } from "@/features/accounts/components/account-detail";

export const metadata: Metadata = {
  title: "Hesap Detayı",
};

export default async function AccountDetailPage({
  params,
  searchParams,
}: {
  params: Promise<{ id: string }>;
  searchParams: Promise<{
    created?: string | string[];
    updated?: string | string[];
  }>;
}) {
  const [{ id }, resolvedSearchParams] = await Promise.all([
    params,
    searchParams,
  ]);
  const created = resolvedSearchParams.created === "1";
  const updated = resolvedSearchParams.updated === "1";

  return (
    <AccountDetail key={id} accountId={id} created={created} updated={updated} />
  );
}
