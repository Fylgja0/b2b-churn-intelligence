import { Suspense } from "react";
import type { Metadata } from "next";
import { LoginForm } from "@/features/auth/components/login-form";
import { fetchAuthConfig } from "@/lib/auth/auth-config";

export const metadata: Metadata = {
  title: "Giriş Yap",
};

async function LoginPageContent() {
  const config = await fetchAuthConfig();
  return (
    <LoginForm
      publicRegistrationEnabled={config.publicRegistrationEnabled}
      passwordResetEnabled={config.passwordResetEnabled}
    />
  );
}

export default function LoginPage() {
  return (
    <Suspense fallback={<LoginForm publicRegistrationEnabled={false} passwordResetEnabled={false} />}>
      <LoginPageContent />
    </Suspense>
  );
}
