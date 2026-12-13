"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { AlertCircle, ArrowLeft, Loader2, Plus } from "lucide-react";
import { Button, buttonVariants } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { PageHeader } from "@/components/shared/page-header";
import { ReadOnlyAccessNotice } from "@/components/shared/read-only-access-notice";
import {
  createAccountRequest,
  type AccountFormFieldErrors,
} from "@/features/accounts/lib/account-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import { createAccountSchema } from "@/lib/validation/account-schemas";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";

export function AccountCreateForm() {
  const router = useRouter();
  const { canWrite } = useTenantPermissions();
  const submitInFlightRef = React.useRef(false);

  const [externalAccountId, setExternalAccountId] = React.useState("");
  const [accountName, setAccountName] = React.useState("");
  const [segment, setSegment] = React.useState("");
  const [acquisitionChannel, setAcquisitionChannel] = React.useState("");
  const [region, setRegion] = React.useState("");
  const [accountCreatedDate, setAccountCreatedDate] = React.useState("");
  const [metadata, setMetadata] = React.useState("");

  const [fieldErrors, setFieldErrors] = React.useState<AccountFormFieldErrors>(
    {}
  );
  const [formError, setFormError] = React.useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = React.useState(false);

  async function handleSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!canWrite || submitInFlightRef.current) {
      return;
    }

    setFormError(null);

    const candidate = {
      externalAccountId,
      accountName: accountName.trim() === "" ? null : accountName,
      segment,
      acquisitionChannel,
      region: region.trim() === "" ? null : region,
      accountCreatedDate,
      metadata: metadata.trim() === "" ? null : metadata,
    };

    const parsed = createAccountSchema.safeParse(candidate);
    if (!parsed.success) {
      const formatted = formatZodFieldErrors(parsed.error);
      setFieldErrors({
        externalAccountId: formatted.externalAccountId?.[0],
        accountName: formatted.accountName?.[0],
        segment: formatted.segment?.[0],
        acquisitionChannel: formatted.acquisitionChannel?.[0],
        region: formatted.region?.[0],
        accountCreatedDate: formatted.accountCreatedDate?.[0],
        metadata: formatted.metadata?.[0],
      });
      setFormError("Lütfen işaretlenen alanları kontrol edin.");
      return;
    }

    setFieldErrors({});
    submitInFlightRef.current = true;
    setIsSubmitting(true);

    try {
      const result = await createAccountRequest(parsed.data);

      if (result.status === "unauthorized") {
        submitInFlightRef.current = false;
        setIsSubmitting(false);
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status === "error") {
        setFormError(result.message);
        setFieldErrors(result.fieldErrors);
        submitInFlightRef.current = false;
        setIsSubmitting(false);
        return;
      }

      submitInFlightRef.current = false;
      setIsSubmitting(false);
      router.replace(`/accounts/${result.account.id}?created=1`);
      router.refresh();
    } catch {
      setFormError(
        "Hesap oluşturulurken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin."
      );
      submitInFlightRef.current = false;
      setIsSubmitting(false);
    }
  }

  if (!canWrite) {
    return (
      <ReadOnlyAccessNotice
        pageTitle="Yeni Hesap"
        pageDescription="Aktif çalışma alanına yeni bir B2B müşteri hesabı ekleyin."
        backHref="/accounts"
        backLabel="Hesap Listesine Dön"
      />
    );
  }

  return (
    <div className="space-y-6">
      <PageHeader
        title="Yeni Hesap"
        description="Aktif çalışma alanına yeni bir B2B müşteri hesabı ekleyin."
        actions={
          <Link
            href="/accounts"
            className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
          >
            <ArrowLeft className="size-3.5" aria-hidden="true" />
            <span>Hesaplara Dön</span>
          </Link>
        }
      />

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <CardTitle className="text-base font-semibold">
            Hesap Bilgileri
          </CardTitle>
          <CardDescription>
            Zorunlu alanları doldurun. Metadata alanı opsiyoneldir ve geçerli
            bir JSON metni olmalıdır.
          </CardDescription>
        </CardHeader>

        <CardContent className="pt-4">
          <form onSubmit={handleSubmit} noValidate className="space-y-5">
            {formError ? (
              <div
                role="alert"
                aria-live="assertive"
                className="flex items-start gap-2.5 rounded-lg border border-destructive/30 bg-destructive/10 px-3.5 py-3 text-sm text-destructive"
              >
                <AlertCircle
                  className="mt-0.5 size-4 shrink-0"
                  aria-hidden="true"
                />
                <p className="leading-snug">{formError}</p>
              </div>
            ) : null}

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <label
                  htmlFor="create-external-account-id"
                  className="block text-sm font-medium text-foreground"
                >
                  Harici Hesap ID <span className="text-destructive">*</span>
                </label>
                <Input
                  id="create-external-account-id"
                  name="externalAccountId"
                  type="text"
                  value={externalAccountId}
                  onChange={(event) => {
                    setExternalAccountId(event.target.value);
                    if (fieldErrors.externalAccountId) {
                      setFieldErrors((prev) => ({
                        ...prev,
                        externalAccountId: undefined,
                      }));
                    }
                  }}
                  placeholder="Örn. acc-2026-001"
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.externalAccountId)}
                  aria-describedby={
                    fieldErrors.externalAccountId
                      ? "create-external-account-id-error"
                      : undefined
                  }
                  className="h-9 bg-background font-mono text-sm"
                />
                {fieldErrors.externalAccountId ? (
                  <p
                    id="create-external-account-id-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.externalAccountId}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="create-account-name"
                  className="block text-sm font-medium text-foreground"
                >
                  Hesap Adı
                </label>
                <Input
                  id="create-account-name"
                  name="accountName"
                  type="text"
                  value={accountName}
                  onChange={(event) => {
                    setAccountName(event.target.value);
                    if (fieldErrors.accountName) {
                      setFieldErrors((prev) => ({
                        ...prev,
                        accountName: undefined,
                      }));
                    }
                  }}
                  placeholder="Opsiyonel"
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.accountName)}
                  aria-describedby={
                    fieldErrors.accountName
                      ? "create-account-name-error"
                      : undefined
                  }
                  className="h-9 bg-background"
                />
                {fieldErrors.accountName ? (
                  <p
                    id="create-account-name-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.accountName}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="create-segment"
                  className="block text-sm font-medium text-foreground"
                >
                  Segment <span className="text-destructive">*</span>
                </label>
                <Input
                  id="create-segment"
                  name="segment"
                  type="text"
                  value={segment}
                  onChange={(event) => {
                    setSegment(event.target.value);
                    if (fieldErrors.segment) {
                      setFieldErrors((prev) => ({
                        ...prev,
                        segment: undefined,
                      }));
                    }
                  }}
                  placeholder="Örn. enterprise"
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.segment)}
                  aria-describedby={
                    fieldErrors.segment ? "create-segment-error" : undefined
                  }
                  className="h-9 bg-background"
                />
                {fieldErrors.segment ? (
                  <p
                    id="create-segment-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.segment}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="create-acquisition-channel"
                  className="block text-sm font-medium text-foreground"
                >
                  Kazanım Kanalı <span className="text-destructive">*</span>
                </label>
                <Input
                  id="create-acquisition-channel"
                  name="acquisitionChannel"
                  type="text"
                  value={acquisitionChannel}
                  onChange={(event) => {
                    setAcquisitionChannel(event.target.value);
                    if (fieldErrors.acquisitionChannel) {
                      setFieldErrors((prev) => ({
                        ...prev,
                        acquisitionChannel: undefined,
                      }));
                    }
                  }}
                  placeholder="Örn. outbound"
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.acquisitionChannel)}
                  aria-describedby={
                    fieldErrors.acquisitionChannel
                      ? "create-acquisition-channel-error"
                      : undefined
                  }
                  className="h-9 bg-background"
                />
                {fieldErrors.acquisitionChannel ? (
                  <p
                    id="create-acquisition-channel-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.acquisitionChannel}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="create-region"
                  className="block text-sm font-medium text-foreground"
                >
                  Bölge
                </label>
                <Input
                  id="create-region"
                  name="region"
                  type="text"
                  value={region}
                  onChange={(event) => {
                    setRegion(event.target.value);
                    if (fieldErrors.region) {
                      setFieldErrors((prev) => ({
                        ...prev,
                        region: undefined,
                      }));
                    }
                  }}
                  placeholder="Opsiyonel (Örn. EMEA)"
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.region)}
                  aria-describedby={
                    fieldErrors.region ? "create-region-error" : undefined
                  }
                  className="h-9 bg-background"
                />
                {fieldErrors.region ? (
                  <p
                    id="create-region-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.region}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="create-account-created-date"
                  className="block text-sm font-medium text-foreground"
                >
                  Hesap Oluşturulma Tarihi{" "}
                  <span className="text-destructive">*</span>
                </label>
                <Input
                  id="create-account-created-date"
                  name="accountCreatedDate"
                  type="date"
                  value={accountCreatedDate}
                  onChange={(event) => {
                    setAccountCreatedDate(event.target.value);
                    if (fieldErrors.accountCreatedDate) {
                      setFieldErrors((prev) => ({
                        ...prev,
                        accountCreatedDate: undefined,
                      }));
                    }
                  }}
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.accountCreatedDate)}
                  aria-describedby={
                    fieldErrors.accountCreatedDate
                      ? "create-account-created-date-error"
                      : undefined
                  }
                  className="h-9 bg-background tabular-nums"
                />
                {fieldErrors.accountCreatedDate ? (
                  <p
                    id="create-account-created-date-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.accountCreatedDate}
                  </p>
                ) : null}
              </div>
            </div>

            <div className="space-y-1.5">
              <label
                htmlFor="create-metadata"
                className="block text-sm font-medium text-foreground"
              >
                Metadata (JSON)
              </label>
              <textarea
                id="create-metadata"
                name="metadata"
                rows={5}
                value={metadata}
                onChange={(event) => {
                  setMetadata(event.target.value);
                  if (fieldErrors.metadata) {
                    setFieldErrors((prev) => ({
                      ...prev,
                      metadata: undefined,
                    }));
                  }
                }}
                placeholder='{"industry": "saas"}'
                disabled={isSubmitting}
                aria-invalid={Boolean(fieldErrors.metadata)}
                aria-describedby={
                  fieldErrors.metadata
                    ? "create-metadata-helper create-metadata-error"
                    : "create-metadata-helper"
                }
                className="w-full min-w-0 rounded-lg border border-input bg-background px-3 py-2 font-mono text-xs leading-relaxed text-foreground transition-colors outline-none placeholder:text-muted-foreground focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 disabled:pointer-events-none disabled:cursor-not-allowed disabled:bg-input/50 disabled:opacity-50 aria-invalid:border-destructive aria-invalid:ring-3 aria-invalid:ring-destructive/20"
              />
              <p
                id="create-metadata-helper"
                className="text-xs text-muted-foreground"
              >
                Opsiyonel. Değer giriyorsanız geçerli bir JSON metni olmalıdır;
                boş bırakabilirsiniz.
              </p>
              {fieldErrors.metadata ? (
                <p
                  id="create-metadata-error"
                  className="text-xs font-medium text-destructive"
                >
                  {fieldErrors.metadata}
                </p>
              ) : null}
            </div>

            <div className="flex flex-wrap items-center justify-end gap-2 border-t border-border/60 pt-4">
              <Link
                href="/accounts"
                className={cn(
                  buttonVariants({ variant: "outline", size: "default" }),
                  isSubmitting && "pointer-events-none opacity-50"
                )}
              >
                İptal
              </Link>
              <Button type="submit" size="default" disabled={isSubmitting}>
                {isSubmitting ? (
                  <>
                    <Loader2
                      className="size-4 animate-spin"
                      aria-hidden="true"
                    />
                    <span>Oluşturuluyor...</span>
                  </>
                ) : (
                  <>
                    <Plus className="size-4" aria-hidden="true" />
                    <span>Hesabı Oluştur</span>
                  </>
                )}
              </Button>
            </div>
          </form>
        </CardContent>
      </Card>
    </div>
  );
}
