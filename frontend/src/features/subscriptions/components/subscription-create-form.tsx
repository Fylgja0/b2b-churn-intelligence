"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  AlertCircle,
  ArrowLeft,
  Building2,
  ChevronLeft,
  ChevronRight,
  Loader2,
  Plus,
  RefreshCw,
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
  createSubscriptionRequest,
  fetchAccountOptionsRequest,
  SUBSCRIPTION_STATUS_META,
  type SubscriptionFormFieldErrors,
} from "@/features/subscriptions/lib/subscription-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import { accountIdSchema } from "@/lib/validation/account-schemas";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import {
  createSubscriptionSchema,
  SUBSCRIPTION_STATUSES,
  subscriptionStatusSchema,
} from "@/lib/validation/subscription-schemas";
import type { AccountDto } from "@/types/account";
import type { SubscriptionStatus } from "@/types/subscription";

interface SelectedAccountOption {
  id: string;
  label: string;
}

function formatAccountOptionLabel(account: AccountDto): string {
  const trimmedName = account.accountName?.trim();
  if (!trimmedName) {
    return account.externalAccountId;
  }
  return `${trimmedName} (${account.externalAccountId})`;
}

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

export function SubscriptionCreateForm() {
  const router = useRouter();
  const { canWrite } = useTenantPermissions();
  const submitInFlightRef = React.useRef(false);

  const [accountPage, setAccountPage] = React.useState(1);
  const [accountReloadKey, setAccountReloadKey] = React.useState(0);
  const [accountOptions, setAccountOptions] = React.useState<AccountDto[]>([]);
  const [accountsTotalCount, setAccountsTotalCount] = React.useState(0);
  const [accountsPageSize, setAccountsPageSize] = React.useState(100);
  const [accountsStatus, setAccountsStatus] = React.useState<
    "loading" | "ready" | "error"
  >("loading");
  const [accountsError, setAccountsError] = React.useState<string | null>(null);

  const [selectedAccount, setSelectedAccount] =
    React.useState<SelectedAccountOption | null>(null);
  const [accountId, setAccountId] = React.useState("");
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
  const [isSubmitting, setIsSubmitting] = React.useState(false);

  React.useEffect(() => {
    if (!canWrite) {
      return;
    }

    const controller = new AbortController();

    fetchAccountOptionsRequest(accountPage, controller.signal)
      .then((result) => {
        if (controller.signal.aborted) {
          return;
        }

        if (result.status === "unauthorized") {
          router.replace("/login");
          router.refresh();
          return;
        }

        if (result.status === "error") {
          setAccountsError(result.message);
          setAccountsStatus("error");
          return;
        }

        setAccountOptions(result.data.items);
        setAccountsTotalCount(result.data.totalCount);
        setAccountsPageSize(result.data.pageSize);
        setAccountsError(null);
        setAccountsStatus("ready");
      })
      .catch((error: unknown) => {
        if (
          controller.signal.aborted ||
          (error instanceof DOMException && error.name === "AbortError")
        ) {
          return;
        }

        setAccountsError(
          "Hesap seçenekleri yüklenirken beklenmeyen bir hata oluştu."
        );
        setAccountsStatus("error");
      });

    return () => controller.abort();
  }, [accountPage, accountReloadKey, canWrite, router]);

  const accountsTotalPages =
    accountsTotalCount > 0
      ? Math.ceil(accountsTotalCount / accountsPageSize)
      : 0;
  const hasNoAccounts =
    accountsStatus === "ready" && accountsTotalCount === 0;
  const isAccountsLoading = accountsStatus === "loading";
  const isFormDisabled =
    isSubmitting || hasNoAccounts || accountsStatus === "error";

  const selectedAccountMissingOnPage =
    selectedAccount !== null &&
    !accountOptions.some((acc) => acc.id === selectedAccount.id);

  function handleAccountPageChange(nextPage: number) {
    if (
      !canWrite ||
      isAccountsLoading ||
      isSubmitting ||
      nextPage < 1 ||
      (accountsTotalPages > 0 && nextPage > accountsTotalPages) ||
      nextPage === accountPage
    ) {
      return;
    }

    setAccountsStatus("loading");
    setAccountsError(null);
    setAccountPage(nextPage);
  }

  function handleRetryAccounts() {
    if (!canWrite || isAccountsLoading || isSubmitting) {
      return;
    }

    setAccountsStatus("loading");
    setAccountsError(null);
    setAccountReloadKey((prev) => prev + 1);
  }

  async function handleSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (
      !canWrite ||
      submitInFlightRef.current ||
      hasNoAccounts ||
      accountsStatus === "error"
    ) {
      return;
    }

    setFormError(null);

    const parsedAccountId = accountIdSchema.safeParse(accountId);
    if (!parsedAccountId.success) {
      setFieldErrors((prev) => ({
        ...prev,
        accountId: "Lütfen geçerli bir hesap seçin.",
      }));
      setFormError("Lütfen işaretlenen alanları kontrol edin.");
      return;
    }

    const candidate = {
      accountId: parsedAccountId.data,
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

    const parsed = createSubscriptionSchema.safeParse(candidate);
    if (!parsed.success) {
      const formatted = formatZodFieldErrors(parsed.error);
      setFieldErrors({
        accountId: formatted.accountId?.[0],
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
      const result = await createSubscriptionRequest(parsed.data);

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
      router.replace(`/subscriptions/${result.subscription.id}?created=1`);
      router.refresh();
    } catch {
      setFormError(
        "Abonelik oluşturulurken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin."
      );
      submitInFlightRef.current = false;
      setIsSubmitting(false);
    }
  }

  if (!canWrite) {
    return (
      <ReadOnlyAccessNotice
        pageTitle="Yeni Abonelik"
        pageDescription="Aktif çalışma alanındaki bir müşteri hesabına yeni B2B abonelik ekleyin."
        backHref="/subscriptions"
        backLabel="Abonelik Listesine Dön"
      />
    );
  }

  return (
    <div className="space-y-6">
      <PageHeader
        title="Yeni Abonelik"
        description="Aktif çalışma alanındaki bir müşteri hesabına yeni B2B abonelik ekleyin."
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

      {hasNoAccounts ? (
        <Card className="shadow-2xs">
          <CardContent className="flex flex-col items-center justify-center px-6 py-12 text-center">
            <div className="flex size-11 items-center justify-center rounded-xl bg-muted text-muted-foreground ring-1 ring-border">
              <Building2 className="size-5" aria-hidden="true" />
            </div>
            <h2 className="mt-3 text-base font-semibold text-foreground">
              Abonelik oluşturmak için önce bir hesap eklemelisiniz
            </h2>
            <p className="mt-1 max-w-md text-sm text-muted-foreground">
              Aktif çalışma alanında henüz kayıtlı bir müşteri hesabı
              bulunmuyor. Önce hesaplar sayfasından bir hesap oluşturun.
            </p>
            <div className="mt-5 flex flex-wrap items-center justify-center gap-2">
              <Link
                href="/accounts"
                className={cn(buttonVariants({ variant: "default", size: "sm" }))}
              >
                <Building2 className="size-3.5" aria-hidden="true" />
                <span>Hesaplara Git</span>
              </Link>
              <Link
                href="/subscriptions"
                className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
              >
                Aboneliklere Dön
              </Link>
            </div>
          </CardContent>
        </Card>
      ) : (
        <Card className="shadow-2xs">
          <CardHeader className="border-b border-border/60">
            <CardTitle className="text-base font-semibold">
              Abonelik Bilgileri
            </CardTitle>
            <CardDescription>
              Önce bağlı müşteri hesabını seçin ve zorunlu abonelik alanlarını
              doldurun.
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

              <div className="space-y-2">
                <label
                  htmlFor="create-account-id"
                  className="block text-sm font-medium text-foreground"
                >
                  Bağlı Hesap <span className="text-destructive">*</span>
                </label>

                {accountsStatus === "error" ? (
                  <div className="flex flex-col gap-3 rounded-lg border border-destructive/30 bg-destructive/10 px-3.5 py-3 sm:flex-row sm:items-center sm:justify-between">
                    <div className="flex items-start gap-2 text-xs text-destructive">
                      <AlertCircle
                        className="mt-0.5 size-4 shrink-0"
                        aria-hidden="true"
                      />
                      <p role="alert" className="leading-snug">
                        {accountsError ?? "Hesap seçenekleri yüklenemedi."}
                      </p>
                    </div>
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      onClick={handleRetryAccounts}
                      className="shrink-0"
                    >
                      <RefreshCw className="size-3.5" aria-hidden="true" />
                      <span>Tekrar Dene</span>
                    </Button>
                  </div>
                ) : isAccountsLoading && accountOptions.length === 0 ? (
                  <Skeleton className="h-9 w-full rounded-lg" />
                ) : (
                  <div className="space-y-2">
                    <select
                      id="create-account-id"
                      name="accountId"
                      value={accountId}
                      onChange={(event) => {
                        const nextId = event.target.value;
                        setAccountId(nextId);
                        if (nextId === "") {
                          setSelectedAccount(null);
                        } else {
                          const found = accountOptions.find(
                            (acc) => acc.id === nextId
                          );
                          if (found) {
                            setSelectedAccount({
                              id: found.id,
                              label: formatAccountOptionLabel(found),
                            });
                          }
                        }
                        if (fieldErrors.accountId) {
                          setFieldErrors((prev) => ({
                            ...prev,
                            accountId: undefined,
                          }));
                        }
                      }}
                      disabled={isSubmitting || isAccountsLoading}
                      aria-invalid={Boolean(fieldErrors.accountId)}
                      aria-describedby={
                        fieldErrors.accountId
                          ? "create-account-id-error"
                          : undefined
                      }
                      className="h-9 w-full min-w-0 rounded-lg border border-input bg-background px-2.5 py-1 text-sm text-foreground transition-colors outline-none focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 disabled:pointer-events-none disabled:cursor-not-allowed disabled:bg-input/50 disabled:opacity-50 aria-invalid:border-destructive aria-invalid:ring-3 aria-invalid:ring-destructive/20"
                    >
                      <option value="">Hesap seçin...</option>
                      {selectedAccountMissingOnPage && selectedAccount ? (
                        <option value={selectedAccount.id}>
                          {selectedAccount.label} (Seçili)
                        </option>
                      ) : null}
                      {accountOptions.map((account) => (
                        <option key={account.id} value={account.id}>
                          {formatAccountOptionLabel(account)}
                        </option>
                      ))}
                    </select>

                    {accountsTotalPages > 1 ? (
                      <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border/70 bg-muted/30 px-3 py-2 text-xs text-muted-foreground">
                        <span className="tabular-nums">
                          Hesap listesi: Sayfa {accountPage} /{" "}
                          {accountsTotalPages} (Toplam {accountsTotalCount}{" "}
                          hesap)
                        </span>
                        <div className="flex items-center gap-1.5">
                          <Button
                            type="button"
                            variant="outline"
                            size="xs"
                            disabled={
                              isAccountsLoading ||
                              isSubmitting ||
                              accountPage <= 1
                            }
                            onClick={() =>
                              handleAccountPageChange(accountPage - 1)
                            }
                          >
                            <ChevronLeft
                              className="size-3"
                              aria-hidden="true"
                            />
                            <span>Önceki</span>
                          </Button>
                          <Button
                            type="button"
                            variant="outline"
                            size="xs"
                            disabled={
                              isAccountsLoading ||
                              isSubmitting ||
                              accountPage >= accountsTotalPages
                            }
                            onClick={() =>
                              handleAccountPageChange(accountPage + 1)
                            }
                          >
                            <span>Sonraki</span>
                            <ChevronRight
                              className="size-3"
                              aria-hidden="true"
                            />
                          </Button>
                        </div>
                      </div>
                    ) : null}
                  </div>
                )}

                {fieldErrors.accountId ? (
                  <p
                    id="create-account-id-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.accountId}
                  </p>
                ) : null}
              </div>

              <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
                <div className="space-y-1.5">
                  <label
                    htmlFor="create-external-subscription-id"
                    className="block text-sm font-medium text-foreground"
                  >
                    Harici Abonelik ID{" "}
                    <span className="text-destructive">*</span>
                  </label>
                  <Input
                    id="create-external-subscription-id"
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
                    placeholder="Örn. sub-2026-001"
                    disabled={isFormDisabled}
                    aria-invalid={Boolean(fieldErrors.externalSubscriptionId)}
                    aria-describedby={
                      fieldErrors.externalSubscriptionId
                        ? "create-external-subscription-id-error"
                        : undefined
                    }
                    className="h-9 bg-background font-mono text-sm"
                  />
                  {fieldErrors.externalSubscriptionId ? (
                    <p
                      id="create-external-subscription-id-error"
                      className="text-xs font-medium text-destructive"
                    >
                      {fieldErrors.externalSubscriptionId}
                    </p>
                  ) : null}
                </div>

                <div className="space-y-1.5">
                  <label
                    htmlFor="create-plan-name"
                    className="block text-sm font-medium text-foreground"
                  >
                    Plan Adı <span className="text-destructive">*</span>
                  </label>
                  <Input
                    id="create-plan-name"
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
                    placeholder="Örn. Enterprise Annual"
                    disabled={isFormDisabled}
                    aria-invalid={Boolean(fieldErrors.planName)}
                    aria-describedby={
                      fieldErrors.planName
                        ? "create-plan-name-error"
                        : undefined
                    }
                    className="h-9 bg-background"
                  />
                  {fieldErrors.planName ? (
                    <p
                      id="create-plan-name-error"
                      className="text-xs font-medium text-destructive"
                    >
                      {fieldErrors.planName}
                    </p>
                  ) : null}
                </div>

                <div className="space-y-1.5">
                  <label
                    htmlFor="create-status"
                    className="block text-sm font-medium text-foreground"
                  >
                    Durum <span className="text-destructive">*</span>
                  </label>
                  <select
                    id="create-status"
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
                    disabled={isFormDisabled}
                    aria-invalid={Boolean(fieldErrors.status)}
                    aria-describedby={
                      fieldErrors.status ? "create-status-error" : undefined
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
                      id="create-status-error"
                      className="text-xs font-medium text-destructive"
                    >
                      {fieldErrors.status}
                    </p>
                  ) : null}
                </div>

                <div className="space-y-1.5">
                  <label
                    htmlFor="create-mrr-amount"
                    className="block text-sm font-medium text-foreground"
                  >
                    MRR Tutarı <span className="text-destructive">*</span>
                  </label>
                  <Input
                    id="create-mrr-amount"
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
                    placeholder="Örn. 1499.90"
                    disabled={isFormDisabled}
                    aria-invalid={Boolean(fieldErrors.mrrAmount)}
                    aria-describedby={
                      fieldErrors.mrrAmount
                        ? "create-mrr-amount-helper create-mrr-amount-error"
                        : "create-mrr-amount-helper"
                    }
                    className="h-9 bg-background tabular-nums"
                  />
                  <p
                    id="create-mrr-amount-helper"
                    className="text-xs text-muted-foreground"
                  >
                    0 veya üzeri, en fazla 2 ondalık basamak.
                  </p>
                  {fieldErrors.mrrAmount ? (
                    <p
                      id="create-mrr-amount-error"
                      className="text-xs font-medium text-destructive"
                    >
                      {fieldErrors.mrrAmount}
                    </p>
                  ) : null}
                </div>

                <div className="space-y-1.5">
                  <label
                    htmlFor="create-seats"
                    className="block text-sm font-medium text-foreground"
                  >
                    Koltuk Sayısı
                  </label>
                  <Input
                    id="create-seats"
                    name="seats"
                    type="number"
                    step="1"
                    min="1"
                    inputMode="numeric"
                    value={seats}
                    onChange={(event) => {
                      setSeats(event.target.value);
                      if (fieldErrors.seats) {
                        setFieldErrors((prev) => ({
                          ...prev,
                          seats: undefined,
                        }));
                      }
                    }}
                    placeholder="Opsiyonel"
                    disabled={isFormDisabled}
                    aria-invalid={Boolean(fieldErrors.seats)}
                    aria-describedby={
                      fieldErrors.seats ? "create-seats-error" : undefined
                    }
                    className="h-9 bg-background tabular-nums"
                  />
                  {fieldErrors.seats ? (
                    <p
                      id="create-seats-error"
                      className="text-xs font-medium text-destructive"
                    >
                      {fieldErrors.seats}
                    </p>
                  ) : null}
                </div>

                <div className="space-y-1.5">
                  <label
                    htmlFor="create-subscription-start-date"
                    className="block text-sm font-medium text-foreground"
                  >
                    Başlangıç Tarihi <span className="text-destructive">*</span>
                  </label>
                  <Input
                    id="create-subscription-start-date"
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
                    disabled={isFormDisabled}
                    aria-invalid={Boolean(fieldErrors.subscriptionStartDate)}
                    aria-describedby={
                      fieldErrors.subscriptionStartDate
                        ? "create-subscription-start-date-error"
                        : undefined
                    }
                    className="h-9 bg-background tabular-nums"
                  />
                  {fieldErrors.subscriptionStartDate ? (
                    <p
                      id="create-subscription-start-date-error"
                      className="text-xs font-medium text-destructive"
                    >
                      {fieldErrors.subscriptionStartDate}
                    </p>
                  ) : null}
                </div>

                <div className="space-y-1.5">
                  <label
                    htmlFor="create-subscription-end-date"
                    className="block text-sm font-medium text-foreground"
                  >
                    Bitiş Tarihi
                  </label>
                  <Input
                    id="create-subscription-end-date"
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
                    disabled={isFormDisabled}
                    aria-invalid={Boolean(fieldErrors.subscriptionEndDate)}
                    aria-describedby={
                      fieldErrors.subscriptionEndDate
                        ? "create-subscription-end-date-error"
                        : undefined
                    }
                    className="h-9 bg-background tabular-nums"
                  />
                  {fieldErrors.subscriptionEndDate ? (
                    <p
                      id="create-subscription-end-date-error"
                      className="text-xs font-medium text-destructive"
                    >
                      {fieldErrors.subscriptionEndDate}
                    </p>
                  ) : null}
                </div>
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="create-subscription-metadata"
                  className="block text-sm font-medium text-foreground"
                >
                  Metadata (JSON)
                </label>
                <textarea
                  id="create-subscription-metadata"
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
                  disabled={isFormDisabled}
                  aria-invalid={Boolean(fieldErrors.metadata)}
                  aria-describedby={
                    fieldErrors.metadata
                      ? "create-subscription-metadata-helper create-subscription-metadata-error"
                      : "create-subscription-metadata-helper"
                  }
                  className="w-full min-w-0 rounded-lg border border-input bg-background px-3 py-2 font-mono text-xs leading-relaxed text-foreground transition-colors outline-none placeholder:text-muted-foreground focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 disabled:pointer-events-none disabled:cursor-not-allowed disabled:bg-input/50 disabled:opacity-50 aria-invalid:border-destructive aria-invalid:ring-3 aria-invalid:ring-destructive/20"
                />
                <p
                  id="create-subscription-metadata-helper"
                  className="text-xs text-muted-foreground"
                >
                  Opsiyonel. Değer giriyorsanız geçerli bir JSON metni
                  olmalıdır; boş bırakabilirsiniz.
                </p>
                {fieldErrors.metadata ? (
                  <p
                    id="create-subscription-metadata-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.metadata}
                  </p>
                ) : null}
              </div>

              <div className="flex flex-wrap items-center justify-end gap-2 border-t border-border/60 pt-4">
                <Link
                  href="/subscriptions"
                  className={cn(
                    buttonVariants({ variant: "outline", size: "default" }),
                    isSubmitting && "pointer-events-none opacity-50"
                  )}
                >
                  İptal
                </Link>
                <Button
                  type="submit"
                  size="default"
                  disabled={isFormDisabled || isAccountsLoading}
                >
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
                      <span>Aboneliği Oluştur</span>
                    </>
                  )}
                </Button>
              </div>
            </form>
          </CardContent>
        </Card>
      )}
    </div>
  );
}
