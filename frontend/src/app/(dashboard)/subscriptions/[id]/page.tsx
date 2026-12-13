import type { Metadata } from "next";
import { SubscriptionDetail } from "@/features/subscriptions/components/subscription-detail";

export const metadata: Metadata = {
  title: "Abonelik Detayı",
};

export default async function SubscriptionDetailPage({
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
    <SubscriptionDetail
      key={id}
      subscriptionId={id}
      created={created}
      updated={updated}
    />
  );
}
