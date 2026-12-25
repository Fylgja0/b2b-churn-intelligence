"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { Loader2, LogIn } from "lucide-react";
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
  AUTH_NETWORK_ERROR_MESSAGE,
  LOGIN_TIMEOUT_ERROR_MESSAGE,
  parseAuthApiError,
  parseAuthSuccessResponse,
  type AuthFieldErrors,
} from "@/features/auth/lib/auth-error-mapper";
import { persistSessionMetadata } from "@/features/auth/lib/session-activity";
import {
  formatZodFieldErrors,
  loginSchema,
} from "@/lib/validation/auth-schemas";

const LOGIN_REQUEST_TIMEOUT_MS = 20_000;

export interface LoginFormProps {
  publicRegistrationEnabled?: boolean;
  passwordResetEnabled?: boolean;
}

export function LoginForm({
  publicRegistrationEnabled = true,
  passwordResetEnabled = false,
}: LoginFormProps) {
  const router = useRouter();
  const [email, setEmail] = React.useState("");
  const [password, setPassword] = React.useState("");
  const [fieldErrors, setFieldErrors] = React.useState<AuthFieldErrors>({});
  const [formError, setFormError] = React.useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = React.useState(false);

  const activeControllerRef = React.useRef<AbortController | null>(null);
  const submitInFlightRef = React.useRef(false);
  const isMountedRef = React.useRef(true);

  React.useEffect(() => {
    isMountedRef.current = true;
    return () => {
      isMountedRef.current = false;
      activeControllerRef.current?.abort();
      activeControllerRef.current = null;
      submitInFlightRef.current = false;
    };
  }, []);

  async function handleSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (submitInFlightRef.current || isSubmitting) {
      return;
    }

    setFormError(null);

    const parsed = loginSchema.safeParse({ email, password });
    if (!parsed.success) {
      const formatted = formatZodFieldErrors(parsed.error);
      setFieldErrors({
        email: formatted.email?.[0],
        password: formatted.password?.[0],
      });
      return;
    }

    setFieldErrors({});
    submitInFlightRef.current = true;
    setIsSubmitting(true);

    const controller = new AbortController();
    activeControllerRef.current = controller;
    let didTimeout = false;
    const timeoutId = setTimeout(() => {
      didTimeout = true;
      controller.abort();
    }, LOGIN_REQUEST_TIMEOUT_MS);

    try {
      const response = await fetch("/api/auth/login", {
        method: "POST",
        credentials: "same-origin",
        cache: "no-store",
        headers: {
          "Content-Type": "application/json",
        },
        body: JSON.stringify({
          email: parsed.data.email,
          password: parsed.data.password,
        }),
        signal: controller.signal,
      });

      if (!isMountedRef.current) {
        return;
      }

      if (!response.ok) {
        const apiError = await parseAuthApiError(response, "login");
        if (!isMountedRef.current) {
          return;
        }
        setFormError(apiError.formError);
        setFieldErrors(apiError.fieldErrors);
        return;
      }

      const parsedSuccess = await parseAuthSuccessResponse(response, 200);
      if (!isMountedRef.current) {
        return;
      }
      if (!parsedSuccess.ok) {
        setFormError(parsedSuccess.error);
        return;
      }

      persistSessionMetadata(parsedSuccess.data.session);
      router.replace("/tenants");
      router.refresh();
    } catch {
      if (!isMountedRef.current) {
        return;
      }

      if (didTimeout) {
        setFormError(LOGIN_TIMEOUT_ERROR_MESSAGE);
      } else {
        setFormError(AUTH_NETWORK_ERROR_MESSAGE);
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
          Giriş Yap
        </CardTitle>
        <CardDescription className="text-sm leading-relaxed">
          Kurumsal hesabınızla oturum açarak çalışma alanınıza erişin.
        </CardDescription>
      </CardHeader>

      <CardContent>
        <form method="post" onSubmit={handleSubmit} noValidate className="space-y-4">
          <AuthFormError message={formError} />

          <AuthFormField
            id="login-email"
            name="email"
            label="E-posta"
            type="email"
            value={email}
            onChange={(value) => {
              setEmail(value);
              if (fieldErrors.email) {
                setFieldErrors((prev) => ({ ...prev, email: undefined }));
              }
            }}
            autoComplete="email"
            placeholder="ad.soyad@sirketiniz.com"
            error={fieldErrors.email}
            disabled={isSubmitting}
          />

          <AuthFormField
            id="login-password"
            name="password"
            label="Parola"
            type="password"
            value={password}
            onChange={(value) => {
              setPassword(value);
              if (fieldErrors.password) {
                setFieldErrors((prev) => ({ ...prev, password: undefined }));
              }
            }}
            autoComplete="current-password"
            placeholder="Parolanızı girin"
            error={fieldErrors.password}
            disabled={isSubmitting}
            showPasswordToggle
          />

          {passwordResetEnabled ? (
            <div className="flex justify-end">
              <Link
                href="/forgot-password"
                className="text-xs font-medium text-muted-foreground underline-offset-4 hover:text-foreground hover:underline"
              >
                Parolamı unuttum
              </Link>
            </div>
          ) : null}

          <Button
            type="submit"
            size="lg"
            disabled={isSubmitting}
            className="mt-2 w-full"
          >
            {isSubmitting ? (
              <>
                <Loader2 className="size-4 animate-spin" aria-hidden="true" />
                <span>Giriş yapılıyor...</span>
              </>
            ) : (
              <>
                <LogIn className="size-4" aria-hidden="true" />
                <span>Giriş Yap</span>
              </>
            )}
          </Button>
        </form>
      </CardContent>

      <CardFooter className="justify-center text-xs text-muted-foreground">
        {publicRegistrationEnabled ? (
          <span>
            Henüz hesabınız yok mu?{" "}
            <Link
              href="/register"
              className="font-medium text-foreground underline-offset-4 hover:underline"
            >
              Hesap oluştur
            </Link>
          </span>
        ) : (
          <span>Bu ortamda herkese açık yeni hesap kaydı kapalıdır.</span>
        )}
      </CardFooter>
    </Card>
  );
}
