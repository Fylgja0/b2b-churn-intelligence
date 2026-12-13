import { NextResponse } from "next/server";
import {
  bffErrorResponse,
  bffJsonResponse,
  handleBffError,
  parseBffJsonBody,
  requireBffSessionAndTenant,
  requireValidCsrf,
} from "@/lib/api/bff-route-helpers";
import {
  removeTenantMember,
  updateTenantMemberRole,
} from "@/lib/tenants/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import {
  tenantMemberUserIdSchema,
  updateTenantMemberRoleSchema,
} from "@/lib/validation/tenant-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { TenantMemberDto } from "@/types/tenant";

export async function PATCH(
  request: Request,
  context: { params: Promise<{ userId: string }> }
): Promise<NextResponse<TenantMemberDto | ApiErrorResponse>> {
  try {
    const csrfError = requireValidCsrf(request);
    if (csrfError) {
      return csrfError;
    }

    const auth = await requireBffSessionAndTenant();
    if (!auth.ok) {
      return auth.response;
    }

    const { userId } = await context.params;
    const parsedUserId = tenantMemberUserIdSchema.safeParse(userId);
    if (!parsedUserId.success) {
      return bffErrorResponse(
        400,
        "Geçersiz kullanıcı kimliği.",
        "Kullanıcı kimliği geçerli bir UUID olmalıdır."
      );
    }

    const body = await parseBffJsonBody(request);
    if (!body.ok) {
      return body.response;
    }

    const parsedBody = updateTenantMemberRoleSchema.safeParse(body.data);
    if (!parsedBody.success) {
      return bffErrorResponse(
        400,
        "Doğrulama hatası.",
        "Üye rolü güncelleme bilgisi geçersiz.",
        formatZodFieldErrors(parsedBody.error)
      );
    }

    const updated = await updateTenantMemberRole(
      auth.accessToken,
      auth.tenantId,
      parsedUserId.data,
      parsedBody.data.role
    );

    return bffJsonResponse(updated, 200);
  } catch (error) {
    return handleBffError(error);
  }
}

export async function DELETE(
  request: Request,
  context: { params: Promise<{ userId: string }> }
): Promise<NextResponse<TenantMemberDto | ApiErrorResponse>> {
  try {
    const csrfError = requireValidCsrf(request);
    if (csrfError) {
      return csrfError;
    }

    const auth = await requireBffSessionAndTenant();
    if (!auth.ok) {
      return auth.response;
    }

    const { userId } = await context.params;
    const parsedUserId = tenantMemberUserIdSchema.safeParse(userId);
    if (!parsedUserId.success) {
      return bffErrorResponse(
        400,
        "Geçersiz kullanıcı kimliği.",
        "Kullanıcı kimliği geçerli bir UUID olmalıdır."
      );
    }

    const removed = await removeTenantMember(
      auth.accessToken,
      auth.tenantId,
      parsedUserId.data
    );

    return bffJsonResponse(removed, 200);
  } catch (error) {
    return handleBffError(error);
  }
}
