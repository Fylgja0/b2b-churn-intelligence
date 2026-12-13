import type { Metadata } from "next";
import { SubscriptionEditForm } from "@/features/subscriptions/components/subscription-edit-form";

export const metadata: Metadata = {
  title: "Abonelik Düzenle",
};

export default async function SubscriptionEditPage({
  params,
}: {
  params: Promise<{ id: string }>;
}) {
  const { id } = await params;

  return <SubscriptionEditForm key={id} subscriptionId={id} />;
}
