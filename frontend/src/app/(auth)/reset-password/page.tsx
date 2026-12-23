import { Suspense } from "react";
import type { Metadata } from "next";
import { ResetPasswordForm } from "@/features/auth/components/reset-password-form";
import { fetchAuthConfig } from "@/lib/auth/auth-config";

export const metadata: Metadata = {
  title: "Parola Sıfırla",
};

async function ResetPasswordPageContent() {
  const config = await fetchAuthConfig();
  return (
    <ResetPasswordForm passwordResetEnabled={config.passwordResetEnabled} />
  );
}

export default function ResetPasswordPage() {
  return (
    <Suspense fallback={<ResetPasswordForm passwordResetEnabled={false} />}>
      <ResetPasswordPageContent />
    </Suspense>
  );
}
