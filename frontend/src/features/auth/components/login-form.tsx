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
  parseAuthApiError,
  validateAuthSuccessResponse,
  type AuthFieldErrors,
} from "@/features/auth/lib/auth-error-mapper";
import {
  formatZodFieldErrors,
  loginSchema,
} from "@/lib/validation/auth-schemas";

export function LoginForm() {
  const router = useRouter();
  const [email, setEmail] = React.useState("");
  const [password, setPassword] = React.useState("");
  const [fieldErrors, setFieldErrors] = React.useState<AuthFieldErrors>({});
  const [formError, setFormError] = React.useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = React.useState(false);

  async function handleSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (isSubmitting) {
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
    setIsSubmitting(true);

    try {
      const response = await fetch("/api/auth/login", {
        method: "POST",
        credentials: "same-origin",
        headers: {
          "Content-Type": "application/json",
        },
        body: JSON.stringify({
          email: parsed.data.email,
          password: parsed.data.password,
        }),
      });

      if (!response.ok) {
        const apiError = await parseAuthApiError(response, "login");
        setFormError(apiError.formError);
        setFieldErrors(apiError.fieldErrors);
        setIsSubmitting(false);
        return;
      }

      const validationError = await validateAuthSuccessResponse(response, 200);
      if (validationError) {
        setFormError(validationError);
        setIsSubmitting(false);
        return;
      }

      router.replace("/tenants");
      router.refresh();
    } catch {
      setFormError(
        "Sunucu ile bağlantı kurulamadı. İnternet bağlantınızı kontrol edip tekrar deneyin."
      );
      setIsSubmitting(false);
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
        <form onSubmit={handleSubmit} noValidate className="space-y-4">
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
        <span>
          Henüz hesabınız yok mu?{" "}
          <Link
            href="/register"
            className="font-medium text-foreground underline-offset-4 hover:underline"
          >
            Hesap oluştur
          </Link>
        </span>
      </CardFooter>
    </Card>
  );
}
