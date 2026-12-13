"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  AlertCircle,
  Building2,
  CheckCircle2,
  ChevronLeft,
  ChevronRight,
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
import { StatusBadge } from "@/components/shared/status-badge";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import { pagedAccountsResponseSchema } from "@/lib/validation/account-schemas";
import type { AccountDto } from "@/types/account";

const DEFAULT_PAGE_SIZE = 20;

interface AppliedAccountsQuery {
  page: number;
  segment: string;
  acquisitionChannel: string;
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
    return "Hesap listesini görüntüleme yetkiniz bulunmuyor.";
  }

  if (status === 429) {
    return "Çok fazla istek gönderildi. Lütfen biraz sonra tekrar deneyin.";
  }

  return "Uygulama servisine şu anda ulaşılamıyor. Lütfen daha sonra tekrar deneyin.";
}

function buildAccountsQueryUrl(query: AppliedAccountsQuery): string {
  const params = new URLSearchParams({
    page: String(query.page),
    pageSize: String(DEFAULT_PAGE_SIZE),
  });

  if (query.segment) {
    params.set("segment", query.segment);
  }

  if (query.acquisitionChannel) {
    params.set("acquisitionChannel", query.acquisitionChannel);
  }

  return `/api/accounts?${params.toString()}`;
}

export interface AccountListProps {
  deleted?: boolean;
}

export function AccountList({ deleted = false }: AccountListProps) {
  const router = useRouter();
  const { canWrite } = useTenantPermissions();

  const [segmentInput, setSegmentInput] = React.useState("");
  const [channelInput, setChannelInput] = React.useState("");
  const [appliedQuery, setAppliedQuery] = React.useState<AppliedAccountsQuery>({
    page: 1,
    segment: "",
    acquisitionChannel: "",
    requestKey: 0,
  });

  const [items, setItems] = React.useState<AccountDto[]>([]);
  const [page, setPage] = React.useState(1);
  const [pageSize, setPageSize] = React.useState(DEFAULT_PAGE_SIZE);
  const [totalCount, setTotalCount] = React.useState(0);
  const [status, setStatus] = React.useState<"loading" | "ready" | "error">(
    "loading"
  );
  const [errorMessage, setErrorMessage] = React.useState<string | null>(null);

  React.useEffect(() => {
    const controller = new AbortController();
    const url = buildAccountsQueryUrl(appliedQuery);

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
          setErrorMessage("Sunucudan beklenen hesap listesi yanıtı alınamadı.");
          setStatus("error");
          return;
        }

        let payload: unknown;
        try {
          payload = await response.json();
        } catch {
          if (!controller.signal.aborted) {
            setErrorMessage("Hesap listesi yanıtı okunamadı. Lütfen tekrar deneyin.");
            setStatus("error");
          }
          return;
        }

        if (controller.signal.aborted) {
          return;
        }

        const parsed = pagedAccountsResponseSchema.safeParse(payload);
        if (!parsed.success) {
          setErrorMessage(
            "Hesap listesi doğrulanamadı. Lütfen daha sonra tekrar deneyin."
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
    appliedQuery.segment || appliedQuery.acquisitionChannel
  );
  const hasFilterInputOrApplied = Boolean(
    segmentInput.trim() || channelInput.trim() || hasAppliedFilters
  );
  const totalPages = totalCount > 0 ? Math.ceil(totalCount / pageSize) : 0;
  const isPrevDisabled = isLoading || page <= 1 || totalPages === 0;
  const isNextDisabled = isLoading || totalPages === 0 || page >= totalPages;

  function handleFilterSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (isLoading) {
      return;
    }

    const nextSegment = segmentInput.trim();
    const nextChannel = channelInput.trim();

    setSegmentInput(nextSegment);
    setChannelInput(nextChannel);
    setStatus("loading");
    setErrorMessage(null);
    setAppliedQuery((prev) => ({
      page: 1,
      segment: nextSegment,
      acquisitionChannel: nextChannel,
      requestKey: prev.requestKey + 1,
    }));
  }

  function handleClearFilters() {
    if (isLoading) {
      return;
    }

    setSegmentInput("");
    setChannelInput("");
    setStatus("loading");
    setErrorMessage(null);
    setAppliedQuery((prev) => ({
      page: 1,
      segment: "",
      acquisitionChannel: "",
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
          <p className="leading-snug">Hesap başarıyla silindi.</p>
        </div>
      ) : null}

      <PageHeader
        title="Hesaplar"
        description="B2B müşteri hesaplarını, segmentlerini ve kazanım kanallarını görüntüleyip yönetin."
        badge={
          status === "ready" ? (
            <StatusBadge label={`${totalCount} hesap`} tone="neutral" />
          ) : null
        }
        actions={
          canWrite ? (
            <Link
              href="/accounts/new"
              className={cn(buttonVariants({ variant: "default", size: "sm" }))}
            >
              <Plus className="size-3.5" aria-hidden="true" />
              <span>Yeni Hesap</span>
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
                Hesap listesini segment ve kazanım kanalına göre daraltın.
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
            className="grid grid-cols-1 gap-4 md:grid-cols-12 md:items-end"
          >
            <div className="space-y-1.5 md:col-span-4">
              <label
                htmlFor="accounts-filter-segment"
                className="block text-sm font-medium text-foreground"
              >
                Segment
              </label>
              <Input
                id="accounts-filter-segment"
                name="segment"
                type="text"
                value={segmentInput}
                onChange={(event) => setSegmentInput(event.target.value)}
                placeholder="Örn. enterprise"
                disabled={isLoading}
                className="h-9 bg-background"
              />
            </div>

            <div className="space-y-1.5 md:col-span-4">
              <label
                htmlFor="accounts-filter-channel"
                className="block text-sm font-medium text-foreground"
              >
                Kazanım kanalı
              </label>
              <Input
                id="accounts-filter-channel"
                name="acquisitionChannel"
                type="text"
                value={channelInput}
                onChange={(event) => setChannelInput(event.target.value)}
                placeholder="Örn. outbound"
                disabled={isLoading}
                className="h-9 bg-background"
              />
            </div>

            <div className="flex flex-wrap items-center gap-2 md:col-span-4 md:justify-end">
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
                Hesap Listesi
              </CardTitle>
              <CardDescription>
                Aktif çalışma alanındaki kayıtlı B2B müşteri hesapları.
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
              aria-label="Hesaplar yükleniyor"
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
                {errorMessage ?? "Hesap listesi yüklenemedi."}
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
                <Building2 className="size-5" aria-hidden="true" />
              </div>
              <h2 className="mt-3 text-sm font-semibold text-foreground">
                {hasAppliedFilters
                  ? "Filtrelere uygun hesap bulunamadı"
                  : "Henüz kayıtlı hesap bulunmuyor"}
              </h2>
              <p className="mt-1 max-w-sm text-xs leading-relaxed text-muted-foreground">
                {hasAppliedFilters
                  ? "Seçtiğiniz segment veya kazanım kanalı ölçütleriyle eşleşen bir hesap kaydı yok. Filtreleri temizleyerek tüm hesapları görüntüleyebilirsiniz."
                  : "Aktif çalışma alanında henüz eklenmiş bir B2B müşteri hesabı bulunmuyor."}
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
                    Hesap Adı
                  </TableHead>
                  <TableHead className="text-xs font-semibold text-muted-foreground">
                    Harici Hesap ID
                  </TableHead>
                  <TableHead className="text-xs font-semibold text-muted-foreground">
                    Segment
                  </TableHead>
                  <TableHead className="text-xs font-semibold text-muted-foreground">
                    Kazanım Kanalı
                  </TableHead>
                  <TableHead className="text-xs font-semibold text-muted-foreground">
                    Bölge
                  </TableHead>
                  <TableHead className="pr-4 text-right text-xs font-semibold text-muted-foreground">
                    Hesap Oluşturulma Tarihi
                  </TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {items.map((account) => {
                  const displayName = account.accountName?.trim()
                    ? account.accountName
                    : account.externalAccountId;
                  const displayRegion = account.region?.trim()
                    ? account.region
                    : "—";

                  return (
                    <TableRow key={account.id}>
                      <TableCell className="max-w-[240px] truncate pl-4 text-sm font-medium text-foreground">
                        <Link
                          href={`/accounts/${account.id}`}
                          className="underline-offset-4 hover:underline focus-visible:rounded-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
                        >
                          {displayName}
                        </Link>
                      </TableCell>
                      <TableCell className="font-mono text-xs text-muted-foreground">
                        {account.externalAccountId}
                      </TableCell>
                      <TableCell>
                        <StatusBadge label={account.segment} tone="neutral" />
                      </TableCell>
                      <TableCell className="text-xs text-foreground">
                        {account.acquisitionChannel}
                      </TableCell>
                      <TableCell className="text-xs text-muted-foreground">
                        {displayRegion}
                      </TableCell>
                      <TableCell className="pr-4 text-right text-xs text-muted-foreground tabular-nums">
                        {formatIsoDateToDisplay(account.accountCreatedDate)}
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
