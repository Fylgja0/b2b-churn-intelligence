"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  AlertCircle,
  ArrowLeft,
  Building2,
  CheckCircle2,
  Loader2,
  RefreshCw,
  Save,
  ShieldAlert,
} from "lucide-react";
import { Button, buttonVariants } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import { PageHeader } from "@/components/shared/page-header";
import { ReadOnlyAccessNotice } from "@/components/shared/read-only-access-notice";
import {
  fetchAccountDetailRequest,
  updateAccountRequest,
  type AccountFormFieldErrors,
} from "@/features/accounts/lib/account-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import { updateAccountSchema } from "@/lib/validation/account-schemas";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";

export interface AccountEditFormProps {
  accountId: string;
}

type LoadState =
  | { status: "loading" }
  | { status: "ready" }
  | { status: "not-found"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export function AccountEditForm({ accountId }: AccountEditFormProps) {
  const router = useRouter();
  const { canWrite } = useTenantPermissions();
  const submitInFlightRef = React.useRef(false);

  const [reloadKey, setReloadKey] = React.useState(0);
  const [loadState, setLoadState] = React.useState<LoadState>({
    status: "loading",
  });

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
  const [saveSuccess, setSaveSuccess] = React.useState(false);
  const [isSubmitting, setIsSubmitting] = React.useState(false);

  React.useEffect(() => {
    if (!canWrite) {
      return;
    }

    const controller = new AbortController();

    fetchAccountDetailRequest(accountId, controller.signal)
      .then((result) => {
        if (controller.signal.aborted) {
          return;
        }

        if (result.status === "unauthorized") {
          router.replace("/login");
          router.refresh();
          return;
        }

        if (result.status === "not-found") {
          setLoadState({ status: "not-found", message: result.message });
          return;
        }

        if (result.status === "forbidden") {
          setLoadState({ status: "forbidden", message: result.message });
          return;
        }

        if (result.status === "error") {
          setLoadState({ status: "error", message: result.message });
          return;
        }

        const { account } = result;
        setExternalAccountId(account.externalAccountId);
        setAccountName(account.accountName ?? "");
        setSegment(account.segment);
        setAcquisitionChannel(account.acquisitionChannel);
        setRegion(account.region ?? "");
        setAccountCreatedDate(account.accountCreatedDate);
        setMetadata(account.metadata ?? "");
        setFieldErrors({});
        setFormError(null);
        setLoadState({ status: "ready" });
      })
      .catch((error: unknown) => {
        if (
          controller.signal.aborted ||
          (error instanceof DOMException && error.name === "AbortError")
        ) {
          return;
        }

        setLoadState({
          status: "error",
          message:
            "Hesap bilgileri yüklenirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.",
        });
      });

    return () => controller.abort();
  }, [accountId, canWrite, reloadKey, router]);

  function handleRetryLoad() {
    if (!canWrite || loadState.status === "loading") {
      return;
    }

    setLoadState({ status: "loading" });
    setReloadKey((prev) => prev + 1);
  }

  async function handleSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!canWrite || submitInFlightRef.current || loadState.status !== "ready") {
      return;
    }

    setFormError(null);
    setSaveSuccess(false);

    const candidate = {
      externalAccountId,
      accountName: accountName.trim() === "" ? null : accountName,
      segment,
      acquisitionChannel,
      region: region.trim() === "" ? null : region,
      accountCreatedDate,
      metadata: metadata.trim() === "" ? null : metadata,
    };

    const parsed = updateAccountSchema.safeParse(candidate);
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
      const result = await updateAccountRequest(accountId, parsed.data);

      if (result.status === "unauthorized") {
        submitInFlightRef.current = false;
        setIsSubmitting(false);
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status === "not-found") {
        setFormError(result.message);
        submitInFlightRef.current = false;
        setIsSubmitting(false);
        return;
      }

      if (result.status === "error") {
        setFormError(result.message);
        setFieldErrors(result.fieldErrors);
        submitInFlightRef.current = false;
        setIsSubmitting(false);
        return;
      }

      setSaveSuccess(true);
      submitInFlightRef.current = false;
      setIsSubmitting(false);
      router.replace(`/accounts/${result.account.id}?updated=1`);
      router.refresh();
    } catch {
      setFormError(
        "Hesap güncellenirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin."
      );
      submitInFlightRef.current = false;
      setIsSubmitting(false);
    }
  }

  if (!canWrite) {
    return (
      <ReadOnlyAccessNotice
        pageTitle="Hesap Düzenle"
        pageDescription="Müşteri hesabının temel profil, segment ve metadata bilgilerini güncelleyin."
        backHref="/accounts"
        backLabel="Hesap Listesine Dön"
      />
    );
  }

  if (loadState.status === "loading") {
    return (
      <div
        aria-busy="true"
        aria-label="Hesap düzenleme formu yükleniyor"
        className="space-y-6"
      >
        <div className="space-y-2 border-b border-border/70 pb-5">
          <Skeleton className="h-8 w-56 rounded-md" />
          <Skeleton className="h-4 w-80 max-w-full rounded-md" />
        </div>
        <Card className="shadow-2xs">
          <CardHeader className="border-b border-border/60">
            <Skeleton className="h-5 w-44 rounded-md" />
            <Skeleton className="h-4 w-72 rounded-md" />
          </CardHeader>
          <CardContent className="space-y-4 pt-4">
            <Skeleton className="h-10 w-full rounded-md" />
            <Skeleton className="h-10 w-full rounded-md" />
            <Skeleton className="h-10 w-full rounded-md" />
            <Skeleton className="h-24 w-full rounded-md" />
          </CardContent>
        </Card>
      </div>
    );
  }

  if (loadState.status === "not-found" || loadState.status === "forbidden") {
    const isForbidden = loadState.status === "forbidden";

    return (
      <div className="space-y-6">
        <PageHeader
          title="Hesap Düzenle"
          description="Müşteri hesabı bilgilerini güncelleyin."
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
          <CardContent className="flex flex-col items-center justify-center px-6 py-12 text-center">
            <div className="flex size-11 items-center justify-center rounded-xl bg-muted text-muted-foreground ring-1 ring-border">
              {isForbidden ? (
                <ShieldAlert className="size-5" aria-hidden="true" />
              ) : (
                <Building2 className="size-5" aria-hidden="true" />
              )}
            </div>
            <h2 className="mt-3 text-base font-semibold text-foreground">
              {isForbidden ? "Erişim yetkiniz yok" : "Hesap bulunamadı"}
            </h2>
            <p
              role="alert"
              className="mt-1 max-w-md text-sm text-muted-foreground"
            >
              {loadState.message}
            </p>
            <Link
              href="/accounts"
              className={cn(
                buttonVariants({ variant: "default", size: "sm" }),
                "mt-5"
              )}
            >
              <ArrowLeft className="size-3.5" aria-hidden="true" />
              <span>Hesap Listesine Dön</span>
            </Link>
          </CardContent>
        </Card>
      </div>
    );
  }

  if (loadState.status === "error") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Hesap Düzenle"
          description="Müşteri hesabı bilgilerini güncelleyin."
          actions={
            <Link
              href={`/accounts/${accountId}`}
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              <ArrowLeft className="size-3.5" aria-hidden="true" />
              <span>Detaya Dön</span>
            </Link>
          }
        />

        <Card className="shadow-2xs">
          <CardContent className="flex flex-col items-center justify-center px-6 py-12 text-center">
            <div className="flex size-10 items-center justify-center rounded-lg bg-destructive/10 text-destructive">
              <AlertCircle className="size-5" aria-hidden="true" />
            </div>
            <p
              role="alert"
              className="mt-3 max-w-md text-sm font-medium text-foreground"
            >
              {loadState.message}
            </p>
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={handleRetryLoad}
              className="mt-5"
            >
              <RefreshCw className="size-3.5" aria-hidden="true" />
              <span>Tekrar Dene</span>
            </Button>
          </CardContent>
        </Card>
      </div>
    );
  }

  return (
    <div className="space-y-6">
      <PageHeader
        title="Hesap Düzenle"
        description="Müşteri hesabının profil, segment ve metadata bilgilerini güncelleyin."
        actions={
          <Link
            href={`/accounts/${accountId}`}
            className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
          >
            <ArrowLeft className="size-3.5" aria-hidden="true" />
            <span>Detaya Dön</span>
          </Link>
        }
      />

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <CardTitle className="text-base font-semibold">
            Hesap Bilgileri
          </CardTitle>
          <CardDescription>
            Zorunlu alanları doldurun. Metadata alanını boş bırakırsanız mevcut
            metadata temizlenir.
          </CardDescription>
        </CardHeader>

        <CardContent className="pt-4">
          <form onSubmit={handleSubmit} noValidate className="space-y-5">
            {saveSuccess ? (
              <div
                role="status"
                aria-live="polite"
                className="flex items-start gap-2.5 rounded-lg border border-emerald-200 bg-emerald-50 px-3.5 py-3 text-sm text-emerald-900"
              >
                <CheckCircle2
                  className="mt-0.5 size-4 shrink-0 text-emerald-700"
                  aria-hidden="true"
                />
                <p className="leading-snug">
                  Hesap bilgileri güncellendi. Detay sayfasına yönlendiriliyor...
                </p>
              </div>
            ) : null}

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
                  htmlFor="edit-external-account-id"
                  className="block text-sm font-medium text-foreground"
                >
                  Harici Hesap ID <span className="text-destructive">*</span>
                </label>
                <Input
                  id="edit-external-account-id"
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
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.externalAccountId)}
                  aria-describedby={
                    fieldErrors.externalAccountId
                      ? "edit-external-account-id-error"
                      : undefined
                  }
                  className="h-9 bg-background font-mono text-sm"
                />
                {fieldErrors.externalAccountId ? (
                  <p
                    id="edit-external-account-id-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.externalAccountId}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="edit-account-name"
                  className="block text-sm font-medium text-foreground"
                >
                  Hesap Adı
                </label>
                <Input
                  id="edit-account-name"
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
                      ? "edit-account-name-error"
                      : undefined
                  }
                  className="h-9 bg-background"
                />
                {fieldErrors.accountName ? (
                  <p
                    id="edit-account-name-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.accountName}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="edit-segment"
                  className="block text-sm font-medium text-foreground"
                >
                  Segment <span className="text-destructive">*</span>
                </label>
                <Input
                  id="edit-segment"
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
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.segment)}
                  aria-describedby={
                    fieldErrors.segment ? "edit-segment-error" : undefined
                  }
                  className="h-9 bg-background"
                />
                {fieldErrors.segment ? (
                  <p
                    id="edit-segment-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.segment}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="edit-acquisition-channel"
                  className="block text-sm font-medium text-foreground"
                >
                  Kazanım Kanalı <span className="text-destructive">*</span>
                </label>
                <Input
                  id="edit-acquisition-channel"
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
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.acquisitionChannel)}
                  aria-describedby={
                    fieldErrors.acquisitionChannel
                      ? "edit-acquisition-channel-error"
                      : undefined
                  }
                  className="h-9 bg-background"
                />
                {fieldErrors.acquisitionChannel ? (
                  <p
                    id="edit-acquisition-channel-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.acquisitionChannel}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="edit-region"
                  className="block text-sm font-medium text-foreground"
                >
                  Bölge
                </label>
                <Input
                  id="edit-region"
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
                  placeholder="Opsiyonel"
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.region)}
                  aria-describedby={
                    fieldErrors.region ? "edit-region-error" : undefined
                  }
                  className="h-9 bg-background"
                />
                {fieldErrors.region ? (
                  <p
                    id="edit-region-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.region}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="edit-account-created-date"
                  className="block text-sm font-medium text-foreground"
                >
                  Hesap Oluşturulma Tarihi{" "}
                  <span className="text-destructive">*</span>
                </label>
                <Input
                  id="edit-account-created-date"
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
                      ? "edit-account-created-date-error"
                      : undefined
                  }
                  className="h-9 bg-background tabular-nums"
                />
                {fieldErrors.accountCreatedDate ? (
                  <p
                    id="edit-account-created-date-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.accountCreatedDate}
                  </p>
                ) : null}
              </div>
            </div>

            <div className="space-y-1.5">
              <label
                htmlFor="edit-metadata"
                className="block text-sm font-medium text-foreground"
              >
                Metadata (JSON)
              </label>
              <textarea
                id="edit-metadata"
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
                    ? "edit-metadata-helper edit-metadata-error"
                    : "edit-metadata-helper"
                }
                className="w-full min-w-0 rounded-lg border border-input bg-background px-3 py-2 font-mono text-xs leading-relaxed text-foreground transition-colors outline-none placeholder:text-muted-foreground focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 disabled:pointer-events-none disabled:cursor-not-allowed disabled:bg-input/50 disabled:opacity-50 aria-invalid:border-destructive aria-invalid:ring-3 aria-invalid:ring-destructive/20"
              />
              <p
                id="edit-metadata-helper"
                className="text-xs text-muted-foreground"
              >
                Geçerli bir JSON metni girin veya temizlemek için boş bırakın.
              </p>
              {fieldErrors.metadata ? (
                <p
                  id="edit-metadata-error"
                  className="text-xs font-medium text-destructive"
                >
                  {fieldErrors.metadata}
                </p>
              ) : null}
            </div>

            <div className="flex flex-wrap items-center justify-end gap-2 border-t border-border/60 pt-4">
              <Link
                href={`/accounts/${accountId}`}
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
                    <span>Kaydediliyor...</span>
                  </>
                ) : (
                  <>
                    <Save className="size-4" aria-hidden="true" />
                    <span>Değişiklikleri Kaydet</span>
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
