"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  Activity,
  AlertCircle,
  ArrowLeft,
  ChevronLeft,
  ChevronRight,
  Clock,
  Filter,
  FlaskConical,
  RefreshCw,
  RotateCcw,
  Search,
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
import {
  applyChurnPredictionsFilter,
  applyChurnPredictionsPage,
  applyChurnPredictionsSort,
  CHURN_PREDICTION_SORT_BY_OPTIONS,
  CHURN_PREDICTION_SORT_DIRECTION_OPTIONS,
  createDefaultChurnPredictionsQueryState,
  fetchChurnPredictionsByRunRequest,
  fetchPredictionRunDetailRequest,
  formatDateTimeToDisplay,
  formatInteger,
  formatIsoDateToDisplay,
  formatMrrAmount,
  formatPredictionRunType,
  formatProbabilityPercent,
  getModelValidationStatusMeta,
  getPredictionRunStatusMeta,
  hasActiveChurnPredictionFilters,
  hasNonDefaultChurnPredictionQuery,
  isAbortError,
  isHistoricalDemoPredictionRun,
  resetChurnPredictionsQueryState,
  validateChurnPredictionFilterDraft,
  type ChurnPredictionsQueryState,
} from "@/features/prediction-runs/lib/prediction-run-api";
import { cn } from "@/lib/utils";
import type {
  ChurnPredictionSortDirection,
  ChurnPredictionSortField,
  PagedChurnPredictionsResponse,
  PredictionRunDto,
} from "@/types/prediction-run";

export interface PredictionRunResultsProps {
  runId: string;
}

const DEFAULT_PAGE_SIZE = 20;

interface AppliedPredictionsQuery extends ChurnPredictionsQueryState {
  requestKey: number;
}

type RunState =
  | { status: "loading" }
  | { status: "ready"; run: PredictionRunDto }
  | { status: "not-found"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

type PredictionsState =
  | { status: "loading" }
  | { status: "ready"; data: PagedChurnPredictionsResponse }
  | { status: "not-found"; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export function PredictionRunResults({ runId }: PredictionRunResultsProps) {
  const router = useRouter();
  const [runReloadKey, setRunReloadKey] = React.useState(0);
  const [searchInput, setSearchInput] = React.useState("");
  const [minProbabilityInput, setMinProbabilityInput] = React.useState("");
  const [maxProbabilityInput, setMaxProbabilityInput] = React.useState("");
  const [filterError, setFilterError] = React.useState<string | null>(null);
  const [appliedQuery, setAppliedQuery] =
    React.useState<AppliedPredictionsQuery>(() => ({
      ...createDefaultChurnPredictionsQueryState(DEFAULT_PAGE_SIZE),
      requestKey: 0,
    }));
  const [runState, setRunState] = React.useState<RunState>({
    status: "loading",
  });
  const [predictionsState, setPredictionsState] =
    React.useState<PredictionsState>({ status: "loading" });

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
          setRunState({ status: "not-found", message: result.message });
          return;
        }

        if (result.status === "forbidden") {
          setRunState({ status: "forbidden", message: result.message });
          return;
        }

        if (result.status === "error") {
          setRunState({ status: "error", message: result.message });
          return;
        }

        setRunState({ status: "ready", run: result.run });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }

        setRunState({
          status: "error",
          message:
            "Çalıştırma bilgileri yüklenirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.",
        });
      });

    return () => controller.abort();
  }, [runId, runReloadKey, router]);

  React.useEffect(() => {
    const controller = new AbortController();

    fetchChurnPredictionsByRunRequest(
      runId,
      {
        page: appliedQuery.page,
        pageSize: appliedQuery.pageSize,
        search: appliedQuery.search || undefined,
        minProbability: appliedQuery.minProbability,
        maxProbability: appliedQuery.maxProbability,
        sortBy: appliedQuery.sortBy,
        sortDirection: appliedQuery.sortDirection,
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

        if (result.status === "not-found") {
          setPredictionsState({ status: "not-found", message: result.message });
          return;
        }

        if (result.status === "forbidden") {
          setPredictionsState({ status: "forbidden", message: result.message });
          return;
        }

        if (result.status === "error") {
          setPredictionsState({ status: "error", message: result.message });
          return;
        }

        setPredictionsState({ status: "ready", data: result.data });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }

        setPredictionsState({
          status: "error",
          message:
            "Tahmin sonuçları yüklenirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.",
        });
      });

    return () => controller.abort();
  }, [runId, appliedQuery, router]);

  const isPredictionsLoading = predictionsState.status === "loading";
  const hasActiveFilters = hasActiveChurnPredictionFilters(appliedQuery);
  const hasNonDefaultQuery = hasNonDefaultChurnPredictionQuery(appliedQuery);
  const hasAnyDraftOrAppliedChange =
    hasNonDefaultQuery ||
    searchInput.trim().length > 0 ||
    minProbabilityInput.trim().length > 0 ||
    maxProbabilityInput.trim().length > 0 ||
    filterError !== null;

  function handleRetryAll() {
    setRunState({ status: "loading" });
    setPredictionsState({ status: "loading" });
    setRunReloadKey((prev) => prev + 1);
    setAppliedQuery((prev) => ({
      ...prev,
      requestKey: prev.requestKey + 1,
    }));
  }

  function handleRetryPredictions() {
    if (isPredictionsLoading) {
      return;
    }

    setPredictionsState({ status: "loading" });
    setAppliedQuery((prev) => ({
      ...prev,
      requestKey: prev.requestKey + 1,
    }));
  }

  function handleFilterSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (isPredictionsLoading) {
      return;
    }

    const validated = validateChurnPredictionFilterDraft({
      search: searchInput,
      minProbabilityPercent: minProbabilityInput,
      maxProbabilityPercent: maxProbabilityInput,
    });

    if (!validated.valid) {
      setFilterError(validated.message);
      return;
    }

    setFilterError(null);
    setSearchInput(validated.search);
    setPredictionsState({ status: "loading" });
    setAppliedQuery((prev) => ({
      ...applyChurnPredictionsFilter(prev, {
        search: validated.search,
        minProbability: validated.minProbability,
        maxProbability: validated.maxProbability,
      }),
      requestKey: prev.requestKey + 1,
    }));
  }

  function handleSortByChange(nextSortBy: ChurnPredictionSortField) {
    if (isPredictionsLoading) {
      return;
    }

    setPredictionsState({ status: "loading" });
    setAppliedQuery((prev) => ({
      ...applyChurnPredictionsSort(prev, nextSortBy),
      requestKey: prev.requestKey + 1,
    }));
  }

  function handleSortDirectionChange(
    nextDirection: ChurnPredictionSortDirection
  ) {
    if (isPredictionsLoading || nextDirection === appliedQuery.sortDirection) {
      return;
    }

    setPredictionsState({ status: "loading" });
    setAppliedQuery((prev) => ({
      ...applyChurnPredictionsSort(prev, prev.sortBy, nextDirection),
      requestKey: prev.requestKey + 1,
    }));
  }

  function handleResetFilters() {
    if (isPredictionsLoading) {
      return;
    }

    setSearchInput("");
    setMinProbabilityInput("");
    setMaxProbabilityInput("");
    setFilterError(null);
    setPredictionsState({ status: "loading" });
    setAppliedQuery((prev) => ({
      ...resetChurnPredictionsQueryState(DEFAULT_PAGE_SIZE),
      requestKey: prev.requestKey + 1,
    }));
  }

  function handlePageChange(nextPage: number) {
    if (
      isPredictionsLoading ||
      nextPage < 1 ||
      nextPage === appliedQuery.page
    ) {
      return;
    }

    setPredictionsState({ status: "loading" });
    setAppliedQuery((prev) => ({
      ...applyChurnPredictionsPage(prev, nextPage),
      requestKey: prev.requestKey + 1,
    }));
  }

  const backToDetailAction = (
    <Link
      href={`/prediction-runs/${encodeURIComponent(runId)}`}
      className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
    >
      <ArrowLeft className="size-4" aria-hidden="true" />
      Çalıştırma Detayına Dön
    </Link>
  );

  const backToListAction = (
    <Link
      href="/prediction-runs"
      className={cn(buttonVariants({ variant: "ghost", size: "sm" }))}
    >
      Tüm Çalıştırmalar
    </Link>
  );

  if (runState.status === "not-found" || predictionsState.status === "not-found") {
    const message =
      runState.status === "not-found"
        ? runState.message
        : predictionsState.status === "not-found"
          ? predictionsState.message
          : "Tahmin çalıştırması bulunamadı.";

    return (
      <div className="space-y-6">
        <PageHeader
          title="Tahmin Sonuçları Bulunamadı"
          description="İstenen tahmin çalıştırmasına erişilemedi."
          actions={backToListAction}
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
              <p className="text-sm text-muted-foreground">{message}</p>
            </div>
            {backToListAction}
          </CardContent>
        </Card>
      </div>
    );
  }

  if (runState.status === "forbidden" || predictionsState.status === "forbidden") {
    const message =
      runState.status === "forbidden"
        ? runState.message
        : predictionsState.status === "forbidden"
          ? predictionsState.message
          : "Bu çalıştırmanın tahmin sonuçlarını görüntüleme yetkiniz bulunmuyor.";

    return (
      <div className="space-y-6">
        <PageHeader
          title="Erişim Reddedildi"
          description="Bu tahmin sonuçlarını görüntüleme yetkiniz bulunmuyor."
          actions={backToDetailAction}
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
              <p className="text-sm text-muted-foreground">{message}</p>
            </div>
            {backToDetailAction}
          </CardContent>
        </Card>
      </div>
    );
  }

  if (runState.status === "error") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Tahmin Sonuçları"
          description="Çalıştırma bağlamı yüklenemedi."
          actions={backToDetailAction}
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
              <p className="text-sm text-muted-foreground">{runState.message}</p>
            </div>
            <div className="flex flex-wrap items-center justify-center gap-2">
              <Button variant="outline" size="sm" onClick={handleRetryAll}>
                <RefreshCw className="size-4" aria-hidden="true" />
                Tekrar Dene
              </Button>
              {backToDetailAction}
            </div>
          </CardContent>
        </Card>
      </div>
    );
  }

  const run = runState.status === "ready" ? runState.run : null;
  const isDemo = run ? isHistoricalDemoPredictionRun(run) : false;
  const statusMeta = run ? getPredictionRunStatusMeta(run.status) : null;
  const validationMeta = run
    ? getModelValidationStatusMeta(run.modelVersion.validationStatus)
    : null;
  const isCompleted = run
    ? run.status.trim().toLowerCase() === "completed"
    : true;

  const totalCount =
    predictionsState.status === "ready" ? predictionsState.data.totalCount : 0;
  const totalPages = Math.max(1, Math.ceil(totalCount / DEFAULT_PAGE_SIZE));
  const items =
    predictionsState.status === "ready" ? predictionsState.data.items : [];

  return (
    <div className="space-y-6">
      <PageHeader
        title="Tahmin Sonuçları"
        description={
          run
            ? `${formatPredictionRunType(run.runType)} • ${run.modelVersion.modelName} (${run.modelVersion.version}) • Gözlem: ${formatIsoDateToDisplay(run.observationDate)}`
            : "Çalıştırmaya ait müşteri bazlı kayıp olasılığı sonuçları yükleniyor."
        }
        actions={
          <div className="flex flex-wrap items-center gap-2">
            {statusMeta ? (
              <StatusBadge
                label={statusMeta.label}
                tone={statusMeta.tone}
                showDot
              />
            ) : null}
            {isDemo ? (
              <StatusBadge label="Prototip Demo" tone="warning" />
            ) : null}
            {backToDetailAction}
          </div>
        }
      />

      {isDemo ? (
        <div
          role="status"
          className="flex flex-col gap-3 rounded-lg border border-amber-500/40 bg-amber-500/10 px-4 py-3 text-sm text-amber-950 sm:flex-row sm:items-center sm:justify-between dark:text-amber-100"
        >
          <div className="flex items-start gap-3">
            <FlaskConical
              className="mt-0.5 size-4 shrink-0 text-amber-700 dark:text-amber-300"
              aria-hidden="true"
            />
            <div className="space-y-1">
              <p className="font-medium">
                Tarihsel Prototip Demo Sonuçları — Üretim Doğrulaması Yapılmamıştır
              </p>
              <p className="text-xs leading-relaxed text-amber-900/90 dark:text-amber-100/90">
                Bu tahmin sonuçları, üretim doğrulaması tamamlanmamış prototip bir
                model adayıyla yalnızca gösterim amaçlı üretilmiştir. Operasyonel
                kararlar veya gerçek müşteri müdahaleleri için kullanılmamalı ve
                doğrulanmış tarihsel simülasyon sonuçlarıyla karıştırılmamalıdır.
              </p>
            </div>
          </div>
          {run &&
          run.runType.trim().toLowerCase() === "historical_demo" &&
          isCompleted &&
          run.totalScored > 0 ? (
            <Link
              href={`/interventions?runId=${encodeURIComponent(run.id)}`}
              className={buttonVariants({
                variant: "outline",
                size: "sm",
                className:
                  "shrink-0 border-amber-600/40 bg-background/80 text-amber-950 hover:bg-background dark:text-amber-100",
              })}
            >
              Salt Okunur Top-K Öneri Önizlemesi
            </Link>
          ) : null}
        </div>
      ) : null}

      {run && !isCompleted ? (
        <div
          role="status"
          className="flex items-start gap-3 rounded-lg border border-border bg-muted/40 px-4 py-3 text-sm text-foreground"
        >
          <Activity
            className="mt-0.5 size-4 shrink-0 text-muted-foreground"
            aria-hidden="true"
          />
          <div className="space-y-1">
            <p className="font-medium">Çalıştırma henüz tamamlanmadı</p>
            <p className="text-xs text-muted-foreground">
              Bu çalıştırma şu anda &ldquo;{statusMeta?.label}&rdquo; durumunda.
              Tamamlanmış çalıştırmaların tahmin sonuçları burada listelenir.
            </p>
          </div>
        </div>
      ) : null}

      {run ? (
        <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
          <Card>
            <CardContent className="space-y-1 pt-5">
              <p className="text-xs font-medium text-muted-foreground">
                Çalıştırma Türü
              </p>
              <div className="flex flex-wrap items-center gap-2">
                <p className="text-sm font-semibold text-foreground">
                  {formatPredictionRunType(run.runType)}
                </p>
                {isDemo ? (
                  <StatusBadge label="Prototip" tone="warning" />
                ) : null}
              </div>
            </CardContent>
          </Card>

          <Card>
            <CardContent className="space-y-1 pt-5">
              <p className="text-xs font-medium text-muted-foreground">
                Model Sürümü
              </p>
              <div className="flex flex-wrap items-center gap-2">
                <p className="font-mono text-xs font-semibold text-foreground">
                  {run.modelVersion.version}
                </p>
                {validationMeta ? (
                  <StatusBadge
                    label={validationMeta.label}
                    tone={validationMeta.tone}
                  />
                ) : null}
              </div>
            </CardContent>
          </Card>

          <Card>
            <CardContent className="space-y-1 pt-5">
              <p className="text-xs font-medium text-muted-foreground">
                Gözlem Tarihi
              </p>
              <p className="text-sm font-semibold tabular-nums text-foreground">
                {formatIsoDateToDisplay(run.observationDate)}
              </p>
            </CardContent>
          </Card>

          <Card>
            <CardContent className="space-y-1 pt-5">
              <p className="text-xs font-medium text-muted-foreground">
                Değerlendirilen Kayıt
              </p>
              <p className="text-sm font-semibold tabular-nums text-foreground">
                {formatInteger(run.totalScored)}
              </p>
            </CardContent>
          </Card>
        </div>
      ) : null}

      <Card>
        <CardHeader className="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
          <div className="space-y-1">
            <div className="flex flex-wrap items-center gap-2">
              <CardTitle>Müşteri Bazlı Kayıp Tahminleri</CardTitle>
              {hasActiveFilters ? (
                <StatusBadge label="Filtre Aktif" tone="info" showDot />
              ) : null}
            </div>
            <CardDescription>
              Sonuçlar sunucu tarafında filtrelenir ve sıralanır. Olasılık
              değerleri yüzde olarak sunulur.
            </CardDescription>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <Link
              href={`/interventions?runId=${encodeURIComponent(runId)}`}
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              <ShieldAlert className="size-4" aria-hidden="true" />
              Müdahale Önerileri
            </Link>
            {backToListAction}
          </div>
        </CardHeader>
        <CardContent className="space-y-5">
          <form
            onSubmit={handleFilterSubmit}
            className="space-y-3 rounded-lg border border-border/70 bg-muted/20 p-4"
          >
            <div className="grid grid-cols-1 gap-3 md:grid-cols-12 md:items-end">
              <div className="space-y-1.5 md:col-span-4">
                <label
                  htmlFor="results-filter-search"
                  className="block text-xs font-medium text-foreground"
                >
                  Arama
                </label>
                <div className="relative">
                  <Search
                    className="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-muted-foreground"
                    aria-hidden="true"
                  />
                  <Input
                    id="results-filter-search"
                    name="search"
                    type="text"
                    value={searchInput}
                    onChange={(event) => {
                      setSearchInput(event.target.value);
                      if (filterError) {
                        setFilterError(null);
                      }
                    }}
                    placeholder="Hesap, segment, bölge, plan veya abonelik..."
                    disabled={isPredictionsLoading}
                    className="h-9 bg-background pl-8"
                  />
                </div>
              </div>

              <div className="space-y-1.5 md:col-span-2">
                <label
                  htmlFor="results-filter-min-prob"
                  className="block text-xs font-medium text-foreground"
                >
                  Min. Olasılık (%)
                </label>
                <Input
                  id="results-filter-min-prob"
                  name="minProbabilityPercent"
                  type="text"
                  inputMode="decimal"
                  value={minProbabilityInput}
                  onChange={(event) => {
                    setMinProbabilityInput(event.target.value);
                    if (filterError) {
                      setFilterError(null);
                    }
                  }}
                  placeholder="0"
                  disabled={isPredictionsLoading}
                  className="h-9 bg-background tabular-nums"
                />
              </div>

              <div className="space-y-1.5 md:col-span-2">
                <label
                  htmlFor="results-filter-max-prob"
                  className="block text-xs font-medium text-foreground"
                >
                  Maks. Olasılık (%)
                </label>
                <Input
                  id="results-filter-max-prob"
                  name="maxProbabilityPercent"
                  type="text"
                  inputMode="decimal"
                  value={maxProbabilityInput}
                  onChange={(event) => {
                    setMaxProbabilityInput(event.target.value);
                    if (filterError) {
                      setFilterError(null);
                    }
                  }}
                  placeholder="100"
                  disabled={isPredictionsLoading}
                  className="h-9 bg-background tabular-nums"
                />
              </div>

              <div className="space-y-1.5 md:col-span-2">
                <label
                  htmlFor="results-sort-by"
                  className="block text-xs font-medium text-foreground"
                >
                  Sıralama
                </label>
                <select
                  id="results-sort-by"
                  name="sortBy"
                  value={appliedQuery.sortBy}
                  onChange={(event) =>
                    handleSortByChange(
                      event.target.value as ChurnPredictionSortField
                    )
                  }
                  disabled={isPredictionsLoading}
                  className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-2xs transition-colors focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none disabled:cursor-not-allowed disabled:opacity-50"
                >
                  {CHURN_PREDICTION_SORT_BY_OPTIONS.map((option) => (
                    <option key={option.value} value={option.value}>
                      {option.label}
                    </option>
                  ))}
                </select>
              </div>

              <div className="space-y-1.5 md:col-span-2">
                <label
                  htmlFor="results-sort-direction"
                  className="block text-xs font-medium text-foreground"
                >
                  Yön
                </label>
                <select
                  id="results-sort-direction"
                  name="sortDirection"
                  value={appliedQuery.sortDirection}
                  onChange={(event) =>
                    handleSortDirectionChange(
                      event.target.value as ChurnPredictionSortDirection
                    )
                  }
                  disabled={isPredictionsLoading}
                  className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-2xs transition-colors focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none disabled:cursor-not-allowed disabled:opacity-50"
                >
                  {CHURN_PREDICTION_SORT_DIRECTION_OPTIONS.map((option) => (
                    <option key={option.value} value={option.value}>
                      {option.label}
                    </option>
                  ))}
                </select>
              </div>
            </div>

            {filterError ? (
              <p
                role="alert"
                className="text-xs font-medium text-destructive"
              >
                {filterError}
              </p>
            ) : null}

            <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
              <p className="text-xs text-muted-foreground">
                Hesap adı, harici kimlikler, segment, bölge, plan ve abonelik
                durumunda arama yapabilirsiniz.
              </p>
              <div className="flex flex-wrap items-center gap-2">
                <Button
                  type="submit"
                  size="sm"
                  disabled={isPredictionsLoading}
                >
                  <Filter className="size-3.5" aria-hidden="true" />
                  Filtrele
                </Button>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  disabled={isPredictionsLoading || !hasAnyDraftOrAppliedChange}
                  onClick={handleResetFilters}
                >
                  <RotateCcw className="size-3.5" aria-hidden="true" />
                  Filtreleri Temizle
                </Button>
              </div>
            </div>
          </form>

          {predictionsState.status === "loading" ? (
            <div className="space-y-3">
              {Array.from({ length: 6 }).map((_, index) => (
                <div
                  key={index}
                  className="grid grid-cols-6 gap-4 border-b border-border/50 py-3 last:border-b-0"
                >
                  <Skeleton className="h-4 w-10" />
                  <Skeleton className="h-4 w-32" />
                  <Skeleton className="h-4 w-28" />
                  <Skeleton className="h-4 w-16" />
                  <Skeleton className="h-4 w-20" />
                  <Skeleton className="h-4 w-28" />
                </div>
              ))}
            </div>
          ) : predictionsState.status === "error" ? (
            <div className="flex flex-col items-center gap-4 py-10 text-center">
              <div className="flex size-11 items-center justify-center rounded-full bg-destructive/10 text-destructive">
                <AlertCircle className="size-5" aria-hidden="true" />
              </div>
              <div className="max-w-md space-y-1">
                <p className="text-sm font-medium text-foreground">
                  Tahmin sonuçları yüklenemedi
                </p>
                <p className="text-xs text-muted-foreground">
                  {predictionsState.message}
                </p>
              </div>
              <Button
                variant="outline"
                size="sm"
                onClick={handleRetryPredictions}
              >
                <RefreshCw className="size-4" aria-hidden="true" />
                Tekrar Dene
              </Button>
            </div>
          ) : items.length === 0 ? (
            <div className="flex flex-col items-center gap-3 py-12 text-center">
              <div className="flex size-11 items-center justify-center rounded-full bg-muted text-muted-foreground">
                <Activity className="size-5" aria-hidden="true" />
              </div>
              <div className="max-w-md space-y-1">
                <p className="text-sm font-medium text-foreground">
                  {hasActiveFilters
                    ? "Filtrelerle eşleşen tahmin sonucu bulunamadı"
                    : "Tahmin sonucu bulunamadı"}
                </p>
                <p className="text-xs text-muted-foreground">
                  {hasActiveFilters
                    ? "Arama terimini veya olasılık aralığını genişleterek tekrar deneyebilir ya da filtreleri temizleyebilirsiniz."
                    : "Bu tahmin çalıştırması için kayıtlı müşteri tahmini bulunmuyor."}
                </p>
              </div>
              {hasActiveFilters ? (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={handleResetFilters}
                >
                  <RotateCcw className="size-4" aria-hidden="true" />
                  Filtreleri Temizle
                </Button>
              ) : (
                backToDetailAction
              )}
            </div>
          ) : (
            <div className="space-y-4">
              <Table>
                <TableHeader>
                  <TableRow className="bg-muted/35 hover:bg-muted/35">
                    <TableHead className="w-16">Sıra</TableHead>
                    <TableHead>Hesap / Müşteri</TableHead>
                    <TableHead>Abonelik</TableHead>
                    <TableHead className="text-right">
                      Kayıp Olasılığı
                    </TableHead>
                    <TableHead className="text-right">MRR</TableHead>
                    <TableHead>Skorlama Zamanı</TableHead>
                    <TableHead className="text-right">Sonuç</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {items.map((item) => {
                    const account = item.subscription.account;
                    const accountLabel =
                      account.accountName && account.accountName.trim() !== ""
                        ? account.accountName
                        : account.externalAccountId;

                    return (
                      <TableRow key={item.id}>
                        <TableCell className="font-mono text-xs font-medium tabular-nums text-muted-foreground">
                          #{formatInteger(item.rankPosition)}
                        </TableCell>
                        <TableCell className="max-w-[240px]">
                          <div className="space-y-0.5">
                            <Link
                              href={`/accounts/${account.id}`}
                              className="block truncate text-sm font-medium text-foreground underline-offset-4 hover:underline"
                            >
                              {accountLabel}
                            </Link>
                            <p className="truncate text-xs text-muted-foreground">
                              {account.segment}
                              {account.region ? ` • ${account.region}` : ""}
                            </p>
                          </div>
                        </TableCell>
                        <TableCell className="max-w-[220px]">
                          <div className="space-y-0.5">
                            <p className="truncate text-sm text-foreground">
                              {item.subscription.planName}
                            </p>
                            <Link
                              href={`/subscriptions/${item.subscription.id}`}
                              className="block truncate font-mono text-xs text-muted-foreground underline-offset-4 hover:underline"
                            >
                              {item.subscription.externalSubscriptionId}
                            </Link>
                          </div>
                        </TableCell>
                        <TableCell className="whitespace-nowrap text-right text-sm font-semibold tabular-nums text-foreground">
                          {formatProbabilityPercent(item.churnProbability)}
                        </TableCell>
                        <TableCell className="whitespace-nowrap text-right text-sm tabular-nums text-foreground">
                          {formatMrrAmount(item.subscription.mrrAmount)}
                        </TableCell>
                        <TableCell className="whitespace-nowrap text-xs text-muted-foreground">
                          <span className="inline-flex items-center gap-1.5 tabular-nums">
                            <Clock
                              className="size-3.5 shrink-0 text-muted-foreground/70"
                              aria-hidden="true"
                            />
                            {formatDateTimeToDisplay(item.scoredAt)}
                          </span>
                        </TableCell>
                        <TableCell className="whitespace-nowrap text-right">
                          <Link
                            href={`/prediction-runs/${encodeURIComponent(runId)}/predictions/${encodeURIComponent(item.id)}`}
                            className={cn(
                              buttonVariants({ variant: "ghost", size: "sm" })
                            )}
                          >
                            Detay / Sonuç
                          </Link>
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
                  tahmin • Sayfa{" "}
                  <span className="font-medium text-foreground">
                    {appliedQuery.page}
                  </span>{" "}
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
                    disabled={appliedQuery.page <= 1}
                    onClick={() => handlePageChange(appliedQuery.page - 1)}
                  >
                    <ChevronLeft className="size-4" aria-hidden="true" />
                    Önceki
                  </Button>
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    disabled={appliedQuery.page >= totalPages}
                    onClick={() => handlePageChange(appliedQuery.page + 1)}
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
    </div>
  );
}
