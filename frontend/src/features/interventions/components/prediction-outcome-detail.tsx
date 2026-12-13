"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  Activity,
  AlertCircle,
  ArrowLeft,
  CheckCircle2,
  ClipboardCheck,
  Clock,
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
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import { PageHeader } from "@/components/shared/page-header";
import { ReadOnlyAccessNotice } from "@/components/shared/read-only-access-notice";
import { StatusBadge } from "@/components/shared/status-badge";
import {
  createPredictionOutcomeRequest,
  fetchChurnPredictionDetailRequest,
  fetchPredictionOutcomeRequest,
} from "@/features/interventions/lib/intervention-api";
import {
  fetchPredictionRunDetailRequest,
  formatDateTimeToDisplay,
  formatInteger,
  formatIsoDateToDisplay,
  formatMrrAmount,
  formatPredictionRunType,
  formatProbabilityPercent,
  isAbortError,
  isHistoricalDemoPredictionRun,
} from "@/features/prediction-runs/lib/prediction-run-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import {
  createPredictionOutcomeRequestSchema,
  MAX_OUTCOME_SOURCE_LENGTH,
} from "@/lib/validation/intervention-schemas";
import type { PredictionOutcomeDto } from "@/types/intervention";
import type {
  ChurnPredictionDto,
  PredictionRunDto,
} from "@/types/prediction-run";

export interface PredictionOutcomeDetailProps {
  runId: string;
  predictionId: string;
}

type PredictionState =
  | { status: "loading" }
  | { status: "ready"; prediction: ChurnPredictionDto }
  | { status: "forbidden"; message: string }
  | { status: "not-found"; message: string }
  | { status: "error"; message: string };

type OutcomeState =
  | { status: "loading" }
  | { status: "recorded"; outcome: PredictionOutcomeDto }
  | { status: "empty" }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export function PredictionOutcomeDetail({
  runId,
  predictionId,
}: PredictionOutcomeDetailProps) {
  const router = useRouter();
  const { canWrite } = useTenantPermissions();

  const [reloadKey, setReloadKey] = React.useState(0);
  const [predictionState, setPredictionState] = React.useState<PredictionState>(
    { status: "loading" }
  );
  const [runContext, setRunContext] = React.useState<PredictionRunDto | null>(
    null
  );
  const [outcomeState, setOutcomeState] = React.useState<OutcomeState>({
    status: "loading",
  });

  // Record outcome form state
  const [observedChurn, setObservedChurn] = React.useState<boolean>(true);
  const [outcomeDate, setOutcomeDate] = React.useState("");
  const [outcomeSource, setOutcomeSource] = React.useState("manual_review");
  const [isSubmitting, setIsSubmitting] = React.useState(false);
  const [formError, setFormError] = React.useState<string | null>(null);
  const [formSuccess, setFormSuccess] = React.useState<string | null>(null);

  React.useEffect(() => {
    const controller = new AbortController();

    fetchPredictionRunDetailRequest(runId, controller.signal)
      .then((result) => {
        if (!controller.signal.aborted && result.status === "ok") {
          setRunContext(result.run);
        }
      })
      .catch(() => {
        // Çalıştırma bağlamı isteğe bağlıdır.
      });

    return () => controller.abort();
  }, [runId]);

  React.useEffect(() => {
    const controller = new AbortController();

    fetchChurnPredictionDetailRequest(runId, predictionId, controller.signal)
      .then((result) => {
        if (controller.signal.aborted) {
          return;
        }

        if (result.status === "unauthorized") {
          router.replace("/login");
          router.refresh();
          return;
        }

        if (result.status === "forbidden") {
          setPredictionState({ status: "forbidden", message: result.message });
          return;
        }

        if (result.status === "not-found") {
          setPredictionState({ status: "not-found", message: result.message });
          return;
        }

        if (result.status === "error") {
          setPredictionState({ status: "error", message: result.message });
          return;
        }

        setPredictionState({ status: "ready", prediction: result.data });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }

        setPredictionState({
          status: "error",
          message: "Tahmin detayı yüklenirken beklenmeyen bir hata oluştu.",
        });
      });

    return () => controller.abort();
  }, [predictionId, reloadKey, router, runId]);

  React.useEffect(() => {
    const controller = new AbortController();

    fetchPredictionOutcomeRequest(runId, predictionId, controller.signal)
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
          setOutcomeState({ status: "empty" });
          return;
        }

        if (result.status === "forbidden") {
          setOutcomeState({ status: "forbidden", message: result.message });
          return;
        }

        if (result.status === "error") {
          setOutcomeState({ status: "error", message: result.message });
          return;
        }

        setOutcomeState({ status: "recorded", outcome: result.data });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }

        setOutcomeState({
          status: "error",
          message: "Tahmin sonucu yüklenirken beklenmeyen bir hata oluştu.",
        });
      });

    return () => controller.abort();
  }, [predictionId, reloadKey, router, runId]);

  const backToResults = (
    <Link
      href={`/prediction-runs/${encodeURIComponent(runId)}/results`}
      className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
    >
      <ArrowLeft className="size-4" aria-hidden="true" />
      Tahmin Sonuçlarına Dön
    </Link>
  );

  if (predictionState.status === "loading") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Tahmin ve Gerçekleşme Sonucu"
          description="Tahmin ayrıntıları yükleniyor."
          actions={backToResults}
        />
        <Card>
          <CardContent className="space-y-3 pt-6">
            <Skeleton className="h-5 w-48" />
            <Skeleton className="h-4 w-72" />
            <Skeleton className="h-24 w-full" />
          </CardContent>
        </Card>
      </div>
    );
  }

  if (predictionState.status === "not-found") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Tahmin Kaydı Bulunamadı"
          description="İstenen tahmin kaydına erişilemedi."
          actions={backToResults}
        />
        <Card>
          <CardContent className="flex flex-col items-center gap-3 py-12 text-center">
            <Activity className="size-8 text-muted-foreground" aria-hidden="true" />
            <p className="text-sm font-medium text-foreground">
              Kayıt bulunamadı
            </p>
            <p className="max-w-md text-xs text-muted-foreground">
              {predictionState.message}
            </p>
            {backToResults}
          </CardContent>
        </Card>
      </div>
    );
  }

  if (predictionState.status === "forbidden") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Erişim Reddedildi"
          description="Bu tahmin kaydını görüntüleme yetkiniz bulunmuyor."
          actions={backToResults}
        />
        <Card className="border-destructive/30">
          <CardContent className="flex flex-col items-center gap-3 py-12 text-center">
            <ShieldAlert className="size-8 text-destructive" aria-hidden="true" />
            <p className="text-sm font-medium text-foreground">Yetkisiz işlem</p>
            <p className="max-w-md text-xs text-muted-foreground">
              {predictionState.message}
            </p>
            {backToResults}
          </CardContent>
        </Card>
      </div>
    );
  }

  if (predictionState.status === "error") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Tahmin ve Gerçekleşme Sonucu"
          description="Tahmin bilgileri alınamadı."
          actions={backToResults}
        />
        <Card className="border-destructive/30">
          <CardContent className="flex flex-col items-center gap-3 py-12 text-center">
            <AlertCircle className="size-8 text-destructive" aria-hidden="true" />
            <p className="text-sm font-medium text-foreground">
              Bilgiler alınamadı
            </p>
            <p className="max-w-md text-xs text-muted-foreground">
              {predictionState.message}
            </p>
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => setReloadKey((k) => k + 1)}
            >
              <RefreshCw className="size-4" aria-hidden="true" />
              Tekrar Dene
            </Button>
          </CardContent>
        </Card>
      </div>
    );
  }

  const prediction = predictionState.prediction;
  const account = prediction.subscription.account;
  const accountLabel =
    account.accountName && account.accountName.trim() !== ""
      ? account.accountName
      : account.externalAccountId;

  const isDemoRun = runContext
    ? isHistoricalDemoPredictionRun(runContext)
    : false;
  const isOperationalRun = runContext
    ? !isDemoRun &&
      runContext.modelVersion.validationStatus.trim() === "validated"
    : true;
  const canRecordOutcome = canWrite && isOperationalRun;

  async function handleOutcomeSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!canRecordOutcome || isSubmitting) {
      return;
    }

    const parsed = createPredictionOutcomeRequestSchema.safeParse({
      observedChurn,
      outcomeDate: observedChurn ? outcomeDate : null,
      outcomeSource,
    });

    if (!parsed.success) {
      setFormError(
        parsed.error.issues[0]?.message ??
          "Lütfen sonuç bilgilerini kontrol edin."
      );
      return;
    }

    setIsSubmitting(true);
    setFormError(null);
    setFormSuccess(null);

    try {
      const result = await createPredictionOutcomeRequest(
        runId,
        predictionId,
        parsed.data
      );

      if (result.status === "unauthorized") {
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status !== "ok") {
        setFormError(result.message);
        return;
      }

      setOutcomeState({ status: "recorded", outcome: result.data });
      setFormSuccess("Tahmin gerçekleşme sonucu kaydedildi.");
    } finally {
      setIsSubmitting(false);
    }
  }

  return (
    <div className="space-y-6">
      <PageHeader
        title={`Tahmin #${formatInteger(prediction.rankPosition)}`}
        description={`${accountLabel} • ${prediction.subscription.planName} (${prediction.subscription.externalSubscriptionId})`}
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <Link
              href={`/interventions?runId=${encodeURIComponent(runId)}`}
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              Müdahale Önerileri
            </Link>
            {backToResults}
          </div>
        }
      />

      {!canWrite ? (
        <ReadOnlyAccessNotice
          variant="inline"
          message="Görüntüleyici rolüyle tahmin ve gerçekleşme sonuçlarını inceleyebilirsiniz; yeni sonuç kaydı yalnızca yetkili roller tarafından oluşturulabilir."
        />
      ) : null}

      {isDemoRun || !isOperationalRun ? (
        <div
          role="status"
          className="flex items-start gap-3 rounded-lg border border-amber-500/40 bg-amber-500/10 px-4 py-3 text-sm text-amber-950 dark:text-amber-100"
        >
          <FlaskConical
            className="mt-0.5 size-4 shrink-0 text-amber-700 dark:text-amber-300"
            aria-hidden="true"
          />
          <p className="text-xs leading-relaxed">
            Bu tahmin prototip demo veya üretim doğrulaması bulunmayan bir
            çalıştırmaya aittir. Backend politikası gereği bu çalıştırma için
            gerçekleşme sonucu kaydedilemez.
          </p>
        </div>
      ) : null}

      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <Card>
          <CardContent className="space-y-1 pt-5">
            <p className="text-xs font-medium text-muted-foreground">
              Hesap / Müşteri
            </p>
            <Link
              href={`/accounts/${account.id}`}
              className="block truncate text-sm font-semibold text-foreground underline-offset-4 hover:underline"
            >
              {accountLabel}
            </Link>
            <p className="text-xs text-muted-foreground">
              {account.segment}
              {account.region ? ` • ${account.region}` : ""}
            </p>
          </CardContent>
        </Card>

        <Card>
          <CardContent className="space-y-1 pt-5">
            <p className="text-xs font-medium text-muted-foreground">
              Abonelik & MRR
            </p>
            <Link
              href={`/subscriptions/${prediction.subscription.id}`}
              className="block truncate text-sm font-semibold text-foreground underline-offset-4 hover:underline"
            >
              {prediction.subscription.planName}
            </Link>
            <p className="text-xs tabular-nums text-muted-foreground">
              MRR: {formatMrrAmount(prediction.subscription.mrrAmount)}
            </p>
          </CardContent>
        </Card>

        <Card>
          <CardContent className="space-y-1 pt-5">
            <p className="text-xs font-medium text-muted-foreground">
              Kayıp Olasılığı & Sıra
            </p>
            <p className="text-sm font-semibold tabular-nums text-foreground">
              {formatProbabilityPercent(prediction.churnProbability)}
            </p>
            <p className="font-mono text-xs text-muted-foreground">
              Sıra #{formatInteger(prediction.rankPosition)}
            </p>
          </CardContent>
        </Card>

        <Card>
          <CardContent className="space-y-1 pt-5">
            <p className="text-xs font-medium text-muted-foreground">
              Skorlama Zamanı
            </p>
            <p className="inline-flex items-center gap-1.5 text-xs tabular-nums text-foreground">
              <Clock className="size-3.5 text-muted-foreground" aria-hidden="true" />
              {formatDateTimeToDisplay(prediction.scoredAt)}
            </p>
            {runContext ? (
              <p className="text-xs text-muted-foreground">
                {formatPredictionRunType(runContext.runType)} • Gözlem:{" "}
                {formatIsoDateToDisplay(runContext.observationDate)}
              </p>
            ) : null}
          </CardContent>
        </Card>
      </div>

      <Card>
        <CardHeader className="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
          <div className="space-y-1">
            <CardTitle>Gerçekleşme Sonucu (Prediction Outcome)</CardTitle>
            <CardDescription>
              Gözlem penceresi sonrasında müşteride kayıp gerçekleşip
              gerçekleşmediğini görüntüleyin veya kaydedin.
            </CardDescription>
          </div>
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={outcomeState.status === "loading"}
            onClick={() => setReloadKey((k) => k + 1)}
          >
            <RefreshCw className="size-4" aria-hidden="true" />
            Yenile
          </Button>
        </CardHeader>
        <CardContent>
          {outcomeState.status === "loading" ? (
            <div className="space-y-3">
              <Skeleton className="h-5 w-40" />
              <Skeleton className="h-16 w-full" />
            </div>
          ) : outcomeState.status === "forbidden" ? (
            <p className="text-xs text-destructive">{outcomeState.message}</p>
          ) : outcomeState.status === "error" ? (
            <div className="flex items-center justify-between rounded-lg border border-destructive/30 bg-destructive/5 px-4 py-3 text-xs text-destructive">
              <span>{outcomeState.message}</span>
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={() => setReloadKey((k) => k + 1)}
              >
                Tekrar Dene
              </Button>
            </div>
          ) : outcomeState.status === "recorded" ? (
            <div className="space-y-4">
              {formSuccess ? (
                <div
                  role="status"
                  className="flex items-center gap-2 rounded-lg border border-emerald-500/30 bg-emerald-500/10 px-3.5 py-2.5 text-xs font-medium text-emerald-950 dark:text-emerald-100"
                >
                  <CheckCircle2 className="size-4" aria-hidden="true" />
                  <span>{formSuccess}</span>
                </div>
              ) : null}

              <div className="grid gap-4 rounded-lg border border-border/70 bg-muted/20 p-4 sm:grid-cols-2 lg:grid-cols-4">
                <div className="space-y-1">
                  <p className="text-xs text-muted-foreground">
                    Gözlemlenen Kayıp
                  </p>
                  <StatusBadge
                    label={
                      outcomeState.outcome.observedChurn
                        ? "Kayıp Gerçekleşti"
                        : "Kayıp Gerçekleşmedi"
                    }
                    tone={
                      outcomeState.outcome.observedChurn ? "danger" : "success"
                    }
                    showDot
                  />
                </div>

                <div className="space-y-1">
                  <p className="text-xs text-muted-foreground">Sonuç Tarihi</p>
                  <p className="text-sm font-medium tabular-nums text-foreground">
                    {outcomeState.outcome.outcomeDate
                      ? formatIsoDateToDisplay(outcomeState.outcome.outcomeDate)
                      : "—"}
                  </p>
                </div>

                <div className="space-y-1">
                  <p className="text-xs text-muted-foreground">Sonuç Kaynağı</p>
                  <p className="font-mono text-xs font-medium text-foreground">
                    {outcomeState.outcome.outcomeSource}
                  </p>
                </div>

                <div className="space-y-1">
                  <p className="text-xs text-muted-foreground">Kayıt Zamanı</p>
                  <p className="text-xs tabular-nums text-foreground">
                    {formatDateTimeToDisplay(outcomeState.outcome.observedAt)}
                  </p>
                </div>
              </div>
            </div>
          ) : (
            <div className="space-y-5">
              <div className="flex items-start gap-3 rounded-lg border border-border/70 bg-muted/20 px-4 py-3 text-xs text-muted-foreground">
                <ClipboardCheck
                  className="mt-0.5 size-4 shrink-0 text-foreground"
                  aria-hidden="true"
                />
                <p>
                  Bu tahmin için henüz kaydedilmiş bir gerçekleşme sonucu
                  bulunmuyor.
                </p>
              </div>

              {canRecordOutcome ? (
                <form
                  onSubmit={handleOutcomeSubmit}
                  className="space-y-4 rounded-lg border border-border/70 p-4"
                >
                  <div className="grid grid-cols-1 gap-4 md:grid-cols-12 md:items-end">
                    <div className="space-y-1.5 md:col-span-4">
                      <label
                        htmlFor="outcome-observed-churn"
                        className="block text-xs font-medium text-foreground"
                      >
                        Gözlemlenen Kayıp Durumu
                      </label>
                      <select
                        id="outcome-observed-churn"
                        value={observedChurn ? "true" : "false"}
                        onChange={(event) => {
                          const next = event.target.value === "true";
                          setObservedChurn(next);
                          if (!next) {
                            setOutcomeDate("");
                          }
                          setFormError(null);
                        }}
                        disabled={isSubmitting}
                        className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-2xs"
                      >
                        <option value="true">Evet — Kayıp Gerçekleşti</option>
                        <option value="false">
                          Hayır — Kayıp Gerçekleşmedi
                        </option>
                      </select>
                    </div>

                    <div className="space-y-1.5 md:col-span-4">
                      <label
                        htmlFor="outcome-date"
                        className="block text-xs font-medium text-foreground"
                      >
                        Sonuç Tarihi{" "}
                        {observedChurn ? (
                          <span className="text-destructive">*</span>
                        ) : (
                          <span className="text-muted-foreground">
                            (Negatif sonuçta boş)
                          </span>
                        )}
                      </label>
                      <Input
                        id="outcome-date"
                        type="date"
                        value={outcomeDate}
                        onChange={(event) => {
                          setOutcomeDate(event.target.value);
                          setFormError(null);
                        }}
                        disabled={isSubmitting || !observedChurn}
                        className="h-9 tabular-nums"
                      />
                    </div>

                    <div className="space-y-1.5 md:col-span-4">
                      <label
                        htmlFor="outcome-source"
                        className="block text-xs font-medium text-foreground"
                      >
                        Sonuç Kaynağı <span className="text-destructive">*</span>
                      </label>
                      <Input
                        id="outcome-source"
                        type="text"
                        maxLength={MAX_OUTCOME_SOURCE_LENGTH}
                        value={outcomeSource}
                        onChange={(event) => {
                          setOutcomeSource(event.target.value);
                          setFormError(null);
                        }}
                        placeholder="Örn. crm_sync, manual_review"
                        disabled={isSubmitting}
                        className="h-9"
                      />
                    </div>
                  </div>

                  {formError ? (
                    <p
                      role="alert"
                      className="text-xs font-medium text-destructive"
                    >
                      {formError}
                    </p>
                  ) : null}

                  <Button type="submit" size="sm" disabled={isSubmitting}>
                    <ClipboardCheck className="size-3.5" aria-hidden="true" />
                    {isSubmitting ? "Kaydediliyor..." : "Sonucu Kaydet"}
                  </Button>
                </form>
              ) : null}
            </div>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
