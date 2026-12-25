"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { Loader2, UserPlus } from "lucide-react";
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
  parseAuthApiError,
  parseAuthSuccessResponse,
  type AuthFieldErrors,
} from "@/features/auth/lib/auth-error-mapper";
import { persistSessionMetadata } from "@/features/auth/lib/session-activity";
import {
  formatZodFieldErrors,
  registerSchema,
} from "@/lib/validation/auth-schemas";

const REGISTER_REQUEST_TIMEOUT_MS = 20_000;

export interface RegisterFormProps {
  publicRegistrationEnabled?: boolean;
}

export function RegisterForm({
  publicRegistrationEnabled = true,
}: RegisterFormProps) {
  const router = useRouter();
  const [email, setEmail] = React.useState("");
  const [password, setPassword] = React.useState("");
  const [fieldErrors, setFieldErrors] = React.useState<AuthFieldErrors>({});
  const [formError, setFormError] = React.useState<string | null>(null);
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

  if (!publicRegistrationEnabled) {
    return (
      <Card className="shadow-2xs">
        <CardHeader className="space-y-1.5">
          <CardTitle className="text-xl font-semibold tracking-tight">
            Herkese Açık Kayıt Kapalı
          </CardTitle>
          <CardDescription className="text-sm leading-relaxed">
            Bu ortamda yeni hesap kaydı devre dışı bırakılmıştır. Mevcut
            hesabınızla giriş yapabilir veya çalışma alanı yöneticinizden erişim
            talep edebilirsiniz.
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

    const parsed = registerSchema.safeParse({ email, password });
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
    const timeoutId = setTimeout(() => {
      controller.abort();
    }, REGISTER_REQUEST_TIMEOUT_MS);

    try {
      const response = await fetch("/api/auth/register", {
        method: "POST",
        credentials: "same-origin",
        cache: "no-store",
        signal: controller.signal,
        headers: {
          "Content-Type": "application/json",
        },
        body: JSON.stringify({
          email: parsed.data.email,
          password: parsed.data.password,
        }),
      });

      if (!isMountedRef.current) {
        return;
      }

      if (!response.ok) {
        const apiError = await parseAuthApiError(response, "register");
        setFormError(apiError.formError);
        setFieldErrors(apiError.fieldErrors);
        return;
      }

      const parsedSuccess = await parseAuthSuccessResponse(response, 201);
      if (!parsedSuccess.ok) {
        setFormError(parsedSuccess.error);
        return;
      }

      persistSessionMetadata(parsedSuccess.data.session);
      router.replace("/tenants");
      router.refresh();
    } catch (error) {
      if (!isMountedRef.current) {
        return;
      }

      if (error instanceof DOMException && error.name === "AbortError") {
        setFormError(
          "Kayıt isteği zaman aşımına uğradı. Lütfen tekrar deneyin."
        );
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
          Hesap Oluştur
        </CardTitle>
        <CardDescription className="text-sm leading-relaxed">
          Yeni bir hesap oluşturarak kendi çalışma alanınızı kurmaya başlayın.
        </CardDescription>
      </CardHeader>

      <CardContent>
        <form method="post" onSubmit={handleSubmit} noValidate className="space-y-4">
          <AuthFormError message={formError} />

          <AuthFormField
            id="register-email"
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
            id="register-password"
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
            autoComplete="new-password"
            placeholder="En az 12 karakter"
            helperText="Parolanız en az 12 karakter uzunluğunda olmalıdır."
            error={fieldErrors.password}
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
                <span>Hesap oluşturuluyor...</span>
              </>
            ) : (
              <>
                <UserPlus className="size-4" aria-hidden="true" />
                <span>Hesap Oluştur</span>
              </>
            )}
          </Button>
        </form>
      </CardContent>

      <CardFooter className="justify-center text-xs text-muted-foreground">
        <span>
          Zaten hesabınız var mı?{" "}
          <Link
            href="/login"
            className="font-medium text-foreground underline-offset-4 hover:underline"
          >
            Giriş yap
          </Link>
        </span>
      </CardFooter>
    </Card>
  );
}
