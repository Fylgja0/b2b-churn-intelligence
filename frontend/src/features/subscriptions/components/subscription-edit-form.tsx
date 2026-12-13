"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  AlertCircle,
  ArrowLeft,
  Building2,
  CheckCircle2,
  CreditCard,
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
  fetchSubscriptionDetailRequest,
  SUBSCRIPTION_STATUS_META,
  updateSubscriptionRequest,
  type SubscriptionFormFieldErrors,
} from "@/features/subscriptions/lib/subscription-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import {
  SUBSCRIPTION_STATUSES,
  subscriptionStatusSchema,
  updateSubscriptionSchema,
} from "@/lib/validation/subscription-schemas";
import type { SubscriptionStatus } from "@/types/subscription";

export interface SubscriptionEditFormProps {
  subscriptionId: string;
}

type LoadState =
  | { status: "loading" }
  | { status: "ready" }
  | { status: "not-found"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

function parseDecimalInput(raw: string): number {
  const normalized = raw.trim().replace(",", ".");
  if (normalized === "") {
    return Number.NaN;
  }
  return Number(normalized);
}

function parseSeatsInput(raw: string): number | null {
  const trimmed = raw.trim();
  if (trimmed === "") {
    return null;
  }
  if (!/^-?\d+$/.test(trimmed)) {
    return Number.NaN;
  }
  return Number.parseInt(trimmed, 10);
}

export function SubscriptionEditForm({
  subscriptionId,
}: SubscriptionEditFormProps) {
  const router = useRouter();
  const { canWrite } = useTenantPermissions();
  const submitInFlightRef = React.useRef(false);

  const [reloadKey, setReloadKey] = React.useState(0);
  const [loadState, setLoadState] = React.useState<LoadState>({
    status: "loading",
  });

  const [readOnlyAccountId, setReadOnlyAccountId] = React.useState("");
  const [externalSubscriptionId, setExternalSubscriptionId] =
    React.useState("");
  const [planName, setPlanName] = React.useState("");
  const [status, setStatus] = React.useState<SubscriptionStatus>("active");
  const [mrrAmount, setMrrAmount] = React.useState("");
  const [seats, setSeats] = React.useState("");
  const [subscriptionStartDate, setSubscriptionStartDate] = React.useState("");
  const [subscriptionEndDate, setSubscriptionEndDate] = React.useState("");
  const [metadata, setMetadata] = React.useState("");

  const [fieldErrors, setFieldErrors] =
    React.useState<SubscriptionFormFieldErrors>({});
  const [formError, setFormError] = React.useState<string | null>(null);
  const [saveSuccess, setSaveSuccess] = React.useState(false);
  const [isSubmitting, setIsSubmitting] = React.useState(false);

  React.useEffect(() => {
    if (!canWrite) {
      return;
    }

    const controller = new AbortController();

    fetchSubscriptionDetailRequest(subscriptionId, controller.signal)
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

        const { subscription } = result;
        setReadOnlyAccountId(subscription.accountId);
        setExternalSubscriptionId(subscription.externalSubscriptionId);
        setPlanName(subscription.planName);
        setStatus(subscription.status);
        setMrrAmount(String(subscription.mrrAmount));
        setSeats(subscription.seats !== null ? String(subscription.seats) : "");
        setSubscriptionStartDate(subscription.subscriptionStartDate);
        setSubscriptionEndDate(subscription.subscriptionEndDate ?? "");
        setMetadata(subscription.metadata ?? "");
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
            "Abonelik bilgileri yüklenirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.",
        });
      });

    return () => controller.abort();
  }, [canWrite, reloadKey, router, subscriptionId]);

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
      externalSubscriptionId,
      planName,
      status,
      mrrAmount: parseDecimalInput(mrrAmount),
      seats: parseSeatsInput(seats),
      subscriptionStartDate,
      subscriptionEndDate:
        subscriptionEndDate.trim() === "" ? null : subscriptionEndDate,
      metadata: metadata.trim() === "" ? null : metadata,
    };

    const parsed = updateSubscriptionSchema.safeParse(candidate);
    if (!parsed.success) {
      const formatted = formatZodFieldErrors(parsed.error);
      setFieldErrors({
        externalSubscriptionId: formatted.externalSubscriptionId?.[0],
        planName: formatted.planName?.[0],
        status: formatted.status?.[0],
        mrrAmount: formatted.mrrAmount?.[0],
        seats: formatted.seats?.[0],
        subscriptionStartDate: formatted.subscriptionStartDate?.[0],
        subscriptionEndDate: formatted.subscriptionEndDate?.[0],
        metadata: formatted.metadata?.[0],
      });
      setFormError("Lütfen işaretlenen alanları kontrol edin.");
      return;
    }

    setFieldErrors({});
    submitInFlightRef.current = true;
    setIsSubmitting(true);

    try {
      const result = await updateSubscriptionRequest(
        subscriptionId,
        parsed.data
      );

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
      router.replace(`/subscriptions/${result.subscription.id}?updated=1`);
      router.refresh();
    } catch {
      setFormError(
        "Abonelik güncellenirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin."
      );
      submitInFlightRef.current = false;
      setIsSubmitting(false);
    }
  }

  if (!canWrite) {
    return (
      <ReadOnlyAccessNotice
        pageTitle="Abonelik Düzenle"
        pageDescription="Abonelik planı, durum, MRR, dönem ve metadata bilgilerini güncelleyin."
        backHref="/subscriptions"
        backLabel="Abonelik Listesine Dön"
      />
    );
  }

  if (loadState.status === "loading") {
    return (
      <div
        aria-busy="true"
        aria-label="Abonelik düzenleme formu yükleniyor"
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
          title="Abonelik Düzenle"
          description="Abonelik bilgilerini güncelleyin."
          actions={
            <Link
              href="/subscriptions"
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              <ArrowLeft className="size-3.5" aria-hidden="true" />
              <span>Aboneliklere Dön</span>
            </Link>
          }
        />

        <Card className="shadow-2xs">
          <CardContent className="flex flex-col items-center justify-center px-6 py-12 text-center">
            <div className="flex size-11 items-center justify-center rounded-xl bg-muted text-muted-foreground ring-1 ring-border">
              {isForbidden ? (
                <ShieldAlert className="size-5" aria-hidden="true" />
              ) : (
                <CreditCard className="size-5" aria-hidden="true" />
              )}
            </div>
            <h2 className="mt-3 text-base font-semibold text-foreground">
              {isForbidden ? "Erişim yetkiniz yok" : "Abonelik bulunamadı"}
            </h2>
            <p
              role="alert"
              className="mt-1 max-w-md text-sm text-muted-foreground"
            >
              {loadState.message}
            </p>
            <Link
              href="/subscriptions"
              className={cn(
                buttonVariants({ variant: "default", size: "sm" }),
                "mt-5"
              )}
            >
              <ArrowLeft className="size-3.5" aria-hidden="true" />
              <span>Abonelik Listesine Dön</span>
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
          title="Abonelik Düzenle"
          description="Abonelik bilgilerini güncelleyin."
          actions={
            <Link
              href={`/subscriptions/${subscriptionId}`}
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
        title="Abonelik Düzenle"
        description="Aboneliğin plan, durum, MRR, dönem ve metadata bilgilerini güncelleyin."
        actions={
          <Link
            href={`/subscriptions/${subscriptionId}`}
            className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
          >
            <ArrowLeft className="size-3.5" aria-hidden="true" />
            <span>Detaya Dön</span>
          </Link>
        }
      />

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <CardTitle className="text-base font-semibold">Bağlı Hesap</CardTitle>
          <CardDescription>
            Aboneliğin bağlı olduğu hesap kimliği düzenleme sırasında
            değiştirilemez.
          </CardDescription>
        </CardHeader>
        <CardContent className="flex flex-wrap items-center justify-between gap-3 pt-4">
          <div className="min-w-0 space-y-0.5">
            <p className="text-xs text-muted-foreground">Hesap Kimliği</p>
            <p className="truncate font-mono text-sm text-foreground">
              {readOnlyAccountId}
            </p>
          </div>
          <Link
            href={`/accounts/${readOnlyAccountId}`}
            className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
          >
            <Building2 className="size-3.5" aria-hidden="true" />
            <span>Hesap Detayına Git</span>
          </Link>
        </CardContent>
      </Card>

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <CardTitle className="text-base font-semibold">
            Abonelik Bilgileri
          </CardTitle>
          <CardDescription>
            Zorunlu alanları doldurun. Koltuk sayısı, bitiş tarihi ve metadata
            alanları boş bırakıldığında null olarak kaydedilir.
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
                  Abonelik bilgileri güncellendi. Detay sayfasına
                  yönlendiriliyor...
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
                  htmlFor="edit-external-subscription-id"
                  className="block text-sm font-medium text-foreground"
                >
                  Harici Abonelik ID{" "}
                  <span className="text-destructive">*</span>
                </label>
                <Input
                  id="edit-external-subscription-id"
                  name="externalSubscriptionId"
                  type="text"
                  value={externalSubscriptionId}
                  onChange={(event) => {
                    setExternalSubscriptionId(event.target.value);
                    if (fieldErrors.externalSubscriptionId) {
                      setFieldErrors((prev) => ({
                        ...prev,
                        externalSubscriptionId: undefined,
                      }));
                    }
                  }}
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.externalSubscriptionId)}
                  aria-describedby={
                    fieldErrors.externalSubscriptionId
                      ? "edit-external-subscription-id-error"
                      : undefined
                  }
                  className="h-9 bg-background font-mono text-sm"
                />
                {fieldErrors.externalSubscriptionId ? (
                  <p
                    id="edit-external-subscription-id-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.externalSubscriptionId}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="edit-plan-name"
                  className="block text-sm font-medium text-foreground"
                >
                  Plan Adı <span className="text-destructive">*</span>
                </label>
                <Input
                  id="edit-plan-name"
                  name="planName"
                  type="text"
                  value={planName}
                  onChange={(event) => {
                    setPlanName(event.target.value);
                    if (fieldErrors.planName) {
                      setFieldErrors((prev) => ({
                        ...prev,
                        planName: undefined,
                      }));
                    }
                  }}
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.planName)}
                  aria-describedby={
                    fieldErrors.planName ? "edit-plan-name-error" : undefined
                  }
                  className="h-9 bg-background"
                />
                {fieldErrors.planName ? (
                  <p
                    id="edit-plan-name-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.planName}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="edit-status"
                  className="block text-sm font-medium text-foreground"
                >
                  Durum <span className="text-destructive">*</span>
                </label>
                <select
                  id="edit-status"
                  name="status"
                  value={status}
                  onChange={(event) => {
                    const parsed = subscriptionStatusSchema.safeParse(
                      event.target.value
                    );
                    if (parsed.success) {
                      setStatus(parsed.data);
                      if (fieldErrors.status) {
                        setFieldErrors((prev) => ({
                          ...prev,
                          status: undefined,
                        }));
                      }
                    }
                  }}
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.status)}
                  aria-describedby={
                    fieldErrors.status ? "edit-status-error" : undefined
                  }
                  className="h-9 w-full min-w-0 rounded-lg border border-input bg-background px-2.5 py-1 text-sm text-foreground transition-colors outline-none focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 disabled:pointer-events-none disabled:cursor-not-allowed disabled:bg-input/50 disabled:opacity-50 aria-invalid:border-destructive aria-invalid:ring-3 aria-invalid:ring-destructive/20"
                >
                  {SUBSCRIPTION_STATUSES.map((option) => (
                    <option key={option} value={option}>
                      {SUBSCRIPTION_STATUS_META[option].label}
                    </option>
                  ))}
                </select>
                {fieldErrors.status ? (
                  <p
                    id="edit-status-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.status}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="edit-mrr-amount"
                  className="block text-sm font-medium text-foreground"
                >
                  MRR Tutarı <span className="text-destructive">*</span>
                </label>
                <Input
                  id="edit-mrr-amount"
                  name="mrrAmount"
                  type="number"
                  step="0.01"
                  min="0"
                  inputMode="decimal"
                  value={mrrAmount}
                  onChange={(event) => {
                    setMrrAmount(event.target.value);
                    if (fieldErrors.mrrAmount) {
                      setFieldErrors((prev) => ({
                        ...prev,
                        mrrAmount: undefined,
                      }));
                    }
                  }}
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.mrrAmount)}
                  aria-describedby={
                    fieldErrors.mrrAmount
                      ? "edit-mrr-amount-helper edit-mrr-amount-error"
                      : "edit-mrr-amount-helper"
                  }
                  className="h-9 bg-background tabular-nums"
                />
                <p
                  id="edit-mrr-amount-helper"
                  className="text-xs text-muted-foreground"
                >
                  0 veya üzeri, en fazla 2 ondalık basamak.
                </p>
                {fieldErrors.mrrAmount ? (
                  <p
                    id="edit-mrr-amount-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.mrrAmount}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="edit-seats"
                  className="block text-sm font-medium text-foreground"
                >
                  Koltuk Sayısı
                </label>
                <Input
                  id="edit-seats"
                  name="seats"
                  type="number"
                  step="1"
                  min="1"
                  inputMode="numeric"
                  value={seats}
                  onChange={(event) => {
                    setSeats(event.target.value);
                    if (fieldErrors.seats) {
                      setFieldErrors((prev) => ({ ...prev, seats: undefined }));
                    }
                  }}
                  placeholder="Opsiyonel"
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.seats)}
                  aria-describedby={
                    fieldErrors.seats ? "edit-seats-error" : undefined
                  }
                  className="h-9 bg-background tabular-nums"
                />
                {fieldErrors.seats ? (
                  <p
                    id="edit-seats-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.seats}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="edit-subscription-start-date"
                  className="block text-sm font-medium text-foreground"
                >
                  Başlangıç Tarihi <span className="text-destructive">*</span>
                </label>
                <Input
                  id="edit-subscription-start-date"
                  name="subscriptionStartDate"
                  type="date"
                  value={subscriptionStartDate}
                  onChange={(event) => {
                    setSubscriptionStartDate(event.target.value);
                    if (fieldErrors.subscriptionStartDate) {
                      setFieldErrors((prev) => ({
                        ...prev,
                        subscriptionStartDate: undefined,
                      }));
                    }
                  }}
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.subscriptionStartDate)}
                  aria-describedby={
                    fieldErrors.subscriptionStartDate
                      ? "edit-subscription-start-date-error"
                      : undefined
                  }
                  className="h-9 bg-background tabular-nums"
                />
                {fieldErrors.subscriptionStartDate ? (
                  <p
                    id="edit-subscription-start-date-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.subscriptionStartDate}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="edit-subscription-end-date"
                  className="block text-sm font-medium text-foreground"
                >
                  Bitiş Tarihi
                </label>
                <Input
                  id="edit-subscription-end-date"
                  name="subscriptionEndDate"
                  type="date"
                  value={subscriptionEndDate}
                  onChange={(event) => {
                    setSubscriptionEndDate(event.target.value);
                    if (fieldErrors.subscriptionEndDate) {
                      setFieldErrors((prev) => ({
                        ...prev,
                        subscriptionEndDate: undefined,
                      }));
                    }
                  }}
                  disabled={isSubmitting}
                  aria-invalid={Boolean(fieldErrors.subscriptionEndDate)}
                  aria-describedby={
                    fieldErrors.subscriptionEndDate
                      ? "edit-subscription-end-date-error"
                      : undefined
                  }
                  className="h-9 bg-background tabular-nums"
                />
                {fieldErrors.subscriptionEndDate ? (
                  <p
                    id="edit-subscription-end-date-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.subscriptionEndDate}
                  </p>
                ) : null}
              </div>
            </div>

            <div className="space-y-1.5">
              <label
                htmlFor="edit-subscription-metadata"
                className="block text-sm font-medium text-foreground"
              >
                Metadata (JSON)
              </label>
              <textarea
                id="edit-subscription-metadata"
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
                placeholder='{"billingCycle": "annual"}'
                disabled={isSubmitting}
                aria-invalid={Boolean(fieldErrors.metadata)}
                aria-describedby={
                  fieldErrors.metadata
                    ? "edit-subscription-metadata-helper edit-subscription-metadata-error"
                    : "edit-subscription-metadata-helper"
                }
                className="w-full min-w-0 rounded-lg border border-input bg-background px-3 py-2 font-mono text-xs leading-relaxed text-foreground transition-colors outline-none placeholder:text-muted-foreground focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 disabled:pointer-events-none disabled:cursor-not-allowed disabled:bg-input/50 disabled:opacity-50 aria-invalid:border-destructive aria-invalid:ring-3 aria-invalid:ring-destructive/20"
              />
              <p
                id="edit-subscription-metadata-helper"
                className="text-xs text-muted-foreground"
              >
                Geçerli bir JSON metni girin veya temizlemek için boş bırakın.
              </p>
              {fieldErrors.metadata ? (
                <p
                  id="edit-subscription-metadata-error"
                  className="text-xs font-medium text-destructive"
                >
                  {fieldErrors.metadata}
                </p>
              ) : null}
            </div>

            <div className="flex flex-wrap items-center justify-end gap-2 border-t border-border/60 pt-4">
              <Link
                href={`/subscriptions/${subscriptionId}`}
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
