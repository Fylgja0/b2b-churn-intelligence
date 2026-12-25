import "server-only";

import {
  BackendApiError,
  BackendConfigurationError,
  BackendUnavailableError,
} from "@/lib/api/backend-errors";
import {
  getAccessTokenCookie,
  getActiveTenantCookie,
  getRefreshTokenCookie,
} from "@/lib/auth/cookies";
import { fetchSessionUserByToken } from "@/lib/auth/session";
import { listUserTenants, verifyTenantContext } from "@/lib/tenants/service";
import { tenantIdSchema } from "@/lib/validation/tenant-schemas";
import type { AuthUserResponse } from "@/types/auth";
import type {
  TenantContextResponse,
  TenantSummaryResponse,
} from "@/types/tenant";

export type RequestSessionResult =
  | {
      status: "authenticated";
      user: AuthUserResponse;
      accessToken: string;
    }
  | {
      status: "refresh-required";
    }
  | {
      status: "unauthenticated";
    }
  | {
      status: "unavailable";
    };

export type DashboardAccessResult =
  | {
      status: "authorized";
      user: AuthUserResponse;
      tenantContext: TenantContextResponse;
      tenant: TenantSummaryResponse;
    }
  | {
      status: "refresh-required";
    }
  | {
      status: "unauthenticated";
    }
  | {
      status: "tenant-required";
      user: AuthUserResponse;
    }
  | {
      status: "unavailable";
    };

export async function resolveRequestSession(): Promise<RequestSessionResult> {
  const accessToken = await getAccessTokenCookie();
  if (!accessToken) {
    const refreshToken = await getRefreshTokenCookie();
    return refreshToken
      ? { status: "refresh-required" }
      : { status: "unauthenticated" };
  }

  try {
    const user = await fetchSessionUserByToken(accessToken);
    return {
      status: "authenticated",
      user,
      accessToken,
    };
  } catch (error) {
    if (error instanceof BackendApiError) {
      if (error.status === 401) {
        const refreshToken = await getRefreshTokenCookie();
        return refreshToken
          ? { status: "refresh-required" }
          : { status: "unauthenticated" };
      }

      return { status: "unavailable" };
    }

    if (
      error instanceof BackendUnavailableError ||
      error instanceof BackendConfigurationError
    ) {
      return { status: "unavailable" };
    }

    throw error;
  }
}

export async function resolveDashboardAccess(): Promise<DashboardAccessResult> {
  const session = await resolveRequestSession();
  if (session.status !== "authenticated") {
    return session;
  }

  const rawTenantId = await getActiveTenantCookie();
  if (!rawTenantId) {
    return {
      status: "tenant-required",
      user: session.user,
    };
  }

  const parsedTenantId = tenantIdSchema.safeParse(rawTenantId);
  if (!parsedTenantId.success) {
    return {
      status: "tenant-required",
      user: session.user,
    };
  }

  let tenantContext: TenantContextResponse;
  try {
    tenantContext = await verifyTenantContext(
      session.accessToken,
      parsedTenantId.data
    );
  } catch (error) {
    if (error instanceof BackendApiError) {
      if (error.status === 401) {
        return { status: "unauthenticated" };
      }

      if (error.status === 400 || error.status === 404) {
        return {
          status: "tenant-required",
          user: session.user,
        };
      }

      return { status: "unavailable" };
    }

    if (
      error instanceof BackendUnavailableError ||
      error instanceof BackendConfigurationError
    ) {
      return { status: "unavailable" };
    }

    throw error;
  }

  let tenants: TenantSummaryResponse[];
  try {
    tenants = await listUserTenants(session.accessToken);
  } catch (error) {
    if (error instanceof BackendApiError) {
      if (error.status === 401) {
        return { status: "unauthenticated" };
      }

      return { status: "unavailable" };
    }

    if (
      error instanceof BackendUnavailableError ||
      error instanceof BackendConfigurationError
    ) {
      return { status: "unavailable" };
    }

    throw error;
  }

  const matchedTenant = tenants.find(
    (item) =>
      item.tenantId.toLowerCase() === tenantContext.tenantId.toLowerCase()
  );

  if (!matchedTenant) {
    return {
      status: "tenant-required",
      user: session.user,
    };
  }

  if (matchedTenant.role !== tenantContext.role) {
    return { status: "unavailable" };
  }

  return {
    status: "authorized",
    user: session.user,
    tenantContext,
    tenant: {
      tenantId: tenantContext.tenantId,
      name: matchedTenant.name,
      slug: matchedTenant.slug,
      role: tenantContext.role,
    },
  };
}
