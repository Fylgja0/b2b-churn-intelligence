"use client";

import * as React from "react";
import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { CheckCircle2, KeyRound, Loader2 } from "lucide-react";
import { Button } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { AuthFormError } from "@/features/auth/components/auth-form-error";
import { AuthFormField } from "@/features/auth/components/auth-form-field";
import {
  formatZodFieldErrors,
  resetPasswordFormSchema,
} from "@/lib/validation/auth-schemas";

const REQUEST_TIMEOUT_MS = 20_000;

export interface ResetPasswordFormProps {
  passwordResetEnabled?: boolean;
}

export function ResetPasswordForm({
  passwordResetEnabled = false,
}: ResetPasswordFormProps) {
  const searchParams = useSearchParams();
  const [email] = React.useState(
    () => searchParams.get("email")?.trim() ?? ""
  );
  const [token, setToken] = React.useState(
    () => searchParams.get("token")?.trim() ?? ""
  );
  const [newPassword, setNewPassword] = React.useState("");
  const [confirmPassword, setConfirmPassword] = React.useState("");
  const [fieldErrors, setFieldErrors] = React.useState<{
    newPassword?: string;
    confirmPassword?: string;
  }>({});
  const [formError, setFormError] = React.useState<string | null>(null);
  const [successMessage, setSuccessMessage] = React.useState<string | null>(
    null
  );
  const [isSubmitting, setIsSubmitting] = React.useState(false);

  const isMountedRef = React.useRef(true);
  const submitInFlightRef = React.useRef(false);
  const activeControllerRef = React.useRef<AbortController | null>(null);

  React.useEffect(() => {
    isMountedRef.current = true;
    const hasSensitiveParams =
      searchParams.has("email") || searchParams.has("token");

    // Remove sensitive token from browser history URL bar immediately after reading.
    if (hasSensitiveParams && typeof window !== "undefined") {
      window.history.replaceState({}, "", "/reset-password");
    }

    return () => {
      isMountedRef.current = false;
      activeControllerRef.current?.abort();
    };
  }, [searchParams]);

  if (!passwordResetEnabled) {
    return (
      <Card className="shadow-2xs">
        <CardHeader className="space-y-1.5">
          <CardTitle className="text-xl font-semibold tracking-tight">
            Parola Sıfırlama Şu Anda Pasif
          </CardTitle>
          <CardDescription className="text-sm leading-relaxed">
            Bu ortamda parola sıfırlama işlemi devre dışı bırakılmıştır.
          </CardDescription>
        </CardHeader>
        <CardFooter className="justify-center text-xs text-muted-foreground">
          <Link
            href="/login"
            className="font-medium text-foreground underline-offset-4 hover:underline"
          >
            Giriş ekranına dön
          </Link>
        </CardFooter>
      </Card>
    );
  }

  async function handleSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (submitInFlightRef.current) {
      return;
    }

    setFormError(null);

    const parsed = resetPasswordFormSchema.safeParse({
      email,
      token,
      newPassword,
      confirmPassword,
    });

    if (!parsed.success) {
      const formatted = formatZodFieldErrors(parsed.error);
      if (formatted.email?.[0] || formatted.token?.[0]) {
        setFormError(
          "Parola sıfırlama bağlantısı eksik veya geçersiz. Lütfen yeni bir sıfırlama bağlantısı isteyin."
        );
      }
      setFieldErrors({
        newPassword: formatted.newPassword?.[0],
        confirmPassword: formatted.confirmPassword?.[0],
      });
      return;
    }

    setFieldErrors({});
    submitInFlightRef.current = true;
    setIsSubmitting(true);

    const controller = new AbortController();
    activeControllerRef.current = controller;
    const timeoutId = setTimeout(() => {
      controller.abort();
    }, REQUEST_TIMEOUT_MS);

    try {
      const response = await fetch("/api/auth/reset-password", {
        method: "POST",
        credentials: "same-origin",
        cache: "no-store",
        signal: controller.signal,
        headers: {
          "Content-Type": "application/json",
        },
        body: JSON.stringify({
          email: parsed.data.email,
          token: parsed.data.token,
          newPassword: parsed.data.newPassword,
        }),
      });

      if (!isMountedRef.current) {
        return;
      }

      if (!response.ok) {
        const body = (await response.json().catch(() => null)) as {
          detail?: string;
        } | null;
        setFormError(
          body?.detail ??
            "Parola sıfırlama bağlantısı geçersiz veya süresi dolmuş. Lütfen yeni bir bağlantı isteyin."
        );
        return;
      }

      setSuccessMessage(
        "Parolanız başarıyla güncellendi. Artık yeni parolanızla giriş yapabilirsiniz."
      );
      setNewPassword("");
      setConfirmPassword("");
      setToken("");
    } catch (error) {
      if (!isMountedRef.current) {
        return;
      }

      if (error instanceof DOMException && error.name === "AbortError") {
        setFormError("İstek zaman aşımına uğradı. Lütfen tekrar deneyin.");
      } else {
        setFormError(
          "Sunucu ile bağlantı kurulamadı. İnternet bağlantınızı kontrol edip tekrar deneyin."
        );
      }
    } finally {
      clearTimeout(timeoutId);
      if (activeControllerRef.current === controller) {
        activeControllerRef.current = null;
      }
      submitInFlightRef.current = false;
      if (isMountedRef.current) {
        setIsSubmitting(false);
      }
    }
  }

  return (
    <Card className="shadow-2xs">
      <CardHeader className="space-y-1.5">
        <CardTitle className="text-xl font-semibold tracking-tight">
          Yeni Parola Belirle
        </CardTitle>
        <CardDescription className="text-sm leading-relaxed">
          Hesabınız için en az 12 karakter uzunluğunda yeni bir parola belirleyin.
        </CardDescription>
      </CardHeader>

      <CardContent>
        {successMessage ? (
          <div className="space-y-4">
            <div
              role="status"
              className="flex items-start gap-2.5 rounded-lg border border-emerald-500/30 bg-emerald-500/10 p-3.5 text-sm text-emerald-900 dark:text-emerald-200"
            >
              <CheckCircle2
                className="mt-0.5 size-4 shrink-0"
                aria-hidden="true"
              />
              <span>{successMessage}</span>
            </div>
            <Link
              href="/login"
              className="inline-flex h-10 w-full items-center justify-center rounded-md bg-primary px-4 text-sm font-medium text-primary-foreground transition-colors hover:bg-primary/90"
            >
              Giriş Yap
            </Link>
          </div>
        ) : (
          <form method="post" onSubmit={handleSubmit} noValidate className="space-y-4">
            <AuthFormError message={formError} />

            <AuthFormField
              id="reset-new-password"
              name="newPassword"
              label="Yeni Parola"
              type="password"
              value={newPassword}
              onChange={(value) => {
                setNewPassword(value);
                if (fieldErrors.newPassword) {
                  setFieldErrors((prev) => ({
                    ...prev,
                    newPassword: undefined,
                  }));
                }
              }}
              autoComplete="new-password"
              placeholder="En az 12 karakter"
              helperText="Parolanız en az 12 karakter uzunluğunda olmalıdır."
              error={fieldErrors.newPassword}
              disabled={isSubmitting}
              showPasswordToggle
            />

            <AuthFormField
              id="reset-confirm-password"
              name="confirmPassword"
              label="Yeni Parola (Tekrar)"
              type="password"
              value={confirmPassword}
              onChange={(value) => {
                setConfirmPassword(value);
                if (fieldErrors.confirmPassword) {
                  setFieldErrors((prev) => ({
                    ...prev,
                    confirmPassword: undefined,
                  }));
                }
              }}
              autoComplete="new-password"
              placeholder="Yeni parolanızı tekrar girin"
              error={fieldErrors.confirmPassword}
              disabled={isSubmitting}
              showPasswordToggle
            />

            <Button
              type="submit"
              size="lg"
              disabled={isSubmitting}
              className="mt-2 w-full"
            >
              {isSubmitting ? (
                <>
                  <Loader2 className="size-4 animate-spin" aria-hidden="true" />
                  <span>Güncelleniyor...</span>
                </>
              ) : (
                <>
                  <KeyRound className="size-4" aria-hidden="true" />
                  <span>Parolayı Güncelle</span>
                </>
              )}
            </Button>
          </form>
        )}
      </CardContent>

      <CardFooter className="justify-center text-xs text-muted-foreground">
        <Link
          href="/forgot-password"
          className="font-medium text-foreground underline-offset-4 hover:underline"
        >
          Yeni sıfırlama bağlantısı iste
        </Link>
      </CardFooter>
    </Card>
  );
}
