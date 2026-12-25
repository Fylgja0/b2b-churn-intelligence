"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  Activity,
  AlertCircle,
  ArrowRight,
  ChevronLeft,
  ChevronRight,
  FlaskConical,
  RefreshCw,
  ShieldAlert,
  Sparkles,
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
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { PageHeader } from "@/components/shared/page-header";
import { ReadOnlyAccessNotice } from "@/components/shared/read-only-access-notice";
import { StatusBadge } from "@/components/shared/status-badge";
import { DemoRecommendationsPreview } from "@/features/interventions/components/demo-recommendations-preview";
import {
  fetchRecommendationsByRunRequest,
  generateTopKRecommendationsRequest,
  getRecommendationStatusMeta,
  isEligibleInterventionRun,
  RECOMMENDATION_STATUS_FILTER_OPTIONS,
  resolveInterventionRunsAndSelection,
  TOP_K_CAPACITY_OPTIONS,
} from "@/features/interventions/lib/intervention-api";
import {
  formatDateTimeToDisplay,
  formatInteger,
  formatIsoDateToDisplay,
  formatMrrAmount,
  formatPredictionRunType,
  formatProbabilityPercent,
  getPredictionRunStatusMeta,
  isAbortError,
  isHistoricalDemoPredictionRun,
} from "@/features/prediction-runs/lib/prediction-run-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import type {
  GenerateTopKRecommendationsResponseDto,
  InterventionRecommendationStatus,
  PagedInterventionRecommendationsResponse,
  TopKCapacityPct,
} from "@/types/intervention";
import type { PredictionRunDto } from "@/types/prediction-run";

export interface InterventionsWorkspaceProps {
  initialRunId?: string;
}

const DEFAULT_PAGE_SIZE = 20;

type RunsState =
  | { status: "loading" }
  | { status: "ready"; runs: PredictionRunDto[]; searchLimitReached: boolean }
  | { status: "error"; message: string };

type RecommendationsState =
  | { status: "idle" }
  | { status: "loading" }
  | { status: "ready"; data: PagedInterventionRecommendationsResponse }
  | { status: "not-found"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export function InterventionsWorkspace({
  initialRunId,
}: InterventionsWorkspaceProps) {
  const router = useRouter();
  const { canWrite, currentUserId } = useTenantPermissions();

  const [runsReloadKey, setRunsReloadKey] = React.useState(0);
  const [runsState, setRunsState] = React.useState<RunsState>({
    status: "loading",
  });
  const [selectedRunId, setSelectedRunId] = React.useState<string>("");
  const selectedRunIdRef = React.useRef<string>("");
  React.useEffect(() => {
    selectedRunIdRef.current = selectedRunId;
  }, [selectedRunId]);
  const [statusFilter, setStatusFilter] = React.useState<
    "" | InterventionRecommendationStatus
  >("");
  const [page, setPage] = React.useState(1);
  const [recReloadKey, setRecReloadKey] = React.useState(0);
  const [recState, setRecState] = React.useState<RecommendationsState>({
    status: "idle",
  });

  const [capacityPct, setCapacityPct] = React.useState<TopKCapacityPct>(10);
  const [isGenerating, setIsGenerating] = React.useState(false);
  const [generateError, setGenerateError] = React.useState<string | null>(null);
  const [generateSummary, setGenerateSummary] =
    React.useState<GenerateTopKRecommendationsResponseDto | null>(null);

  React.useEffect(() => {
    const controller = new AbortController();

    resolveInterventionRunsAndSelection({
      initialRunId,
      previousSelectedRunId: selectedRunIdRef.current || undefined,
      signal: controller.signal,
    })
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
          setRunsState({ status: "error", message: result.message });
          return;
        }

        setRunsState({
          status: "ready",
          runs: result.runs,
          searchLimitReached: result.searchLimitReached,
        });
        setSelectedRunId(result.selectedRunId);

        if (result.requestedRunError) {
          setRecState({
            status: result.requestedRunError.status,
            message: result.requestedRunError.message,
          });
        } else if (!result.selectedRunId) {
          setRecState({ status: "idle" });
        }
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }

        setRunsState({
          status: "error",
          message:
            "Tahmin çalıştırmaları yüklenirken beklenmeyen bir hata oluştu.",
        });
      });

    return () => controller.abort();
  }, [initialRunId, router, runsReloadKey]);

  React.useEffect(() => {
    if (!selectedRunId) {
      return;
    }

    const controller = new AbortController();

    fetchRecommendationsByRunRequest(
      selectedRunId,
      {
        page,
        pageSize: DEFAULT_PAGE_SIZE,
        status: statusFilter || undefined,
      },
      controller.signal
    )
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
          setRecState({ status: "forbidden", message: result.message });
          return;
        }

        if (result.status === "not-found") {
          setRecState({ status: "not-found", message: result.message });
          return;
        }

        if (result.status === "error") {
          setRecState({ status: "error", message: result.message });
          return;
        }

        setRecState({ status: "ready", data: result.data });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }

        setRecState({
          status: "error",
          message:
            "Müdahale önerileri yüklenirken beklenmeyen bir hata oluştu.",
        });
      });

    return () => controller.abort();
  }, [page, recReloadKey, router, selectedRunId, statusFilter]);

  const selectedRun =
    runsState.status === "ready"
      ? runsState.runs.find((run) => run.id === selectedRunId) ?? null
      : null;

  const isSelectedRunDemo = selectedRun
    ? isHistoricalDemoPredictionRun(selectedRun)
    : false;
  const isSelectedRunOperational = selectedRun
    ? !isSelectedRunDemo &&
      selectedRun.modelVersion.validationStatus.trim() === "validated"
    : false;
  const isSelectedRunCompleted = selectedRun
    ? selectedRun.status.trim().toLowerCase() === "completed"
    : false;

  async function handleGenerateTopK() {
    if (
      !selectedRunId ||
      isGenerating ||
      !canWrite ||
      !isSelectedRunCompleted ||
      !isSelectedRunOperational
    ) {
      return;
    }

    setIsGenerating(true);
    setGenerateError(null);
    setGenerateSummary(null);

    try {
      const result = await generateTopKRecommendationsRequest(
        selectedRunId,
        capacityPct
      );

      if (result.status === "unauthorized") {
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status !== "ok") {
        setGenerateError(result.message);
        return;
      }

      setGenerateSummary(result.data);
      setPage(1);
      setRecReloadKey((prev) => prev + 1);
    } finally {
      setIsGenerating(false);
    }
  }

  function handleRunSelectionChange(nextRunId: string) {
    setSelectedRunId(nextRunId);
    setPage(1);
    setRecState(nextRunId ? { status: "loading" } : { status: "idle" });
    setGenerateError(null);
    setGenerateSummary(null);
  }

  function handleStatusFilterChange(
    nextStatus: "" | InterventionRecommendationStatus
  ) {
    setStatusFilter(nextStatus);
    setPage(1);
    if (selectedRunId) {
      setRecState({ status: "loading" });
    }
  }

  const totalCount =
    recState.status === "ready" ? recState.data.totalCount : 0;
  const totalPages = Math.max(1, Math.ceil(totalCount / DEFAULT_PAGE_SIZE));
  const items = recState.status === "ready" ? recState.data.items : [];

  return (
    <div className="space-y-6">
      <PageHeader
        title="Müdahale Önerileri ve Takip"
        description="Tahmin çalıştırmalarına bağlı öncelikli müşteri elde tutma önerilerini, atamaları, durum geçişlerini ve olay geçmişini yönetin."
        actions={
          selectedRunId ? (
            <Link
              href={`/prediction-runs/${encodeURIComponent(selectedRunId)}/results`}
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              Tahmin Sonuçlarına Git
              <ArrowRight className="size-4" aria-hidden="true" />
            </Link>
          ) : undefined
        }
      />

      {!canWrite ? (
        <ReadOnlyAccessNotice
          variant="inline"
          message="Görüntüleyici rolüyle müdahale önerilerini ve geçmişini inceleyebilirsiniz; öneri üretme, atama, durum güncelleme ve olay ekleme işlemleri yalnızca yetkili roller tarafından yapılabilir."
        />
      ) : null}

      <Card>
        <CardHeader className="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
          <div className="space-y-1">
            <CardTitle>Çalıştırma Bağlamı</CardTitle>
            <CardDescription>
              Müdahale önerilerini görüntülemek veya üretmek için bir tahmin
              çalıştırması seçin.
            </CardDescription>
          </div>
          {runsState.status === "error" ? (
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => {
                setRunsState({ status: "loading" });
                setRunsReloadKey((prev) => prev + 1);
              }}
            >
              <RefreshCw className="size-4" aria-hidden="true" />
              Yenile
            </Button>
          ) : null}
        </CardHeader>
        <CardContent className="space-y-4">
          {runsState.status === "loading" ? (
            <div className="grid gap-3 sm:grid-cols-2">
              <Skeleton className="h-9 w-full" />
              <Skeleton className="h-9 w-full" />
            </div>
          ) : runsState.status === "error" ? (
            <div className="flex items-start gap-2 rounded-lg border border-destructive/30 bg-destructive/5 px-3.5 py-3 text-sm text-destructive">
              <AlertCircle className="mt-0.5 size-4 shrink-0" aria-hidden="true" />
              <span>{runsState.message}</span>
            </div>
          ) : runsState.runs.length === 0 && !selectedRunId ? (
            <div className="flex flex-col items-center gap-3 py-8 text-center">
              <div className="flex size-11 items-center justify-center rounded-full bg-muted text-muted-foreground">
                <Activity className="size-5" aria-hidden="true" />
              </div>
              <div className="max-w-md space-y-1">
                <p className="text-sm font-medium text-foreground">
                  Henüz tahmin çalıştırması bulunmuyor
                </p>
                <p className="text-xs text-muted-foreground">
                  Müdahale önerilerini görüntülemek için önce Tahmin
                  Çalıştırmaları ekranından bir çalıştırma oluşturun.
                </p>
              </div>
              <Link
                href="/prediction-runs"
                className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
              >
                Tahmin Çalıştırmalarına Git
              </Link>
            </div>
          ) : (
            <div className="space-y-4">
              <div className="grid grid-cols-1 gap-4 md:grid-cols-12 md:items-end">
                <div className="space-y-1.5 md:col-span-6">
                  <label
                    htmlFor="interventions-run-select"
                    className="block text-xs font-medium text-foreground"
                  >
                    Tahmin Çalıştırması
                  </label>
                  <select
                    id="interventions-run-select"
                    value={selectedRunId}
                    onChange={(event) =>
                      handleRunSelectionChange(event.target.value)
                    }
                    className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-2xs transition-colors focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
                  >
                    <option value="">
                      Uygun tamamlanmış çalıştırma seçin...
                    </option>
                    {runsState.runs.map((run) => {
                      const statusMeta = getPredictionRunStatusMeta(run.status);
                      return (
                        <option key={run.id} value={run.id}>
                          {formatPredictionRunType(run.runType)} •{" "}
                          {run.modelVersion.version} •{" "}
                          {formatIsoDateToDisplay(run.observationDate)} (
                          {statusMeta.label})
                        </option>
                      );
                    })}
                  </select>
                </div>

                <div className="space-y-1.5 md:col-span-3">
                  <label
                    htmlFor="interventions-status-filter"
                    className="block text-xs font-medium text-foreground"
                  >
                    Öneri Durumu
                  </label>
                  <select
                    id="interventions-status-filter"
                    value={statusFilter}
                    onChange={(event) =>
                      handleStatusFilterChange(
                        event.target.value as
                          | ""
                          | InterventionRecommendationStatus
                      )
                    }
                    className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-2xs transition-colors focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
                  >
                    {RECOMMENDATION_STATUS_FILTER_OPTIONS.map((option) => (
                      <option key={option.value} value={option.value}>
                        {option.label}
                      </option>
                    ))}
                  </select>
                </div>

                {canWrite ? (
                  <div className="space-y-1.5 md:col-span-3">
                    <label
                      htmlFor="interventions-topk-capacity"
                      className="block text-xs font-medium text-foreground"
                    >
                      Top-K Kapasite
                    </label>
                    <div className="flex items-center gap-2">
                      <select
                        id="interventions-topk-capacity"
                        value={capacityPct}
                        onChange={(event) =>
                          setCapacityPct(
                            Number(event.target.value) as TopKCapacityPct
                          )
                        }
                        disabled={
                          isGenerating ||
                          !isSelectedRunCompleted ||
                          !isSelectedRunOperational ||
                          !selectedRun ||
                          selectedRun.totalScored <= 0
                        }
                        className="flex h-9 w-full rounded-md border border-input bg-background px-2.5 py-1 text-sm shadow-2xs transition-colors focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none disabled:cursor-not-allowed disabled:opacity-50"
                      >
                        {TOP_K_CAPACITY_OPTIONS.map((option) => (
                          <option key={option.value} value={option.value}>
                            {option.label}
                          </option>
                        ))}
                      </select>
                      <Button
                        type="button"
                        size="sm"
                        disabled={
                          isGenerating ||
                          !selectedRunId ||
                          !isSelectedRunCompleted ||
                          !isSelectedRunOperational ||
                          !selectedRun ||
                          selectedRun.totalScored <= 0
                        }
                        onClick={handleGenerateTopK}
                      >
                        <Sparkles className="size-3.5" aria-hidden="true" />
                        {isGenerating ? "Üretiliyor..." : "Üret"}
                      </Button>
                    </div>
                  </div>
                ) : null}
              </div>

              {runsState.status === "ready" &&
              runsState.runs.length > 0 &&
              !selectedRunId &&
              recState.status === "idle" ? (
                <div
                  role="status"
                  className="flex items-start gap-3 rounded-lg border border-muted-foreground/30 bg-muted/40 px-4 py-3 text-sm text-muted-foreground"
                >
                  <Activity
                    className="mt-0.5 size-4 shrink-0"
                    aria-hidden="true"
                  />
                  <div className="space-y-1">
                    {runsState.searchLimitReached ? (
                      <>
                        <p className="font-medium text-foreground">
                          Sınırlı Arama Kapsamı
                        </p>
                        <p className="text-xs leading-relaxed">
                          Son 500 eşleşen çalıştırma içinde uygun tamamlanmış
                          kayıt bulunamadı. Daha eski çalıştırmalar bu aramada
                          incelenmedi.
                        </p>
                      </>
                    ) : (
                      <>
                        <p className="font-medium text-foreground">
                          Uygun tamamlanmış tahmin çalıştırması bulunamadı
                        </p>
                        <p className="text-xs leading-relaxed">
                          Müdahale önerisi üretebilmek için tamamlanmış,
                          operasyonel (demo olmayan) ve en az bir skor üretmiş
                          bir çalıştırma gerekir. Başarısız, devam eden veya
                          tarihsel demo çalıştırmalar otomatik olarak seçilmez.
                        </p>
                      </>
                    )}
                  </div>
                </div>
              ) : null}

              {selectedRun && isSelectedRunDemo ? (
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
                      Tarihsel Prototip Demo Çalıştırması — Yazma Korumalı
                    </p>
                    <p className="text-xs leading-relaxed text-amber-900/90 dark:text-amber-100/90">
                      Prototip demo veya üretim doğrulaması olmayan
                      çalıştırmalar için müdahale önerisi üretimi, durum
                      değişikliği ve sonuç kaydı backend politikası gereği
                      engellenmiştir.
                    </p>
                  </div>
                </div>
              ) : null}

              {selectedRun &&
              !isSelectedRunDemo &&
              !isEligibleInterventionRun(selectedRun) ? (
                <div
                  role="status"
                  className="flex items-start gap-3 rounded-lg border border-amber-500/40 bg-amber-500/10 px-4 py-3 text-sm text-amber-950 dark:text-amber-100"
                >
                  <ShieldAlert
                    className="mt-0.5 size-4 shrink-0 text-amber-700 dark:text-amber-300"
                    aria-hidden="true"
                  />
                  <div className="space-y-1">
                    <p className="font-medium">
                      {selectedRun.modelVersion.validationStatus.trim() !==
                      "validated"
                        ? "Doğrulanmamış Model Sürümü — Salt Okunur / Yazma Korumalı"
                        : !isSelectedRunCompleted
                          ? "Tamamlanmamış Çalıştırma — Müdahale Üretilemez"
                          : "Skorlanmış Kayıt Yok — Müdahale Üretilemez"}
                    </p>
                    <p className="text-xs leading-relaxed text-amber-900/90 dark:text-amber-100/90">
                      {selectedRun.modelVersion.validationStatus.trim() !==
                      "validated"
                        ? `Seçili çalıştırma (${selectedRun.modelVersion.version}) yönetişim durumu 'validated' olmayan bir model sürümüne bağlıdır; müdahale önerisi üretimi ve yazma işlemleri yalnızca salt okunur inceleme modunda kapalıdır.`
                        : !isSelectedRunCompleted
                          ? "Top-K müdahale önerileri yalnızca tamamlanmış çalıştırmalar için üretilebilir."
                          : "Bu çalıştırmada skorlanmış kayıt bulunmadığı için Top-K müdahale önerisi üretilemez."}
                    </p>
                  </div>
                </div>
              ) : null}

              {generateError ? (
                <div
                  role="alert"
                  className="flex items-start gap-2 rounded-lg border border-destructive/30 bg-destructive/5 px-3.5 py-2.5 text-xs font-medium text-destructive"
                >
                  <AlertCircle
                    className="mt-0.5 size-4 shrink-0"
                    aria-hidden="true"
                  />
                  <span>{generateError}</span>
                </div>
              ) : null}

              {generateSummary ? (
                <div
                  role="status"
                  className="rounded-lg border border-emerald-500/30 bg-emerald-500/10 px-4 py-3 text-xs text-emerald-950 dark:text-emerald-100"
                >
                  {generateSummary.alreadyGenerated ? (
                    <p>
                      Bu çalıştırma için{" "}
                      <span className="font-mono font-semibold">
                        {generateSummary.ruleCode}
                      </span>{" "}
                      kuralıyla öneriler zaten üretilmişti (
                      {formatInteger(generateSummary.selectedCount)} öneri).
                    </p>
                  ) : (
                    <p>
                      <span className="font-mono font-semibold">
                        {generateSummary.ruleCode}
                      </span>{" "}
                      ile {formatInteger(generateSummary.totalScored)} tahmin
                      arasından {formatInteger(generateSummary.createdCount)}{" "}
                      müdahale önerisi oluşturuldu (eşik:{" "}
                      {formatProbabilityPercent(
                        generateSummary.cutoffProbability
                      )}
                      ).
                    </p>
                  )}
                </div>
              ) : null}
            </div>
          )}
        </CardContent>
      </Card>

      {selectedRun &&
      isSelectedRunDemo &&
      isSelectedRunCompleted &&
      selectedRun.totalScored > 0 ? (
        <DemoRecommendationsPreview runId={selectedRun.id} />
      ) : selectedRunId ? (
        <Card>
          <CardHeader className="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
            <div className="space-y-1">
              <CardTitle>Müdahale Önerileri</CardTitle>
              <CardDescription>
                Öncelik sırasına göre listelenen müşteri müdahale önerileri.
              </CardDescription>
            </div>
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={recState.status === "loading"}
              onClick={() => setRecReloadKey((prev) => prev + 1)}
            >
              <RefreshCw className="size-4" aria-hidden="true" />
              Yenile
            </Button>
          </CardHeader>
          <CardContent>
            {recState.status === "loading" || recState.status === "idle" ? (
              <div className="space-y-3">
                {Array.from({ length: 5 }).map((_, index) => (
                  <div
                    key={index}
                    className="grid grid-cols-6 gap-4 border-b border-border/50 py-3 last:border-b-0"
                  >
                    <Skeleton className="h-4 w-12" />
                    <Skeleton className="h-4 w-32" />
                    <Skeleton className="h-4 w-24" />
                    <Skeleton className="h-4 w-16" />
                    <Skeleton className="h-4 w-20" />
                    <Skeleton className="h-4 w-24" />
                  </div>
                ))}
              </div>
            ) : recState.status === "forbidden" ? (
              <div className="flex flex-col items-center gap-3 py-10 text-center">
                <div className="flex size-11 items-center justify-center rounded-full bg-destructive/10 text-destructive">
                  <ShieldAlert className="size-5" aria-hidden="true" />
                </div>
                <p className="text-sm font-medium text-foreground">
                  Yetkisiz erişim
                </p>
                <p className="max-w-md text-xs text-muted-foreground">
                  {recState.message}
                </p>
              </div>
            ) : recState.status === "not-found" ? (
              <div className="flex flex-col items-center gap-3 py-10 text-center">
                <div className="flex size-11 items-center justify-center rounded-full bg-muted text-muted-foreground">
                  <Activity className="size-5" aria-hidden="true" />
                </div>
                <p className="text-sm font-medium text-foreground">
                  Çalıştırma bulunamadı
                </p>
                <p className="max-w-md text-xs text-muted-foreground">
                  {recState.message}
                </p>
              </div>
            ) : recState.status === "error" ? (
              <div className="flex flex-col items-center gap-3 py-10 text-center">
                <div className="flex size-11 items-center justify-center rounded-full bg-destructive/10 text-destructive">
                  <AlertCircle className="size-5" aria-hidden="true" />
                </div>
                <p className="text-sm font-medium text-foreground">
                  Müdahale önerileri yüklenemedi
                </p>
                <p className="max-w-md text-xs text-muted-foreground">
                  {recState.message}
                </p>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={() => setRecReloadKey((prev) => prev + 1)}
                >
                  <RefreshCw className="size-4" aria-hidden="true" />
                  Tekrar Dene
                </Button>
              </div>
            ) : items.length === 0 ? (
              <div className="flex flex-col items-center gap-3 py-12 text-center">
                <div className="flex size-11 items-center justify-center rounded-full bg-muted text-muted-foreground">
                  <ShieldAlert className="size-5" aria-hidden="true" />
                </div>
                <div className="max-w-md space-y-1">
                  <p className="text-sm font-medium text-foreground">
                    {statusFilter
                      ? "Seçilen durumda müdahale önerisi bulunamadı"
                      : "Henüz müdahale önerisi oluşturulmamış"}
                  </p>
                  <p className="text-xs text-muted-foreground">
                    {statusFilter
                      ? "Durum filtresini temizleyerek diğer önerileri görüntüleyebilirsiniz."
                      : "Bu tahmin çalıştırması için henüz kayıtlı müdahale önerisi bulunmuyor."}
                  </p>
                </div>
                {statusFilter ? (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    onClick={() => handleStatusFilterChange("")}
                  >
                    Filtreyi Temizle
                  </Button>
                ) : null}
              </div>
            ) : (
              <div className="space-y-4">
                <Table>
                  <TableHeader>
                    <TableRow className="bg-muted/35 hover:bg-muted/35">
                      <TableHead className="w-20">Öncelik</TableHead>
                      <TableHead>Hesap / Abonelik</TableHead>
                      <TableHead className="text-right">Olasılık / MRR</TableHead>
                      <TableHead>Kural</TableHead>
                      <TableHead>Durum</TableHead>
                      <TableHead>Atama</TableHead>
                      <TableHead>Güncelleme</TableHead>
                      <TableHead className="text-right">İşlem</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {items.map((item) => {
                      const account = item.prediction.subscription.account;
                      const accountLabel =
                        account.accountName && account.accountName.trim() !== ""
                          ? account.accountName
                          : account.externalAccountId;
                      const statusMeta = getRecommendationStatusMeta(
                        item.status
                      );
                      const isAssignedToMe =
                        Boolean(currentUserId) &&
                        item.assignedToUserId === currentUserId;

                      return (
                        <TableRow key={item.id}>
                          <TableCell className="font-mono text-xs font-medium tabular-nums text-muted-foreground">
                            #{formatInteger(item.priorityRank)}
                          </TableCell>
                          <TableCell className="max-w-[230px]">
                            <div className="space-y-0.5">
                              <Link
                                href={`/accounts/${account.id}`}
                                className="block truncate text-sm font-medium text-foreground underline-offset-4 hover:underline"
                              >
                                {accountLabel}
                              </Link>
                              <p className="truncate text-xs text-muted-foreground">
                                {item.prediction.subscription.planName} •{" "}
                                {
                                  item.prediction.subscription
                                    .externalSubscriptionId
                                }
                              </p>
                            </div>
                          </TableCell>
                          <TableCell className="whitespace-nowrap text-right tabular-nums">
                            <div className="space-y-0.5">
                              <p className="text-sm font-semibold text-foreground">
                                {formatProbabilityPercent(
                                  item.prediction.churnProbability
                                )}
                              </p>
                              <p className="text-xs text-muted-foreground">
                                {formatMrrAmount(
                                  item.prediction.subscription.mrrAmount
                                )}
                              </p>
                            </div>
                          </TableCell>
                          <TableCell className="max-w-[220px]">
                            <div className="space-y-0.5">
                              <p className="truncate text-xs font-medium text-foreground">
                                {item.recommendationTitle ?? item.recommendationType}
                              </p>
                              <p className="truncate font-mono text-[11px] text-muted-foreground">
                                {item.recommendationType} · {item.ruleCode}
                              </p>
                            </div>
                          </TableCell>
                          <TableCell>
                            <StatusBadge
                              label={statusMeta.label}
                              tone={statusMeta.tone}
                              showDot
                            />
                          </TableCell>
                          <TableCell className="text-xs text-muted-foreground">
                            {!item.assignedToUserId ? (
                              <span>Atanmamış</span>
                            ) : isAssignedToMe ? (
                              <StatusBadge label="Size Atandı" tone="info" />
                            ) : (
                              <span className="font-mono">
                                {item.assignedToUserId.slice(0, 8)}…
                              </span>
                            )}
                          </TableCell>
                          <TableCell className="whitespace-nowrap text-xs text-muted-foreground tabular-nums">
                            {formatDateTimeToDisplay(item.updatedAt)}
                          </TableCell>
                          <TableCell className="whitespace-nowrap text-right">
                            <div className="flex items-center justify-end gap-1.5">
                              <Link
                                href={`/prediction-runs/${encodeURIComponent(selectedRunId)}/recommendations/${encodeURIComponent(item.id)}`}
                                className={cn(
                                  buttonVariants({
                                    variant: "outline",
                                    size: "sm",
                                  })
                                )}
                              >
                                Yönet
                              </Link>
                              <Link
                                href={`/prediction-runs/${encodeURIComponent(selectedRunId)}/predictions/${encodeURIComponent(item.churnPredictionId)}`}
                                className={cn(
                                  buttonVariants({
                                    variant: "ghost",
                                    size: "sm",
                                  })
                                )}
                              >
                                Sonuç
                              </Link>
                            </div>
                          </TableCell>
                        </TableRow>
                      );
                    })}
                  </TableBody>
                </Table>

                <div className="flex flex-col gap-3 border-t border-border/60 pt-4 sm:flex-row sm:items-center sm:justify-between">
                  <p className="text-xs text-muted-foreground">
                    Toplam{" "}
                    <span className="font-medium text-foreground">
                      {formatInteger(totalCount)}
                    </span>{" "}
                    öneri • Sayfa{" "}
                    <span className="font-medium text-foreground">{page}</span>{" "}
                    /{" "}
                    <span className="font-medium text-foreground">
                      {totalPages}
                    </span>
                  </p>

                  <div className="flex items-center gap-2">
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      disabled={page <= 1}
                      onClick={() => setPage((p) => Math.max(1, p - 1))}
                    >
                      <ChevronLeft className="size-4" aria-hidden="true" />
                      Önceki
                    </Button>
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      disabled={page >= totalPages}
                      onClick={() => setPage((p) => p + 1)}
                    >
                      Sonraki
                      <ChevronRight className="size-4" aria-hidden="true" />
                    </Button>
                  </div>
                </div>
              </div>
            )}
          </CardContent>
        </Card>
      ) : null}
    </div>
  );
}
