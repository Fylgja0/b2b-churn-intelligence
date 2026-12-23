import { Suspense } from "react";
import type { Metadata } from "next";
import { RegisterForm } from "@/features/auth/components/register-form";
import { fetchAuthConfig } from "@/lib/auth/auth-config";

export const metadata: Metadata = {
  title: "Hesap Oluştur",
};

async function RegisterPageContent() {
  const config = await fetchAuthConfig();
  return (
    <RegisterForm
      publicRegistrationEnabled={config.publicRegistrationEnabled}
    />
  );
}

export default function RegisterPage() {
  return (
    <Suspense fallback={<RegisterForm publicRegistrationEnabled={false} />}>
      <RegisterPageContent />
    </Suspense>
  );
}
