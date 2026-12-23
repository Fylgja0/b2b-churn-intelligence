import { Suspense } from "react";
import type { Metadata } from "next";
import { ForgotPasswordForm } from "@/features/auth/components/forgot-password-form";
import { fetchAuthConfig } from "@/lib/auth/auth-config";

export const metadata: Metadata = {
  title: "Parolamı Unuttum",
};

async function ForgotPasswordPageContent() {
  const config = await fetchAuthConfig();
  return (
    <ForgotPasswordForm passwordResetEnabled={config.passwordResetEnabled} />
  );
}

export default function ForgotPasswordPage() {
  return (
    <Suspense fallback={<ForgotPasswordForm passwordResetEnabled={false} />}>
      <ForgotPasswordPageContent />
    </Suspense>
  );
}
