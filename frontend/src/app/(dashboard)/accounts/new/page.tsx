import type { Metadata } from "next";
import { AccountCreateForm } from "@/features/accounts/components/account-create-form";

export const metadata: Metadata = {
  title: "Yeni Hesap",
};

export default function NewAccountPage() {
  return <AccountCreateForm />;
}
