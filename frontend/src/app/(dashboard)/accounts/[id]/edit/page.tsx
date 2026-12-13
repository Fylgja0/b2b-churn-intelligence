import type { Metadata } from "next";
import { AccountEditForm } from "@/features/accounts/components/account-edit-form";

export const metadata: Metadata = {
  title: "Hesap Düzenle",
};

export default async function AccountEditPage({
  params,
}: {
  params: Promise<{ id: string }>;
}) {
  const { id } = await params;

  return <AccountEditForm key={id} accountId={id} />;
}
