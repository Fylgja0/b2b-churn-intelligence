"use client";

import * as React from "react";
import Link from "next/link";
import { CheckCircle2, Loader2, Mail } from "lucide-react";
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
  forgotPasswordSchema,
  formatZodFieldErrors,
} from "@/lib/validation/auth-schemas";

const REQUEST_TIMEOUT_MS = 20_000;

export interface ForgotPasswordFormProps {
  passwordResetEnabled?: boolean;
}

export function ForgotPasswordForm({
  passwordResetEnabled = false,
}: ForgotPasswordFormProps) {
  const [email, setEmail] = React.useState("");
  const [emailError, setEmailError] = React.useState<string | undefined>(
    undefined
  );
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
    return () => {
      isMountedRef.current = false;
      activeControllerRef.current?.abort();
    };
  }, []);

  if (!passwordResetEnabled) {
    return (
      <Card className="shadow-2xs">
        <CardHeader className="space-y-1.5">
          <CardTitle className="text-xl font-semibold tracking-tight">
            Parola Sıfırlama Şu Anda Pasif
          </CardTitle>
          <CardDescription className="text-sm leading-relaxed">
            Bu ortamda e-posta ile parola sıfırlama gönderimi etkinleştirilmemiş
            durumdadır. Erişim desteği için sistem yöneticinizle iletişime
            geçebilirsiniz.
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
    setSuccessMessage(null);

    const parsed = forgotPasswordSchema.safeParse({ email });
    if (!parsed.success) {
      const formatted = formatZodFieldErrors(parsed.error);
      setEmailError(formatted.email?.[0]);
      return;
    }

    setEmailError(undefined);
    submitInFlightRef.current = true;
    setIsSubmitting(true);

    const controller = new AbortController();
    activeControllerRef.current = controller;
    const timeoutId = setTimeout(() => {
      controller.abort();
    }, REQUEST_TIMEOUT_MS);

    try {
      const response = await fetch("/api/auth/forgot-password", {
        method: "POST",
        credentials: "same-origin",
        cache: "no-store",
        signal: controller.signal,
        headers: {
          "Content-Type": "application/json",
        },
        body: JSON.stringify({ email: parsed.data.email }),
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
            "Parola sıfırlama isteği şu anda işlenemedi. Lütfen tekrar deneyin."
        );
        return;
      }

      setSuccessMessage(
        "Bu e-posta adresiyle kayıtlı bir hesap varsa, tek kullanımlık parola sıfırlama bağlantısı gönderildi. Lütfen gelen kutunuzu kontrol edin."
      );
      setEmail("");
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
          Parolamı Unuttum
        </CardTitle>
        <CardDescription className="text-sm leading-relaxed">
          Kayıtlı e-posta adresinizi girin; süreli ve tek kullanımlık parola
          sıfırlama bağlantısı gönderelim.
        </CardDescription>
      </CardHeader>

      <CardContent>
        {successMessage ? (
          <div
            role="status"
            className="flex items-start gap-2.5 rounded-lg border border-emerald-500/30 bg-emerald-500/10 p-3.5 text-sm text-emerald-900 dark:text-emerald-200"
          >
            <CheckCircle2 className="mt-0.5 size-4 shrink-0" aria-hidden="true" />
            <span>{successMessage}</span>
          </div>
        ) : (
          <form method="post" onSubmit={handleSubmit} noValidate className="space-y-4">
            <AuthFormError message={formError} />

            <AuthFormField
              id="forgot-email"
              name="email"
              label="E-posta"
              type="email"
              value={email}
              onChange={(value) => {
                setEmail(value);
                if (emailError) {
                  setEmailError(undefined);
                }
              }}
              autoComplete="email"
              placeholder="ad.soyad@sirketiniz.com"
              error={emailError}
              disabled={isSubmitting}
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
                  <span>Gönderiliyor...</span>
                </>
              ) : (
                <>
                  <Mail className="size-4" aria-hidden="true" />
                  <span>Sıfırlama Bağlantısı Gönder</span>
                </>
              )}
            </Button>
          </form>
        )}
      </CardContent>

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
