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
  deleteAccountRequest,
  fetchAccountDetailRequest,
  formatAccountMetadata,
  formatIsoDateToDisplay,
} from "@/features/accounts/lib/account-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import type { AccountDto } from "@/types/account";

export interface AccountDetailProps {
  accountId: string;
  created?: boolean;
  updated?: boolean;
}

type DetailState =
  | { status: "loading" }
  | { status: "ready"; account: AccountDto }
  | { status: "not-found"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export function AccountDetail({
  accountId,
  created = false,
  updated = false,
}: AccountDetailProps) {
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

        setState({ status: "ready", account: result.account });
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
            "Hesap bilgileri yüklenirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.",
        });
      });

    return () => controller.abort();
  }, [accountId, reloadKey, router]);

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
      const result = await deleteAccountRequest(accountId);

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
      router.replace("/accounts?deleted=1");
      router.refresh();
    } catch {
      setDeleteError(
        "Hesap silinirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin."
      );
      deleteInFlightRef.current = false;
      setIsDeleting(false);
    }
  }

  if (state.status === "loading") {
    return (
      <div
        aria-busy="true"
        aria-label="Hesap detayları yükleniyor"
        className="space-y-6"
      >
        <div className="space-y-2 border-b border-border/70 pb-5">
          <Skeleton className="h-8 w-64 rounded-md" />
          <Skeleton className="h-4 w-96 max-w-full rounded-md" />
        </div>
        <Card className="shadow-2xs">
          <CardHeader className="border-b border-border/60">
            <Skeleton className="h-5 w-40 rounded-md" />
            <Skeleton className="h-4 w-64 rounded-md" />
          </CardHeader>
          <CardContent className="grid grid-cols-1 gap-4 pt-4 sm:grid-cols-2">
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
          title="Hesap Detayı"
          description="Müşteri hesabı bilgilerini görüntüleyin."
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
              {state.message}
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

  if (state.status === "error") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Hesap Detayı"
          description="Müşteri hesabı bilgilerini görüntüleyin."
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
                href="/accounts"
                className={cn(buttonVariants({ variant: "ghost", size: "sm" }))}
              >
                Hesap Listesine Dön
              </Link>
            </div>
          </CardContent>
        </Card>
      </div>
    );
  }

  const { account } = state;
  const displayName = account.accountName?.trim()
    ? account.accountName
    : account.externalAccountId;
  const displayRegion = account.region?.trim() ? account.region : "—";
  const formattedMetadata = formatAccountMetadata(account.metadata);
  const successMessage = created
    ? "Yeni hesap başarıyla oluşturuldu."
    : updated
      ? "Hesap bilgileri başarıyla güncellendi."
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
        title={displayName}
        description="B2B müşteri hesabının temel profil, segment ve metadata bilgileri."
        badge={<StatusBadge label={account.segment} tone="info" />}
        actions={
          <>
            <Link
              href="/accounts"
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              <ArrowLeft className="size-3.5" aria-hidden="true" />
              <span>Hesaplara Dön</span>
            </Link>
            {canWrite ? (
              <>
                <Link
                  href={`/accounts/${account.id}/edit`}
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
                    <span>Hesabı Sil</span>
                  </AlertDialogTrigger>

                  <AlertDialogContent>
                    <AlertDialogHeader>
                      <AlertDialogTitle>
                        Hesabı silmek istediğinize emin misiniz?
                      </AlertDialogTitle>
                      <AlertDialogDescription>
                        <span className="font-medium text-foreground">
                          {displayName}
                        </span>{" "}
                        hesabını silmek üzeresiniz. Bu işlem geri alınamaz.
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
                            <span>Evet, Hesabı Sil</span>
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
            Hesap Bilgileri
          </CardTitle>
          <CardDescription>
            Aktif çalışma alanındaki kayıtlı hesap öznitelikleri.
          </CardDescription>
        </CardHeader>

        <CardContent className="pt-4">
          <dl className="grid grid-cols-1 gap-x-6 gap-y-5 sm:grid-cols-2 lg:grid-cols-3">
            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Hesap Adı
              </dt>
              <dd className="text-sm font-medium text-foreground">
                {displayName}
              </dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Harici Hesap ID
              </dt>
              <dd className="font-mono text-sm text-foreground">
                {account.externalAccountId}
              </dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Segment
              </dt>
              <dd>
                <StatusBadge label={account.segment} tone="neutral" />
              </dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Kazanım Kanalı
              </dt>
              <dd className="text-sm text-foreground">
                {account.acquisitionChannel}
              </dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Bölge
              </dt>
              <dd className="text-sm text-foreground">{displayRegion}</dd>
            </div>

            <div className="space-y-1">
              <dt className="text-xs font-medium text-muted-foreground">
                Hesap Oluşturulma Tarihi
              </dt>
              <dd className="text-sm tabular-nums text-foreground">
                {formatIsoDateToDisplay(account.accountCreatedDate)}
              </dd>
            </div>
          </dl>
        </CardContent>
      </Card>

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <CardTitle className="text-base font-semibold">Metadata</CardTitle>
          <CardDescription>
            Hesapla ilişkili ek JSON yapılandırma veya kaynak bilgileri.
          </CardDescription>
        </CardHeader>

        <CardContent className="pt-4">
          {formattedMetadata ? (
            <pre className="overflow-x-auto rounded-lg border border-border/80 bg-muted/40 p-4 font-mono text-xs leading-relaxed text-foreground">
              {formattedMetadata}
            </pre>
          ) : (
            <p className="text-sm text-muted-foreground">
              Bu hesap için tanımlı metadata bulunmuyor.
            </p>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
