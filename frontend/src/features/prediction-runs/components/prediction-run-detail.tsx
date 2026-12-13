"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  Activity,
  AlertCircle,
  ArrowLeft,
  BarChart3,
  FlaskConical,
  RefreshCw,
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
import { Skeleton } from "@/components/ui/skeleton";
import { PageHeader } from "@/components/shared/page-header";
import { StatusBadge } from "@/components/shared/status-badge";
import {
  fetchPredictionRunDetailRequest,
  formatDateTimeToDisplay,
  formatInteger,
  formatIsoDateToDisplay,
  formatPredictionRunType,
  getModelValidationStatusMeta,
  getPredictionRunStatusMeta,
  isAbortError,
  isHistoricalDemoPredictionRun,
  sanitizePredictionRunErrorMessage,
} from "@/features/prediction-runs/lib/prediction-run-api";
import { cn } from "@/lib/utils";
import type { PredictionRunDto } from "@/types/prediction-run";

export interface PredictionRunDetailProps {
  runId: string;
}

type DetailState =
  | { status: "loading" }
  | { status: "ready"; run: PredictionRunDto }
  | { status: "not-found"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export function PredictionRunDetail({ runId }: PredictionRunDetailProps) {
  const router = useRouter();
  const [reloadKey, setReloadKey] = React.useState(0);
  const [state, setState] = React.useState<DetailState>({ status: "loading" });

  React.useEffect(() => {
    const controller = new AbortController();

    fetchPredictionRunDetailRequest(runId, controller.signal)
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

        setState({ status: "ready", run: result.run });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }

        setState({
          status: "error",
          message:
            "Tahmin çalıştırması bilgileri yüklenirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.",
        });
      });

    return () => controller.abort();
  }, [runId, reloadKey, router]);

  function handleRetry() {
    if (state.status === "loading") {
      return;
    }

    setState({ status: "loading" });
    setReloadKey((prev) => prev + 1);
  }

  const backAction = (
    <Link
      href="/prediction-runs"
      className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
    >
      <ArrowLeft className="size-4" aria-hidden="true" />
      Tahmin Çalıştırmalarına Dön
    </Link>
  );

  if (state.status === "loading") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Tahmin Çalıştırması Detayı"
          description="Çalıştırma özeti, model sürümü ve zaman bilgileri yükleniyor."
          actions={backAction}
        />

        <div className="grid gap-6 lg:grid-cols-2">
          <Card>
            <CardHeader>
              <Skeleton className="h-5 w-40" />
              <Skeleton className="h-4 w-56" />
            </CardHeader>
            <CardContent className="space-y-4">
              {Array.from({ length: 5 }).map((_, index) => (
                <div key={index} className="space-y-2">
                  <Skeleton className="h-3.5 w-28" />
                  <Skeleton className="h-5 w-48" />
                </div>
              ))}
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <Skeleton className="h-5 w-44" />
              <Skeleton className="h-4 w-52" />
            </CardHeader>
            <CardContent className="space-y-4">
              {Array.from({ length: 6 }).map((_, index) => (
                <div key={index} className="space-y-2">
                  <Skeleton className="h-3.5 w-32" />
                  <Skeleton className="h-5 w-44" />
                </div>
              ))}
            </CardContent>
          </Card>
        </div>
      </div>
    );
  }

  if (state.status === "not-found") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Tahmin Çalıştırması Bulunamadı"
          description="İstenen tahmin çalıştırmasına erişilemedi."
          actions={backAction}
        />

        <Card>
          <CardContent className="flex flex-col items-center gap-4 py-12 text-center">
            <div className="flex size-12 items-center justify-center rounded-full bg-muted text-muted-foreground">
              <Activity className="size-6" aria-hidden="true" />
            </div>
            <div className="max-w-md space-y-1.5">
              <h2 className="text-base font-semibold text-foreground">
                Kayıt bulunamadı
              </h2>
              <p className="text-sm text-muted-foreground">{state.message}</p>
            </div>
            {backAction}
          </CardContent>
        </Card>
      </div>
    );
  }

  if (state.status === "forbidden") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Erişim Reddedildi"
          description="Bu tahmin çalıştırmasını görüntüleme yetkiniz bulunmuyor."
          actions={backAction}
        />

        <Card className="border-destructive/30">
          <CardContent className="flex flex-col items-center gap-4 py-12 text-center">
            <div className="flex size-12 items-center justify-center rounded-full bg-destructive/10 text-destructive">
              <ShieldAlert className="size-6" aria-hidden="true" />
            </div>
            <div className="max-w-md space-y-1.5">
              <h2 className="text-base font-semibold text-foreground">
                Yetkisiz işlem
              </h2>
              <p className="text-sm text-muted-foreground">{state.message}</p>
            </div>
            {backAction}
          </CardContent>
        </Card>
      </div>
    );
  }

  if (state.status === "error") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Tahmin Çalıştırması Detayı"
          description="Çalıştırma bilgileri yüklenemedi."
          actions={backAction}
        />

        <Card className="border-destructive/30">
          <CardContent className="flex flex-col items-center gap-4 py-12 text-center">
            <div className="flex size-12 items-center justify-center rounded-full bg-destructive/10 text-destructive">
              <AlertCircle className="size-6" aria-hidden="true" />
            </div>
            <div className="max-w-md space-y-1.5">
              <h2 className="text-base font-semibold text-foreground">
                Bilgiler alınamadı
              </h2>
              <p className="text-sm text-muted-foreground">{state.message}</p>
            </div>
            <div className="flex flex-wrap items-center justify-center gap-2">
              <Button variant="outline" size="sm" onClick={handleRetry}>
                <RefreshCw className="size-4" aria-hidden="true" />
                Tekrar Dene
              </Button>
              {backAction}
            </div>
          </CardContent>
        </Card>
      </div>
    );
  }

  const { run } = state;
  const statusMeta = getPredictionRunStatusMeta(run.status);
  const validationMeta = getModelValidationStatusMeta(
    run.modelVersion.validationStatus
  );
  const isDemo = isHistoricalDemoPredictionRun(run);
  const normalizedStatus = run.status.trim().toLowerCase();
  const isCompleted = normalizedStatus === "completed";
  const isFailed = normalizedStatus === "failed";
  const sanitizedError = sanitizePredictionRunErrorMessage(run.errorMessage);
  const displayError =
    sanitizedError ??
    (isFailed
      ? "Çalıştırma başarısız oldu. Ayrıntılar için sistem yöneticinize başvurun."
      : null);

  return (
    <div className="space-y-6">
      <PageHeader
        title="Tahmin Çalıştırması Detayı"
        description={`${formatPredictionRunType(run.runType)} • ${run.modelVersion.modelName} (${run.modelVersion.version})`}
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <StatusBadge
              label={statusMeta.label}
              tone={statusMeta.tone}
              showDot
            />
            {isDemo ? (
              <StatusBadge label="Prototip Demo" tone="warning" />
            ) : null}
            {isCompleted ? (
              <Link
                href={`/prediction-runs/${encodeURIComponent(run.id)}/results`}
                className={cn(buttonVariants({ variant: "default", size: "sm" }))}
              >
                <BarChart3 className="size-4" aria-hidden="true" />
                Tahmin Sonuçlarını Görüntüle
              </Link>
            ) : (
              <Button
                type="button"
                variant="outline"
                size="sm"
                disabled
                title="Sonuçlar yalnızca tamamlanmış çalıştırmalarda görüntülenebilir."
              >
                <BarChart3 className="size-4" aria-hidden="true" />
                Tahmin Sonuçlarını Görüntüle
              </Button>
            )}
            <Link
              href={`/interventions?runId=${encodeURIComponent(run.id)}`}
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              <ShieldAlert className="size-4" aria-hidden="true" />
              Müdahale Önerileri
            </Link>
            {backAction}
          </div>
        }
      />

      {isDemo ? (
        <div
          role="status"
          className="flex items-start gap-3 rounded-lg border border-amber-500/40 bg-amber-500/10 px-4 py-3 text-sm text-amber-950 dark:text-amber-100"
        >
          <FlaskConical
            className="mt-0.5 size-4 shrink-0 text-amber-700 dark:text-amber-300"
            aria-hidden="true"
          />
          <div className="space-y-1">
            <p className="font-medium">
              Tarihsel Prototip Demo Çalıştırması
            </p>
            <p className="text-xs leading-relaxed text-amber-900/90 dark:text-amber-100/90">
              Bu kayıt, üretim doğrulaması tamamlanmamış ve pasif durumdaki bir
              prototip model adayıyla geliştirme amaçlı çalıştırılmıştır. Üretim
              doğrulaması yapılmış modellerin sonuçlarıyla karıştırılmamalıdır.
            </p>
          </div>
        </div>
      ) : null}

      {displayError ? (
        <div
          role="alert"
          className="flex items-start gap-3 rounded-lg border border-destructive/30 bg-destructive/5 px-4 py-3 text-sm text-destructive"
        >
          <AlertCircle className="mt-0.5 size-4 shrink-0" aria-hidden="true" />
          <div className="space-y-1">
            <p className="font-medium">Çalıştırma Hata Özeti</p>
            <p className="text-xs leading-relaxed">{displayError}</p>
          </div>
        </div>
      ) : null}

      <div className="grid gap-6 lg:grid-cols-2">
        <Card>
          <CardHeader>
            <CardTitle>Çalıştırma Özeti</CardTitle>
            <CardDescription>
              Çalıştırma kimliği, türü, durumu ve skorlanan kayıt özeti.
            </CardDescription>
          </CardHeader>
          <CardContent>
            <dl className="grid gap-4 sm:grid-cols-2">
              <div className="space-y-1 sm:col-span-2">
                <dt className="text-xs font-medium text-muted-foreground">
                  Çalıştırma Kimliği
                </dt>
                <dd className="break-all font-mono text-xs text-foreground">
                  {run.id}
                </dd>
              </div>

              <div className="space-y-1">
                <dt className="text-xs font-medium text-muted-foreground">
                  Çalıştırma Türü
                </dt>
                <dd className="flex flex-wrap items-center gap-2 text-sm text-foreground">
                  <span>{formatPredictionRunType(run.runType)}</span>
                  {isDemo ? (
                    <StatusBadge label="Prototip" tone="warning" />
                  ) : null}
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
                <dt className="text-xs font-medium text-muted-foreground">
                  Gözlem Tarihi
                </dt>
                <dd className="text-sm tabular-nums text-foreground">
                  {formatIsoDateToDisplay(run.observationDate)}
                </dd>
              </div>

              <div className="space-y-1">
                <dt className="text-xs font-medium text-muted-foreground">
                  Değerlendirilen Kayıt Sayısı
                </dt>
                <dd className="text-sm font-medium tabular-nums text-foreground">
                  {formatInteger(run.totalScored)}
                </dd>
              </div>
            </dl>
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>Model ve Zaman Bilgileri</CardTitle>
            <CardDescription>
              Kullanılan model sürümü, doğrulama durumu ve işlem zamanları.
            </CardDescription>
          </CardHeader>
          <CardContent>
            <dl className="grid gap-4 sm:grid-cols-2">
              <div className="space-y-1 sm:col-span-2">
                <dt className="text-xs font-medium text-muted-foreground">
                  Model Adı
                </dt>
                <dd className="text-sm font-medium text-foreground">
                  {run.modelVersion.modelName}
                </dd>
              </div>

              <div className="space-y-1">
                <dt className="text-xs font-medium text-muted-foreground">
                  Model Sürümü
                </dt>
                <dd className="font-mono text-xs font-medium text-foreground">
                  {run.modelVersion.version}
                </dd>
              </div>

              <div className="space-y-1">
                <dt className="text-xs font-medium text-muted-foreground">
                  Doğrulama Durumu
                </dt>
                <dd>
                  <StatusBadge
                    label={validationMeta.label}
                    tone={validationMeta.tone}
                  />
                </dd>
              </div>

              <div className="space-y-1">
                <dt className="text-xs font-medium text-muted-foreground">
                  Model Durumu
                </dt>
                <dd>
                  <StatusBadge
                    label={
                      run.modelVersion.isActive ? "Aktif Model" : "Pasif Model"
                    }
                    tone={run.modelVersion.isActive ? "success" : "neutral"}
                  />
                </dd>
              </div>

              <div className="space-y-1">
                <dt className="text-xs font-medium text-muted-foreground">
                  Oluşturulma Tarihi
                </dt>
                <dd className="text-sm tabular-nums text-foreground">
                  {formatDateTimeToDisplay(run.createdAt)}
                </dd>
              </div>

              <div className="space-y-1">
                <dt className="text-xs font-medium text-muted-foreground">
                  Başlangıç Tarihi
                </dt>
                <dd className="text-sm tabular-nums text-foreground">
                  {run.startedAt ? formatDateTimeToDisplay(run.startedAt) : "—"}
                </dd>
              </div>

              <div className="space-y-1">
                <dt className="text-xs font-medium text-muted-foreground">
                  Tamamlanma Tarihi
                </dt>
                <dd className="text-sm tabular-nums text-foreground">
                  {run.completedAt
                    ? formatDateTimeToDisplay(run.completedAt)
                    : "—"}
                </dd>
              </div>
            </dl>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
