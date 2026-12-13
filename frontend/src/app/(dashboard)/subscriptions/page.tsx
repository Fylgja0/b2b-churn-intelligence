import type { Metadata } from "next";
import { SubscriptionList } from "@/features/subscriptions/components/subscription-list";

export const metadata: Metadata = {
  title: "Abonelikler",
};

export default async function SubscriptionsPage({
  searchParams,
}: {
  searchParams: Promise<{ deleted?: string | string[] }>;
}) {
  const resolvedSearchParams = await searchParams;
  const deleted = resolvedSearchParams.deleted === "1";

  return <SubscriptionList deleted={deleted} />;
}
