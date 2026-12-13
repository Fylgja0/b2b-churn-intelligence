"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  AlertCircle,
  CheckCircle2,
  ChevronLeft,
  ChevronRight,
  CreditCard,
  Filter,
  Plus,
  RefreshCw,
  RotateCcw,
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
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { PageHeader } from "@/components/shared/page-header";
import { StatusBadge, type StatusTone } from "@/components/shared/status-badge";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import { accountIdSchema } from "@/lib/validation/account-schemas";
import {
  pagedSubscriptionsResponseSchema,
  SUBSCRIPTION_STATUSES,
  subscriptionStatusSchema,
} from "@/lib/validation/subscription-schemas";
import type { SubscriptionDto, SubscriptionStatus } from "@/types/subscription";

const DEFAULT_PAGE_SIZE = 20;

const SUBSCRIPTION_STATUS_META: Record<
  SubscriptionStatus,
  { label: string; tone: StatusTone }
> = {
  active: { label: "Aktif", tone: "success" },
  cancelled: { label: "İptal Edildi", tone: "danger" },
  paused: { label: "Duraklatıldı", tone: "warning" },
  trial: { label: "Deneme", tone: "info" },
};

const mrrNumberFormatter = new Intl.NumberFormat("tr-TR", {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
});

const integerFormatter = new Intl.NumberFormat("tr-TR");

interface AppliedSubscriptionsQuery {
  page: number;
  accountId: string;
  status: "" | SubscriptionStatus;
  requestKey: number;
}

function formatIsoDateToDisplay(isoDate: string): string {
  const parts = isoDate.split("-");
  if (parts.length !== 3) {
    return isoDate;
  }

  const [year, month, day] = parts;
  return `${day}.${month}.${year}`;
}

function isExactJsonContentType(response: Response): boolean {
  const rawContentType = response.headers.get("content-type") ?? "";
  const mediaType = rawContentType.split(";", 1)[0]?.trim().toLowerCase() ?? "";
  return mediaType === "application/json";
}

function mapListErrorStatus(status: number): string {
  if (status === 400) {
    return "Liste sorgu parametreleri geçersiz. Filtrelerinizi kontrol edip tekrar deneyin.";
  }

  if (status === 403) {
    return "Abonelik listesini görüntüleme yetkiniz bulunmuyor.";
  }

  if (status === 429) {
    return "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.";
  }

  return "Uygulama servisine şu anda ulaşılamıyor. Lütfen daha sonra tekrar deneyin.";
}

function buildSubscriptionsQueryUrl(query: AppliedSubscriptionsQuery): string {
  const params = new URLSearchParams({
    page: String(query.page),
    pageSize: String(DEFAULT_PAGE_SIZE),
  });

  if (query.accountId) {
    params.set("accountId", query.accountId);
  }

  if (query.status) {
    params.set("status", query.status);
  }

  return `/api/subscriptions?${params.toString()}`;
}

export interface SubscriptionListProps {
  deleted?: boolean;
}

export function SubscriptionList({ deleted = false }: SubscriptionListProps) {
  const router = useRouter();
  const { canWrite } = useTenantPermissions();

  const [accountIdInput, setAccountIdInput] = React.useState("");
  const [statusInput, setStatusInput] = React.useState<"" | SubscriptionStatus>(
    ""
  );
  const [accountIdFilterError, setAccountIdFilterError] = React.useState<
    string | null
  >(null);

  const [appliedQuery, setAppliedQuery] =
    React.useState<AppliedSubscriptionsQuery>({
      page: 1,
      accountId: "",
      status: "",
      requestKey: 0,
    });

  const [items, setItems] = React.useState<SubscriptionDto[]>([]);
  const [page, setPage] = React.useState(1);
  const [pageSize, setPageSize] = React.useState(DEFAULT_PAGE_SIZE);
  const [totalCount, setTotalCount] = React.useState(0);
  const [status, setStatus] = React.useState<"loading" | "ready" | "error">(
    "loading"
  );
  const [errorMessage, setErrorMessage] = React.useState<string | null>(null);

  React.useEffect(() => {
    const controller = new AbortController();
    const url = buildSubscriptionsQueryUrl(appliedQuery);

    fetch(url, {
      method: "GET",
      credentials: "same-origin",
      cache: "no-store",
      signal: controller.signal,
    })
      .then(async (response) => {
        if (controller.signal.aborted) {
          return;
        }

        if (response.status === 401) {
          router.replace("/login");
          router.refresh();
          return;
        }

        if (!response.ok) {
          setErrorMessage(mapListErrorStatus(response.status));
          setStatus("error");
          return;
        }

        if (response.status !== 200 || !isExactJsonContentType(response)) {
          setErrorMessage(
            "Sunucudan beklenen abonelik listesi yanıtı alınamadı."
          );
          setStatus("error");
          return;
        }

        let payload: unknown;
        try {
          payload = await response.json();
        } catch {
          if (!controller.signal.aborted) {
            setErrorMessage(
              "Abonelik listesi yanıtı okunamadı. Lütfen tekrar deneyin."
            );
            setStatus("error");
          }
          return;
        }

        if (controller.signal.aborted) {
          return;
        }

        const parsed = pagedSubscriptionsResponseSchema.safeParse(payload);
        if (!parsed.success) {
          setErrorMessage(
            "Abonelik listesi doğrulanamadı. Lütfen daha sonra tekrar deneyin."
          );
          setStatus("error");
          return;
        }

        setItems(parsed.data.items);
        setPage(parsed.data.page);
        setPageSize(parsed.data.pageSize);
        setTotalCount(parsed.data.totalCount);
        setErrorMessage(null);
        setStatus("ready");
      })
      .catch((error: unknown) => {
        if (
          controller.signal.aborted ||
          (error instanceof DOMException && error.name === "AbortError")
        ) {
          return;
        }

        setErrorMessage(
          "Sunucu ile bağlantı kurulamadı. İnternet bağlantınızı kontrol edip tekrar deneyin."
        );
        setStatus("error");
      });

    return () => controller.abort();
  }, [appliedQuery, router]);

  const isLoading = status === "loading";
  const hasAppliedFilters = Boolean(
    appliedQuery.accountId || appliedQuery.status
  );
  const hasFilterInputOrApplied = Boolean(
    accountIdInput.trim() || statusInput || hasAppliedFilters
  );
  const totalPages = totalCount > 0 ? Math.ceil(totalCount / pageSize) : 0;
  const isPrevDisabled = isLoading || page <= 1 || totalPages === 0;
  const isNextDisabled = isLoading || totalPages === 0 || page >= totalPages;

  function handleFilterSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (isLoading) {
      return;
    }

    const nextAccountId = accountIdInput.trim();
    if (nextAccountId.length > 0) {
      const parsedId = accountIdSchema.safeParse(nextAccountId);
      if (!parsedId.success) {
        setAccountIdFilterError(
          "Geçerli bir hesap kimliği (UUID) girin veya alanı boş bırakın."
        );
        return;
      }
    }

    const nextStatus =
      statusInput !== "" && subscriptionStatusSchema.safeParse(statusInput).success
        ? statusInput
        : "";

    setAccountIdFilterError(null);
    setAccountIdInput(nextAccountId);
    setStatus("loading");
    setErrorMessage(null);
    setAppliedQuery((prev) => ({
      page: 1,
      accountId: nextAccountId,
      status: nextStatus,
      requestKey: prev.requestKey + 1,
    }));
  }

  function handleClearFilters() {
    if (isLoading) {
      return;
    }

    setAccountIdInput("");
    setStatusInput("");
    setAccountIdFilterError(null);
    setStatus("loading");
    setErrorMessage(null);
    setAppliedQuery((prev) => ({
      page: 1,
      accountId: "",
      status: "",
      requestKey: prev.requestKey + 1,
    }));
  }

  function handlePageChange(nextPage: number) {
    if (
      isLoading ||
      nextPage < 1 ||
      (totalPages > 0 && nextPage > totalPages) ||
      nextPage === page
    ) {
      return;
    }

    setStatus("loading");
    setErrorMessage(null);
    setAppliedQuery((prev) => ({
      ...prev,
      page: nextPage,
      requestKey: prev.requestKey + 1,
    }));
  }

  function handleRetry() {
    if (isLoading) {
      return;
    }

    setStatus("loading");
    setErrorMessage(null);
    setAppliedQuery((prev) => ({
      ...prev,
      requestKey: prev.requestKey + 1,
    }));
  }

  return (
    <div className="space-y-6">
      {deleted ? (
        <div
          role="status"
          aria-live="polite"
          className="flex items-start gap-2.5 rounded-lg border border-emerald-200 bg-emerald-50 px-3.5 py-3 text-sm text-emerald-900"
        >
          <CheckCircle2
            className="mt-0.5 size-4 shrink-0 text-emerald-700"
            aria-hidden="true"
          />
          <p className="leading-snug">Abonelik başarıyla silindi.</p>
        </div>
      ) : null}

      <PageHeader
        title="Abonelikler"
        description="Aktif çalışma alanındaki B2B abonelik planlarını, durumlarını ve dönem bilgilerini görüntüleyin."
        badge={
          status === "ready" ? (
            <StatusBadge label={`${totalCount} abonelik`} tone="neutral" />
          ) : null
        }
        actions={
          canWrite ? (
            <Link
              href="/subscriptions/new"
              className={cn(buttonVariants({ variant: "default", size: "sm" }))}
            >
              <Plus className="size-3.5" aria-hidden="true" />
              <span>Yeni Abonelik</span>
            </Link>
          ) : undefined
        }
      />

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div>
              <CardTitle className="text-base font-semibold">
                Filtreler
              </CardTitle>
              <CardDescription>
                Abonelik listesini bağlı hesap kimliği ve abonelik durumuna göre
                filtreleyin.
              </CardDescription>
            </div>
            {hasAppliedFilters ? (
              <StatusBadge label="Filtre Aktif" tone="info" showDot />
            ) : null}
          </div>
        </CardHeader>

        <CardContent className="pt-4">
          <form
            onSubmit={handleFilterSubmit}
            noValidate
            className="grid grid-cols-1 gap-4 md:grid-cols-12 md:items-start"
          >
            <div className="space-y-1.5 md:col-span-5">
              <label
                htmlFor="subscriptions-filter-account-id"
                className="block text-sm font-medium text-foreground"
              >
                Bağlı Hesap ID (UUID)
              </label>
              <Input
                id="subscriptions-filter-account-id"
                name="accountId"
                type="text"
                value={accountIdInput}
                onChange={(event) => {
                  setAccountIdInput(event.target.value);
                  if (accountIdFilterError) {
                    setAccountIdFilterError(null);
                  }
                }}
                placeholder="Örn. 0195b7e0-0000-7000-8000-000000000001"
                disabled={isLoading}
                aria-invalid={Boolean(accountIdFilterError)}
                aria-describedby={
                  accountIdFilterError
                    ? "subscriptions-filter-account-id-error"
                    : undefined
                }
                className="h-9 bg-background font-mono text-xs"
              />
              {accountIdFilterError ? (
                <p
                  id="subscriptions-filter-account-id-error"
                  className="text-xs font-medium text-destructive"
                >
                  {accountIdFilterError}
                </p>
              ) : null}
            </div>

            <div className="space-y-1.5 md:col-span-3">
              <label
                htmlFor="subscriptions-filter-status"
                className="block text-sm font-medium text-foreground"
              >
                Durum
              </label>
              <select
                id="subscriptions-filter-status"
                name="status"
                value={statusInput}
                onChange={(event) => {
                  const raw = event.target.value;
                  if (raw === "") {
                    setStatusInput("");
                    return;
                  }
                  const parsed = subscriptionStatusSchema.safeParse(raw);
                  if (parsed.success) {
                    setStatusInput(parsed.data);
                  }
                }}
                disabled={isLoading}
                className="h-9 w-full min-w-0 rounded-lg border border-input bg-background px-2.5 py-1 text-sm text-foreground transition-colors outline-none focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 disabled:pointer-events-none disabled:cursor-not-allowed disabled:bg-input/50 disabled:opacity-50"
              >
                <option value="">Tüm Durumlar</option>
                {SUBSCRIPTION_STATUSES.map((statusOption) => (
                  <option key={statusOption} value={statusOption}>
                    {SUBSCRIPTION_STATUS_META[statusOption].label}
                  </option>
                ))}
              </select>
            </div>

            <div className="flex flex-wrap items-center gap-2 md:col-span-4 md:justify-end md:pt-6">
              <Button
                type="submit"
                size="default"
                disabled={isLoading}
                className="h-9 flex-1 md:flex-none"
              >
                <Filter className="size-3.5" aria-hidden="true" />
                <span>Filtrele</span>
              </Button>
              <Button
                type="button"
                variant="outline"
                size="default"
                disabled={isLoading || !hasFilterInputOrApplied}
                onClick={handleClearFilters}
                className="h-9 flex-1 md:flex-none"
              >
                <RotateCcw className="size-3.5" aria-hidden="true" />
                <span>Filtreleri Temizle</span>
              </Button>
            </div>
          </form>
        </CardContent>
      </Card>

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div>
              <CardTitle className="text-base font-semibold">
                Abonelik Listesi
              </CardTitle>
              <CardDescription>
                Aktif çalışma alanındaki kayıtlı abonelikler.
              </CardDescription>
            </div>
            {status === "ready" ? (
              <span className="text-xs text-muted-foreground tabular-nums">
                Toplam {totalCount} kayıt
              </span>
            ) : null}
          </div>
        </CardHeader>

        <CardContent className="px-0 pt-0">
          {status === "loading" ? (
            <div
              aria-busy="true"
              aria-label="Abonelikler yükleniyor"
              className="space-y-3 p-4"
            >
              <Skeleton className="h-10 w-full rounded-md" />
              <Skeleton className="h-11 w-full rounded-md" />
              <Skeleton className="h-11 w-full rounded-md" />
              <Skeleton className="h-11 w-full rounded-md" />
              <Skeleton className="h-11 w-full rounded-md" />
            </div>
          ) : status === "error" ? (
            <div className="flex flex-col items-center justify-center px-6 py-12 text-center">
              <div className="flex size-10 items-center justify-center rounded-lg bg-destructive/10 text-destructive">
                <AlertCircle className="size-5" aria-hidden="true" />
              </div>
              <p
                role="alert"
                className="mt-3 max-w-md text-sm font-medium text-foreground"
              >
                {errorMessage ?? "Abonelik listesi yüklenemedi."}
              </p>
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={handleRetry}
                className="mt-4"
              >
                <RefreshCw className="size-3.5" aria-hidden="true" />
                <span>Tekrar Dene</span>
              </Button>
            </div>
          ) : items.length === 0 ? (
            <div className="flex flex-col items-center justify-center px-6 py-12 text-center">
              <div className="flex size-11 items-center justify-center rounded-xl bg-muted text-muted-foreground ring-1 ring-border">
                <CreditCard className="size-5" aria-hidden="true" />
              </div>
              <h2 className="mt-3 text-sm font-semibold text-foreground">
                {hasAppliedFilters
                  ? "Filtrelere uygun abonelik bulunamadı"
                  : "Henüz kayıtlı abonelik bulunmuyor"}
              </h2>
              <p className="mt-1 max-w-sm text-xs leading-relaxed text-muted-foreground">
                {hasAppliedFilters
                  ? "Seçtiğiniz hesap kimliği veya durum ölçütleriyle eşleşen bir abonelik kaydı yok. Filtreleri temizleyerek tüm abonelikleri görüntüleyebilirsiniz."
                  : "Aktif çalışma alanında henüz eklenmiş bir abonelik kaydı bulunmuyor."}
              </p>
              {hasAppliedFilters ? (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={handleClearFilters}
                  className="mt-4"
                >
                  <RotateCcw className="size-3.5" aria-hidden="true" />
                  <span>Filtreleri Temizle</span>
                </Button>
              ) : null}
            </div>
          ) : (
            <Table>
              <TableHeader>
                <TableRow className="bg-muted/35 hover:bg-muted/35">
                  <TableHead className="pl-4 text-xs font-semibold text-muted-foreground">
                    Bağlı Hesap
                  </TableHead>
                  <TableHead className="text-xs font-semibold text-muted-foreground">
                    Harici Abonelik ID
                  </TableHead>
                  <TableHead className="text-xs font-semibold text-muted-foreground">
                    Plan
                  </TableHead>
                  <TableHead className="text-xs font-semibold text-muted-foreground">
                    Durum
                  </TableHead>
                  <TableHead className="text-right text-xs font-semibold text-muted-foreground">
                    MRR
                  </TableHead>
                  <TableHead className="text-right text-xs font-semibold text-muted-foreground">
                    Koltuk Sayısı
                  </TableHead>
                  <TableHead className="text-right text-xs font-semibold text-muted-foreground">
                    Başlangıç Tarihi
                  </TableHead>
                  <TableHead className="pr-4 text-right text-xs font-semibold text-muted-foreground">
                    Bitiş Tarihi
                  </TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {items.map((subscription) => {
                  const statusMeta =
                    SUBSCRIPTION_STATUS_META[subscription.status];

                  return (
                    <TableRow key={subscription.id}>
                      <TableCell className="max-w-[180px] truncate pl-4 font-mono text-xs text-foreground">
                        <Link
                          href={`/accounts/${subscription.accountId}`}
                          title={subscription.accountId}
                          className="underline-offset-4 hover:underline focus-visible:rounded-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
                        >
                          {subscription.accountId}
                        </Link>
                      </TableCell>
                      <TableCell className="font-mono text-xs text-foreground">
                        <Link
                          href={`/subscriptions/${subscription.id}`}
                          className="underline-offset-4 hover:underline focus-visible:rounded-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
                        >
                          {subscription.externalSubscriptionId}
                        </Link>
                      </TableCell>
                      <TableCell className="text-sm font-medium text-foreground">
                        {subscription.planName}
                      </TableCell>
                      <TableCell>
                        <StatusBadge
                          label={statusMeta.label}
                          tone={statusMeta.tone}
                          showDot
                        />
                      </TableCell>
                      <TableCell className="text-right text-xs font-medium tabular-nums text-foreground">
                        {mrrNumberFormatter.format(subscription.mrrAmount)}
                      </TableCell>
                      <TableCell className="text-right text-xs tabular-nums text-muted-foreground">
                        {subscription.seats !== null
                          ? integerFormatter.format(subscription.seats)
                          : "—"}
                      </TableCell>
                      <TableCell className="text-right text-xs tabular-nums text-muted-foreground">
                        {formatIsoDateToDisplay(
                          subscription.subscriptionStartDate
                        )}
                      </TableCell>
                      <TableCell className="pr-4 text-right text-xs tabular-nums text-muted-foreground">
                        {subscription.subscriptionEndDate
                          ? formatIsoDateToDisplay(
                              subscription.subscriptionEndDate
                            )
                          : "—"}
                      </TableCell>
                    </TableRow>
                  );
                })}
              </TableBody>
            </Table>
          )}

          <div className="flex flex-col gap-3 border-t border-border/60 px-4 py-3.5 sm:flex-row sm:items-center sm:justify-between">
            <p className="text-xs text-muted-foreground tabular-nums">
              {totalPages > 0
                ? `Sayfa ${page} / ${totalPages} • Toplam ${totalCount} kayıt`
                : `Sayfa 0 / 0 • Toplam ${totalCount} kayıt`}
            </p>
            <div className="flex items-center gap-2">
              <Button
                type="button"
                variant="outline"
                size="sm"
                disabled={isPrevDisabled}
                onClick={() => handlePageChange(page - 1)}
              >
                <ChevronLeft className="size-3.5" aria-hidden="true" />
                <span>Önceki</span>
              </Button>
              <Button
                type="button"
                variant="outline"
                size="sm"
                disabled={isNextDisabled}
                onClick={() => handlePageChange(page + 1)}
              >
                <span>Sonraki</span>
                <ChevronRight className="size-3.5" aria-hidden="true" />
              </Button>
            </div>
          </div>
        </CardContent>
      </Card>
    </div>
  );
}
