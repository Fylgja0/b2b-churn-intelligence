import "server-only";

import { BACKEND_API_PATHS, backendFetchJson } from "@/lib/api/backend-client";
import { authConfigResponseSchema } from "@/lib/validation/auth-schemas";
import type { AuthConfigResponse } from "@/types/auth";

const AUTH_CONFIG_TIMEOUT_MS = 8_000;

export async function fetchAuthConfig(): Promise<AuthConfigResponse> {
  try {
    const result = await backendFetchJson<unknown>(BACKEND_API_PATHS.authConfig, {
      method: "GET",
      timeoutMs: AUTH_CONFIG_TIMEOUT_MS,
    });

    const parsed = authConfigResponseSchema.safeParse(result.data);
    if (!parsed.success) {
      return {
        publicRegistrationEnabled: false,
        passwordResetEnabled: false,
      };
    }

    return parsed.data;
  } catch {
    return {
      publicRegistrationEnabled: false,
      passwordResetEnabled: false,
    };
  }
}
