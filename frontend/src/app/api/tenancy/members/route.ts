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
  addTenantMemberByEmail,
  listTenantMembers,
} from "@/lib/tenants/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import { addTenantMemberSchema } from "@/lib/validation/tenant-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type {
  TenantMemberDto,
  TenantMembersListResponse,
} from "@/types/tenant";

export async function GET(): Promise<
  NextResponse<TenantMembersListResponse | ApiErrorResponse>
> {
  try {
    const auth = await requireBffSessionAndTenant();
    if (!auth.ok) {
      return auth.response;
    }

    const members = await listTenantMembers(auth.accessToken, auth.tenantId);
    return bffJsonResponse({ members }, 200);
  } catch (error) {
    return handleBffError(error);
  }
}

export async function POST(
  request: Request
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

    const body = await parseBffJsonBody(request);
    if (!body.ok) {
      return body.response;
    }

    const parsedBody = addTenantMemberSchema.safeParse(body.data);
    if (!parsedBody.success) {
      return bffErrorResponse(
        400,
        "Doğrulama hatası.",
        "Üye ekleme bilgileri geçersiz.",
        formatZodFieldErrors(parsedBody.error)
      );
    }

    const added = await addTenantMemberByEmail(
      auth.accessToken,
      auth.tenantId,
      parsedBody.data
    );

    return bffJsonResponse(added, 201);
  } catch (error) {
    return handleBffError(error);
  }
}
