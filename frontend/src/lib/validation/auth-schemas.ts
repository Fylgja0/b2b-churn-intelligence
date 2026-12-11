import { z } from "zod";
import type {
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

export type LoginInput = z.infer<typeof loginSchema>;
export type RegisterInput = z.infer<typeof registerSchema>;

export const authUserResponseSchema: z.ZodType<AuthUserResponse> = z.object({
  id: z.string().min(1),
  email: z.string().min(1),
  userName: z.string().min(1),
  createdAt: z.string().min(1),
});

export const sessionResponseSchema: z.ZodType<SessionResponse> = z.object({
  user: authUserResponseSchema,
});

export const backendAuthResponseSchema: z.ZodType<BackendAuthResponse> =
  z.object({
    accessToken: z.string().min(1),
    tokenType: z.string().refine((value) => value === "Bearer", {
      message: "Desteklenmeyen token türü.",
    }),
    expiresAt: z.string().min(1),
    user: authUserResponseSchema,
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
