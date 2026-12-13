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
  Pencil,
  RefreshCw,
  ShieldAlert,
  Trash2,
} from "lucide-react";
import {
  AlertDialog,
  AlertDialogClose,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from "@/components/ui/alert-dialog";
import { Button, buttonVariants } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { PageHeader } from "@/components/shared/page-header";
import { StatusBadge } from "@/components/shared/status-badge";
import {
  deleteSubscriptionRequest,
  fetchSubscriptionDetailRequest,
  formatIsoDateToDisplay,
  formatMrrAmount,
  formatSeatsCount,
  formatSubscriptionMetadata,
  SUBSCRIPTION_STATUS_META,
} from "@/features/subscriptions/lib/subscription-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import type { SubscriptionDto } from "@/types/subscription";

export interface SubscriptionDetailProps {
  subscriptionId: string;
  created?: boolean;
  updated?: boolean;
}

type DetailState =
  | { status: "loading" }
  | { status: "ready"; subscription: SubscriptionDto }
  | { status: "not-found"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export function SubscriptionDetail({
  subscriptionId,
  created = false,
  updated = false,
}: SubscriptionDetailProps) {
  const router = useRouter();
  const { canWrite } = useTenantPermissions();
  const deleteInFlightRef = React.useRef(false);

  const [reloadKey, setReloadKey] = React.useState(0);
  const [state, setState] = React.useState<DetailState>({ status: "loading" });
  const [deleteDialogOpen, setDeleteDialogOpen] = React.useState(false);
  const [isDeleting, setIsDeleting] = React.useState(false);
  const [deleteError, setDeleteError] = React.useState<string | null>(null);

  React.useEffect(() => {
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
          setState({ status: "not-found", message: result.message });
          return;
        }

        if (result.status === "forbidden") {
          setState({ status: "forbidden", message: result.message });
          return;
        }

        if (result.status === "error") {
          setState({ status: "error", message: result.message });
          return;
        }

        setState({ status: "ready", subscription: result.subscription });
      })
      .catch((error: unknown) => {
        if (
          controller.signal.aborted ||
          (error instanceof DOMException && error.name === "AbortError")
        ) {
          return;
        }

        setState({
          status: "error",
          message:
            "Abonelik bilgileri yüklenirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.",
        });
      });

    return () => controller.abort();
  }, [subscriptionId, reloadKey, router]);

  function handleRetry() {
    if (state.status === "loading") {
      return;
    }

    setState({ status: "loading" });
    setReloadKey((prev) => prev + 1);
  }

  async function handleConfirmDelete() {
    if (!canWrite || deleteInFlightRef.current) {
      return;
    }

    deleteInFlightRef.current = true;
    setIsDeleting(true);
    setDeleteError(null);

    try {
      const result = await deleteSubscriptionRequest(subscriptionId);

      if (result.status === "unauthorized") {
        deleteInFlightRef.current = false;
        setIsDeleting(false);
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status === "error") {
        setDeleteError(result.message);
        deleteInFlightRef.current = false;
        setIsDeleting(false);
        return;
      }

      deleteInFlightRef.current = false;
      setIsDeleting(false);
      setDeleteDialogOpen(false);
      router.replace("/subscriptions?deleted=1");
      router.refresh();
    } catch {
      setDeleteError(
        "Abonelik silinirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin."
      );
      deleteInFlightRef.current = false;
      setIsDeleting(false);
    }
  }

  if (state.status === "loading") {
    return (
      <div
        aria-busy="true"
        aria-label="Abonelik detayları yükleniyor"
        className="space-y-6"
      >
        <div className="space-y-2 border-b border-border/70 pb-5">
          <Skeleton className="h-8 w-64 rounded-md" />
          <Skeleton className="h-4 w-96 max-w-full rounded-md" />
        </div>
        <Card className="shadow-2xs">
          <CardHeader className="border-b border-border/60">
            <Skeleton className="h-5 w-44 rounded-md" />
            <Skeleton className="h-4 w-64 rounded-md" />
          </CardHeader>
          <CardContent className="grid grid-cols-1 gap-4 pt-4 sm:grid-cols-2 lg:grid-cols-3">
            <Skeleton className="h-14 w-full rounded-md" />
            <Skeleton className="h-14 w-full rounded-md" />
            <Skeleton className="h-14 w-full rounded-md" />
            <Skeleton className="h-14 w-full rounded-md" />
            <Skeleton className="h-14 w-full rounded-md" />
            <Skeleton className="h-14 w-full rounded-md" />
          </CardContent>
        </Card>
      </div>
    );
  }

  if (state.status === "not-found" || state.status === "forbidden") {
    const isForbidden = state.status === "forbidden";

    return (
      <div className="space-y-6">
        <PageHeader
          title="Abonelik Detayı"
          description="B2B abonelik kaydının detaylarını görüntüleyin."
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
              {state.message}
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

  if (state.status === "error") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Abonelik Detayı"
          description="B2B abonelik kaydının detaylarını görüntüleyin."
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
            <div className="flex size-10 items-center justify-center rounded-lg bg-destructive/10 text-destructive">
              <AlertCircle className="size-5" aria-hidden="true" />
            </div>
            <p
              role="alert"
              className="mt-3 max-w-md text-sm font-medium text-foreground"
            >
              {state.message}
            </p>
            <div className="mt-5 flex flex-wrap items-center justify-center gap-2">
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={handleRetry}
              >
                <RefreshCw className="size-3.5" aria-hidden="true" />
                <span>Tekrar Dene</span>
              </Button>
              <Link
                href="/subscriptions"
                className={cn(buttonVariants({ variant: "ghost", size: "sm" }))}
              >
                Abonelik Listesine Dön
              </Link>
            </div>
          </CardContent>
        </Card>
      </div>
    );
  }

  const { subscription } = state;
  const statusMeta = SUBSCRIPTION_STATUS_META[subscription.status];
  const formattedMetadata = formatSubscriptionMetadata(subscription.metadata);
  const successMessage = created
    ? "Yeni abonelik başarıyla oluşturuldu."
    : updated
      ? "Abonelik bilgileri güncellendi."
      : null;

  return (
    <div className="space-y-6">
      {successMessage ? (
        <div
          role="status"
          aria-live="polite"
          className="flex items-start gap-2.5 rounded-lg border border-emerald-200 bg-emerald-50 px-3.5 py-3 text-sm text-emerald-900"
        >
          <CheckCircle2
            className="mt-0.5 size-4 shrink-0 text-emerald-700"
            aria-hidden="true"
          />
          <p className="leading-snug">{successMessage}</p>
        </div>
      ) : null}

      <PageHeader
        title={subscription.planName}
        description="B2B abonelik planı, durum, MRR, dönem ve metadata bilgileri."
        badge={
          <StatusBadge
            label={statusMeta.label}
            tone={statusMeta.tone}
            showDot
          />
        }
        actions={
          <>
            <Link
              href="/subscriptions"
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              <ArrowLeft className="size-3.5" aria-hidden="true" />
              <span>Aboneliklere Dön</span>
            </Link>
            <Link
              href={`/accounts/${subscription.accountId}`}
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              <Building2 className="size-3.5" aria-hidden="true" />
              <span>Bağlı Hesaba Git</span>
            </Link>
            {canWrite ? (
              <>
                <Link
                  href={`/subscriptions/${subscription.id}/edit`}
                  className={cn(buttonVariants({ variant: "default", size: "sm" }))}
                >
                  <Pencil className="size-3.5" aria-hidden="true" />
                  <span>Düzenle</span>
                </Link>
                <AlertDialog
                  open={deleteDialogOpen}
                  onOpenChange={(open) => {
                    if (isDeleting) {
                      return;
                    }
                    setDeleteDialogOpen(open);
                    if (!open) {
                      setDeleteError(null);
                    }
                  }}
                >
                  <AlertDialogTrigger
                    render={
                      <Button type="button" variant="destructive" size="sm" />
                    }
                  >
                    <Trash2 className="size-3.5" aria-hidden="true" />
                    <span>Aboneliği Sil</span>
                  </AlertDialogTrigger>

                  <AlertDialogContent>
                    <AlertDialogHeader>
                      <AlertDialogTitle>
                        Aboneliği silmek istediğinize emin misiniz?
                      </AlertDialogTitle>
                      <AlertDialogDescription>
                        <span className="font-medium text-foreground">
                          {subscription.planName}
                        </span>{" "}
                        (
                        <span className="font-mono text-xs text-foreground">
                          {subscription.externalSubscriptionId}
                        </span>
                        ) aboneliğini silmek üzeresiniz. Bu işlem geri alınamaz.
                      </AlertDialogDescription>
                    </AlertDialogHeader>

                    {deleteError ? (
                      <div
                        role="alert"
                        aria-live="assertive"
                        className="flex items-start gap-2.5 rounded-lg border border-destructive/30 bg-destructive/10 px-3 py-2.5 text-xs text-destructive"
                      >
                        <AlertCircle
                          className="mt-0.5 size-4 shrink-0"
                          aria-hidden="true"
                        />
                        <p className="leading-snug">{deleteError}</p>
                      </div>
                    ) : null}

                    <AlertDialogFooter>
                      <AlertDialogClose
                        disabled={isDeleting}
                        render={
                          <Button type="button" variant="outline" size="default" />
                        }
                      >
                        İptal
                      </AlertDialogClose>
                      <Button
                        type="button"
                        variant="destructive"
                        size="default"
                        disabled={isDeleting}
                        onClick={() => {
                          void handleConfirmDelete();
                        }}
                      >
                        {isDeleting ? (
                          <>
                            <Loader2
                              className="size-4 animate-spin"
                              aria-hidden="true"
                            />
                            <span>Siliniyor...</span>
                          </>
                        ) : (
                          <>
                            <Trash2 className="size-4" aria-hidden="true" />
                            <span>Evet, Aboneliği Sil</span>
                          </>
                        )}
                      </Button>
                    </AlertDialogFooter>
                  </AlertDialogContent>
                </AlertDialog>
              </>
            ) : null}
          </>
        }
      />

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <CardTitle className="text-base font-semibold">
            Abonelik Bilgileri
          </CardTitle>
          <CardDescription>
            Aktif çalışma alanındaki kayıtlı abonelik öznitelikleri.
          </CardDescription>
        </CardHeader>

        <CardContent className="pt-4">
          <dl className="grid grid-cols-1 gap-x-6 gap-y-5 sm:grid-cols-2 lg:grid-cols-3">
            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Bağlı Hesap
              </dt>
              <dd className="truncate font-mono text-xs text-foreground">
                <Link
                  href={`/accounts/${subscription.accountId}`}
                  title={subscription.accountId}
                  className="underline-offset-4 hover:underline focus-visible:rounded-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
                >
                  {subscription.accountId}
                </Link>
              </dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Harici Abonelik ID
              </dt>
              <dd className="font-mono text-sm text-foreground">
                {subscription.externalSubscriptionId}
              </dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Plan Adı
              </dt>
              <dd className="text-sm font-medium text-foreground">
                {subscription.planName}
              </dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Durum
              </dt>
              <dd>
                <StatusBadge
                  label={statusMeta.label}
                  tone={statusMeta.tone}
                  showDot
                />
              </dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">MRR</dt>
              <dd className="text-sm font-medium tabular-nums text-foreground">
                {formatMrrAmount(subscription.mrrAmount)}
              </dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Koltuk Sayısı
              </dt>
              <dd className="text-sm tabular-nums text-foreground">
                {formatSeatsCount(subscription.seats)}
              </dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Başlangıç Tarihi
              </dt>
              <dd className="text-sm tabular-nums text-foreground">
                {formatIsoDateToDisplay(subscription.subscriptionStartDate)}
              </dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Bitiş Tarihi
              </dt>
              <dd className="text-sm tabular-nums text-foreground">
                {subscription.subscriptionEndDate
                  ? formatIsoDateToDisplay(subscription.subscriptionEndDate)
                  : "—"}
              </dd>
            </div>
          </dl>
        </CardContent>
      </Card>

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <CardTitle className="text-base font-semibold">Metadata</CardTitle>
          <CardDescription>
            Abonelikle ilişkili ek JSON yapılandırma veya kaynak bilgileri.
          </CardDescription>
        </CardHeader>

        <CardContent className="pt-4">
          {formattedMetadata ? (
            <pre className="overflow-x-auto rounded-lg border border-border/80 bg-muted/40 p-4 font-mono text-xs leading-relaxed text-foreground">
              {formattedMetadata}
            </pre>
          ) : (
            <p className="text-sm text-muted-foreground">
              Bu abonelik için tanımlı metadata bulunmuyor.
            </p>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
