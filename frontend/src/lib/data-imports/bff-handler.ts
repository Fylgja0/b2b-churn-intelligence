import { NextResponse } from "next/server";
import { toApiErrorResponse } from "@/lib/api/backend-errors";
import { MAX_TOTAL_MULTIPART_BYTES } from "@/lib/validation/data-import-schemas";
import type { ApiErrorResponse } from "@/types/auth";
import type { TenantDataImportReport } from "@/types/data-import";

export type DataImportMode = "preview" | "apply";

const NO_STORE_HEADERS = { "Cache-Control": "no-store" };

export interface DataImportBffDependencies {
  validateCsrf: (request: Request) => NextResponse<ApiErrorResponse> | null;
  requireSessionAndTenant: () => Promise<
    | { ok: true; accessToken: string; tenantId: string }
    | { ok: false; response: NextResponse<ApiErrorResponse> }
  >;
  forwardImport: (
    accessToken: string,
    tenantId: string,
    formData: FormData,
    mode: DataImportMode
  ) => Promise<TenantDataImportReport>;
  onError?: (error: unknown) => Promise<NextResponse<ApiErrorResponse>>;
}

function payloadTooLargeResponse(): NextResponse<ApiErrorResponse> {
  return NextResponse.json(
    {
      status: 413,
      title: "Yükleme boyutu sınırı aşıldı.",
      detail: "Toplam multipart istek boyutu 10 MiB sınırını aşıyor.",
    },
    { status: 413, headers: NO_STORE_HEADERS }
  );
}

function isUploadedBlob(value: FormDataEntryValue | null): value is File {
  return (
    value !== null &&
    typeof value !== "string" &&
    typeof value.arrayBuffer === "function"
  );
}

function getUploadedFileName(entry: Blob, fallbackName: string): string {
  if (
    "name" in entry &&
    typeof entry.name === "string" &&
    entry.name.trim().length > 0
  ) {
    return entry.name;
  }

  return fallbackName;
}

async function readBoundedRequestBody(
  request: Request,
  maxBytes: number
): Promise<
  | { ok: true; bytes: Uint8Array<ArrayBuffer> }
  | { ok: false; response: NextResponse<ApiErrorResponse> }
> {
  const rawContentLength = request.headers.get("content-length");
  if (rawContentLength !== null) {
    const parsedLength = Number(rawContentLength.trim());
    if (Number.isFinite(parsedLength) && parsedLength > maxBytes) {
      if (request.body) {
        await request.body.cancel().catch(() => undefined);
      }
      return { ok: false, response: payloadTooLargeResponse() };
    }
  }

  if (!request.body) {
    return { ok: true, bytes: new Uint8Array(0) };
  }

  const reader = request.body.getReader();
  const chunks: Uint8Array[] = [];
  let totalBytes = 0;

  try {
    while (true) {
      const { done, value } = await reader.read();
      if (done) {
        break;
      }

      if (value && value.byteLength > 0) {
        totalBytes += value.byteLength;
        if (totalBytes > maxBytes) {
          await reader.cancel().catch(() => undefined);
          return { ok: false, response: payloadTooLargeResponse() };
        }
        chunks.push(value);
      }
    }
  } finally {
    reader.releaseLock();
  }

  const buffer = new ArrayBuffer(totalBytes);
  const combined = new Uint8Array(buffer);
  let offset = 0;
  for (const chunk of chunks) {
    combined.set(chunk, offset);
    offset += chunk.byteLength;
  }

  return { ok: true, bytes: combined };
}

export async function handleDataImportBffRequest(
  request: Request,
  mode: DataImportMode,
  deps: DataImportBffDependencies
): Promise<NextResponse<TenantDataImportReport | ApiErrorResponse>> {
  const csrfError = deps.validateCsrf(request);
  if (csrfError) {
    return csrfError;
  }

  const session = await deps.requireSessionAndTenant();
  if (!session.ok) {
    return session.response;
  }

  const boundedBody = await readBoundedRequestBody(
    request,
    MAX_TOTAL_MULTIPART_BYTES
  );
  if (!boundedBody.ok) {
    return boundedBody.response;
  }

  let incomingForm: FormData;
  try {
    const contentType = request.headers.get("content-type") ?? "";
    const boundedRequest = new Request(request.url, {
      method: "POST",
      headers: contentType ? { "content-type": contentType } : undefined,
      body: boundedBody.bytes,
    });
    incomingForm = await boundedRequest.formData();
  } catch {
    return NextResponse.json(
      {
        status: 400,
        title: "Geçersiz form verisi.",
        detail: "İstek geçerli bir multipart/form-data yükü içermelidir.",
      },
      { status: 400, headers: NO_STORE_HEADERS }
    );
  }

  const plansEntry = incomingForm.get("plansFile");
  const accountsEntry = incomingForm.get("accountsFile");
  const subscriptionsEntry = incomingForm.get("subscriptionsFile");

  if (
    !isUploadedBlob(plansEntry) ||
    !isUploadedBlob(accountsEntry) ||
    !isUploadedBlob(subscriptionsEntry)
  ) {
    return NextResponse.json(
      {
        status: 400,
        title: "Eksik CSV dosyası.",
        detail:
          "plansFile, accountsFile ve subscriptionsFile alanlarının tümü yüklenmelidir.",
      },
      { status: 400, headers: NO_STORE_HEADERS }
    );
  }

  // Forward only the three expected CSV file fields; never forward client-supplied tenantId or extra fields.
  const outgoingForm = new FormData();
  outgoingForm.append(
    "plansFile",
    plansEntry,
    getUploadedFileName(plansEntry, "plans.csv")
  );
  outgoingForm.append(
    "accountsFile",
    accountsEntry,
    getUploadedFileName(accountsEntry, "accounts.csv")
  );
  outgoingForm.append(
    "subscriptionsFile",
    subscriptionsEntry,
    getUploadedFileName(subscriptionsEntry, "subscriptions.csv")
  );

  try {
    const report = await deps.forwardImport(
      session.accessToken,
      session.tenantId,
      outgoingForm,
      mode
    );
    return NextResponse.json(report, { status: 200, headers: NO_STORE_HEADERS });
  } catch (error) {
    if (deps.onError) {
      return deps.onError(error);
    }

    const { status, body } = toApiErrorResponse(error);
    return NextResponse.json(body, { status, headers: NO_STORE_HEADERS });
  }
}
