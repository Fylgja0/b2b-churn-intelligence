import { NextResponse } from "next/server";
import { BackendApiError, toApiErrorResponse } from "@/lib/api/backend-errors";
import {
  clearAuthCookies,
  getAccessTokenCookie,
  getActiveTenantCookie,
} from "@/lib/auth/cookies";
import { validateCsrfOrigin } from "@/lib/auth/csrf";
import {
  deleteSubscription,
  getSubscriptionById,
  updateSubscription,
} from "@/lib/subscriptions/service";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import {
  subscriptionIdSchema,
  updateSubscriptionSchema,
} from "@/lib/validation/subscription-schemas";
import { tenantIdSchema } from "@/lib/validation/tenant-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { SubscriptionDto } from "@/types/subscription";

const NO_STORE_HEADERS = { "Cache-Control": "no-store" };

function unauthorizedResponse(): NextResponse<ApiErrorResponse> {
  return NextResponse.json(
    {
      status: 401,
      title: "Oturum bulunamadı.",
      detail: "Devam etmek için giriş yapmanız gerekiyor.",
    },
    { status: 401, headers: NO_STORE_HEADERS }
  );
}

function invalidTenantResponse(): NextResponse<ApiErrorResponse> {
  return NextResponse.json(
    {
      status: 400,
      title: "Aktif çalışma alanı bulunamadı.",
      detail: "Devam etmek için geçerli bir çalışma alanı seçmelisiniz.",
    },
    { status: 400, headers: NO_STORE_HEADERS }
  );
}

function invalidSubscriptionIdResponse(): NextResponse<ApiErrorResponse> {
  return NextResponse.json(
    {
      status: 400,
      title: "Geçersiz abonelik kimliği.",
      detail: "Abonelik kimliği geçerli bir UUID olmalıdır.",
    },
    { status: 400, headers: NO_STORE_HEADERS }
  );
}

export async function GET(
  _request: Request,
  context: { params: Promise<{ id: string }> }
): Promise<NextResponse<SubscriptionDto | ApiErrorResponse>> {
  try {
    const accessToken = await getAccessTokenCookie();
    if (!accessToken) {
      return unauthorizedResponse();
    }

    const rawTenantId = await getActiveTenantCookie();
    const parsedTenantId = tenantIdSchema.safeParse(rawTenantId);
    if (!parsedTenantId.success) {
      return invalidTenantResponse();
    }

    const { id } = await context.params;
    const parsedId = subscriptionIdSchema.safeParse(id);
    if (!parsedId.success) {
      return invalidSubscriptionIdResponse();
    }

    const subscription = await getSubscriptionById(
      accessToken,
      parsedTenantId.data,
      parsedId.data
    );

    return NextResponse.json(subscription, {
      status: 200,
      headers: NO_STORE_HEADERS,
    });
  } catch (error) {
    if (error instanceof BackendApiError && error.status === 401) {
      await clearAuthCookies();
    }

    const { status, body } = toApiErrorResponse(error);
    return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
  }
}

export async function PUT(
  request: Request,
  context: { params: Promise<{ id: string }> }
): Promise<NextResponse<SubscriptionDto | ApiErrorResponse>> {
  try {
    const csrfError = validateCsrfOrigin(request);
    if (csrfError) {
      csrfError.headers.set("Cache-Control", "no-store");
      return csrfError;
    }

    const accessToken = await getAccessTokenCookie();
    if (!accessToken) {
      return unauthorizedResponse();
    }

    const rawTenantId = await getActiveTenantCookie();
    const parsedTenantId = tenantIdSchema.safeParse(rawTenantId);
    if (!parsedTenantId.success) {
      return invalidTenantResponse();
    }

    const { id } = await context.params;
    const parsedId = subscriptionIdSchema.safeParse(id);
    if (!parsedId.success) {
      return invalidSubscriptionIdResponse();
    }

    let rawBody: unknown;
    try {
      rawBody = await request.json();
    } catch {
      return NextResponse.json(
        {
          status: 400,
          title: "Geçersiz istek gövdesi.",
          detail: "İstek gövdesi geçerli bir JSON olmalıdır.",
        },
        { status: 400, headers: NO_STORE_HEADERS }
      );
    }

    const parsedBody = updateSubscriptionSchema.safeParse(rawBody);
    if (!parsedBody.success) {
      return NextResponse.json(
        {
          status: 400,
          title: "Doğrulama hatası.",
          detail: "Lütfen abonelik bilgilerini kontrol edin.",
          errors: formatZodFieldErrors(parsedBody.error),
        },
        { status: 400, headers: NO_STORE_HEADERS }
      );
    }

    const updated = await updateSubscription(
      accessToken,
      parsedTenantId.data,
      parsedId.data,
      parsedBody.data
    );

    return NextResponse.json(updated, {
      status: 200,
      headers: NO_STORE_HEADERS,
    });
  } catch (error) {
    if (error instanceof BackendApiError && error.status === 401) {
      await clearAuthCookies();
    }

    const { status, body } = toApiErrorResponse(error);
    return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
  }
}

export async function DELETE(
  request: Request,
  context: { params: Promise<{ id: string }> }
): Promise<NextResponse<null | ApiErrorResponse>> {
  try {
    const csrfError = validateCsrfOrigin(request);
    if (csrfError) {
      csrfError.headers.set("Cache-Control", "no-store");
      return csrfError;
    }

    const accessToken = await getAccessTokenCookie();
    if (!accessToken) {
      return unauthorizedResponse();
    }

    const rawTenantId = await getActiveTenantCookie();
    const parsedTenantId = tenantIdSchema.safeParse(rawTenantId);
    if (!parsedTenantId.success) {
      return invalidTenantResponse();
    }

    const { id } = await context.params;
    const parsedId = subscriptionIdSchema.safeParse(id);
    if (!parsedId.success) {
      return invalidSubscriptionIdResponse();
    }

    await deleteSubscription(accessToken, parsedTenantId.data, parsedId.data);

    return new NextResponse(null, {
      status: 204,
      headers: NO_STORE_HEADERS,
    });
  } catch (error) {
    if (error instanceof BackendApiError && error.status === 401) {
      await clearAuthCookies();
    }

    const { status, body } = toApiErrorResponse(error);
    return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
  }
}
