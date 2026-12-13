import type { Metadata } from "next";
import { SubscriptionCreateForm } from "@/features/subscriptions/components/subscription-create-form";

export const metadata: Metadata = {
  title: "Yeni Abonelik",
};

export default function NewSubscriptionPage() {
  return <SubscriptionCreateForm />;
}
