import { z } from "zod";
import type {
  AuthConfigResponse,
  AuthMessageResponse,
  AuthUserResponse,
  BackendAuthResponse,
  SessionResponse,
} from "@/types/auth";

const emailField = z
  .string({ error: "E-posta adresi zorunludur." })
  .trim()
  .min(1, "E-posta adresi zorunludur.")
  .pipe(z.email("Geçerli bir e-posta adresi girin."));

export const loginSchema = z.object({
  email: emailField,
  password: z
    .string({ error: "Parola zorunludur." })
    .min(1, "Parola zorunludur."),
});

export const registerSchema = z.object({
  email: emailField,
  password: z
    .string({ error: "Parola zorunludur." })
    .min(1, "Parola zorunludur.")
    .min(12, "Parola en az 12 karakter olmalıdır."),
});

export const forgotPasswordSchema = z.object({
  email: emailField,
});

export const resetPasswordRequestSchema = z.object({
  email: emailField,
  token: z
    .string({ error: "Sıfırlama bağlantısı geçersiz." })
    .trim()
    .min(1, "Sıfırlama bağlantısı geçersiz."),
  newPassword: z
    .string({ error: "Yeni parola zorunludur." })
    .min(1, "Yeni parola zorunludur.")
    .min(12, "Yeni parola en az 12 karakter olmalıdır."),
});

export const resetPasswordFormSchema = resetPasswordRequestSchema
  .extend({
    confirmPassword: z
      .string({ error: "Parola tekrarı zorunludur." })
      .min(1, "Parola tekrarı zorunludur."),
  })
  .refine((value) => value.newPassword === value.confirmPassword, {
    path: ["confirmPassword"],
    message: "Parolalar eşleşmiyor.",
  });

export type LoginInput = z.infer<typeof loginSchema>;
export type RegisterInput = z.infer<typeof registerSchema>;
export type ForgotPasswordInput = z.infer<typeof forgotPasswordSchema>;
export type ResetPasswordRequestInput = z.infer<
  typeof resetPasswordRequestSchema
>;
export type ResetPasswordFormInput = z.infer<typeof resetPasswordFormSchema>;

export const authConfigResponseSchema: z.ZodType<AuthConfigResponse> = z.object({
  publicRegistrationEnabled: z.boolean(),
  passwordResetEnabled: z.boolean(),
});

export const authMessageResponseSchema: z.ZodType<AuthMessageResponse> =
  z.object({
    message: z.string().min(1),
  });

export const authUserResponseSchema: z.ZodType<AuthUserResponse> = z.object({
  id: z.string().min(1),
  email: z.string().min(1),
  userName: z.string().min(1),
  createdAt: z.string().min(1),
});

export const sessionMetadataSchema = z.object({
  accessTokenExpiresAt: z.string().min(1),
  idleExpiresAt: z.string().min(1),
  absoluteExpiresAt: z.string().min(1),
});

export const sessionActivityResponseSchema = z.object({
  lastActivityAt: z.string().min(1),
  idleExpiresAt: z.string().min(1),
  absoluteExpiresAt: z.string().min(1),
});

export const sessionResponseSchema: z.ZodType<SessionResponse> = z.object({
  user: authUserResponseSchema,
  session: sessionMetadataSchema.optional(),
});

export const backendAuthResponseSchema: z.ZodType<BackendAuthResponse> =
  z.object({
    accessToken: z.string().min(1),
    tokenType: z.string().refine((value) => value === "Bearer", {
      message: "Desteklenmeyen token türü.",
    }),
    expiresAt: z.string().min(1),
    user: authUserResponseSchema,
    refreshToken: z.string().min(1),
    sessionId: z.string().min(1),
    idleExpiresAt: z.string().min(1),
    absoluteExpiresAt: z.string().min(1),
  });

export function formatZodFieldErrors(
  error: z.ZodError
): Record<string, string[]> {
  const { formErrors, fieldErrors } = z.flattenError(error);
  const normalized: Record<string, string[]> = {};

  for (const [key, messages] of Object.entries(fieldErrors)) {
    if (Array.isArray(messages) && messages.length > 0) {
      normalized[key] = messages.filter(
        (msg): msg is string => typeof msg === "string" && msg.length > 0
      );
    }
  }

  if (formErrors.length > 0) {
    normalized._form = formErrors;
  }

  return normalized;
}
