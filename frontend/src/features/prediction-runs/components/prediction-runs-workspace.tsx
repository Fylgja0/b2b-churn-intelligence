"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  Activity,
  AlertCircle,
  AlertTriangle,
  CheckCircle2,
  ChevronLeft,
  ChevronRight,
  Clock,
  Filter,
  Info,
  Loader2,
  Play,
  RefreshCw,
  RotateCcw,
  ShieldAlert,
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
import { Button } from "@/components/ui/button";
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
import {
  executeHistoricalDemoRequest,
  executeHistoricalSimulationRequest,
  fetchHistoricalCohortPreviewRequest,
  fetchHistoricalDemoPreviewRequest,
  fetchPredictionRunsRequest,
  formatDateTimeToDisplay,
  formatInteger,
  formatIsoDateToDisplay,
  formatPredictionRunType,
  getModelValidationStatusMeta,
  getPredictionRunStatusMeta,
  isAbortError,
  PREDICTION_RUN_STATUS_FILTER_OPTIONS,
} from "@/features/prediction-runs/lib/prediction-run-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import type {
  HistoricalCohortSummaryDto,
  PredictionRunDto,
} from "@/types/prediction-run";

const DEFAULT_PAGE_SIZE = 20;

interface AppliedRunsQuery {
  page: number;
  status: string;
  requestKey: number;
}

type PreviewUnavailableKind =
  | "no-model"
  | "active-model-not-validated"
  | "multiple-active-models"
  | "multiple-demo-candidates";

type PreviewState =
  | { status: "loading" }
  | { status: "ready"; summary: HistoricalCohortSummaryDto }
  | { status: "unavailable"; kind: PreviewUnavailableKind; message: string }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

type SimulationFeedback =
  | { kind: "completed"; message: string }
  | { kind: "failed"; message: string; detail?: string }
  | { kind: "running"; message: string }
  | { kind: "warning"; message: string }
  | { kind: "error"; message: string };

export function PredictionRunsWorkspace() {
  const router = useRouter();
  const { canWrite } = useTenantPermissions();

  const isMountedRef = React.useRef(true);
  const simulationInFlightRef = React.useRef(false);
  const simulationControllerRef = React.useRef<AbortController | null>(null);

  const [previewReloadKey, setPreviewReloadKey] = React.useState(0);
  const [previewState, setPreviewState] = React.useState<PreviewState>({
    status: "loading",
  });

  const [statusFilterInput, setStatusFilterInput] = React.useState("");
  const [appliedQuery, setAppliedQuery] = React.useState<AppliedRunsQuery>({
    page: 1,
    status: "",
    requestKey: 0,
  });

  const [items, setItems] = React.useState<PredictionRunDto[]>([]);
  const [page, setPage] = React.useState(1);
  const [pageSize, setPageSize] = React.useState(DEFAULT_PAGE_SIZE);
  const [totalCount, setTotalCount] = React.useState(0);
  const [listStatus, setListStatus] = React.useState<
    "loading" | "ready" | "error"
  >("loading");
  const [listErrorMessage, setListErrorMessage] = React.useState<string | null>(
    null
  );

  const [confirmDialogOpen, setConfirmDialogOpen] = React.useState(false);
  const [isSimulating, setIsSimulating] = React.useState(false);
  const [simulationFeedback, setSimulationFeedback] =
    React.useState<SimulationFeedback | null>(null);

  React.useEffect(() => {
    isMountedRef.current = true;
    return () => {
      isMountedRef.current = false;
      simulationControllerRef.current?.abort();
      simulationControllerRef.current = null;
      simulationInFlightRef.current = false;
    };
  }, []);

  React.useEffect(() => {
    const controller = new AbortController();

    async function loadPreview() {
      const result = await fetchHistoricalCohortPreviewRequest(
        controller.signal
      );
      if (controller.signal.aborted) {
        return;
      }

      if (result.status === "unauthorized") {
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status === "ok") {
        setPreviewState({ status: "ready", summary: result.summary });
        return;
      }

      if (
        result.status === "no-active-model" ||
        result.status === "active-model-not-validated"
      ) {
        const demoResult = await fetchHistoricalDemoPreviewRequest(
          controller.signal
        );
        if (controller.signal.aborted) {
          return;
        }

        if (demoResult.status === "unauthorized") {
          router.replace("/login");
          router.refresh();
          return;
        }

        if (demoResult.status === "ok") {
          setPreviewState({ status: "ready", summary: demoResult.summary });
          return;
        }

        if (demoResult.status === "multiple-demo-candidates") {
          setPreviewState({
            status: "unavailable",
            kind: "multiple-demo-candidates",
            message: demoResult.message,
          });
          return;
        }

        if (demoResult.status === "forbidden") {
          setPreviewState({
            status: "forbidden",
            message: demoResult.message,
          });
          return;
        }

        if (demoResult.status === "error") {
          setPreviewState({ status: "error", message: demoResult.message });
          return;
        }

        setPreviewState({
          status: "unavailable",
          kind:
            result.status === "active-model-not-validated"
              ? "active-model-not-validated"
              : "no-model",
          message:
            result.status === "active-model-not-validated"
              ? `${result.message} Tarihsel prototip demo modu da şu anda kullanılamıyor.`
              : "Aktif ve doğrulanmış bir model sürümü bulunamadı; tarihsel prototip demo modu da etkin değil.",
        });
        return;
      }

      if (result.status === "multiple-active-models") {
        setPreviewState({
          status: "unavailable",
          kind: "multiple-active-models",
          message: result.message,
        });
        return;
      }

      if (result.status === "forbidden") {
        setPreviewState({ status: "forbidden", message: result.message });
        return;
      }

      setPreviewState({ status: "error", message: result.message });
    }

    loadPreview().catch((error: unknown) => {
      if (controller.signal.aborted || isAbortError(error)) {
        return;
      }

      setPreviewState({
        status: "error",
        message:
          "Tarihsel kohort önizlemesi alınırken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.",
      });
    });

    return () => controller.abort();
  }, [previewReloadKey, router]);

  React.useEffect(() => {
    const controller = new AbortController();

    fetchPredictionRunsRequest(
      {
        page: appliedQuery.page,
        pageSize: DEFAULT_PAGE_SIZE,
        status: appliedQuery.status || undefined,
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

        if (result.status === "error") {
          setListErrorMessage(result.message);
          setListStatus("error");
          return;
        }

        setItems(result.data.items);
        setPage(result.data.page);
        setPageSize(result.data.pageSize);
        setTotalCount(result.data.totalCount);
        setListErrorMessage(null);
        setListStatus("ready");
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }

        setListErrorMessage(
          "Çalıştırma listesi yüklenirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin."
        );
        setListStatus("error");
      });

    return () => controller.abort();
  }, [appliedQuery, router]);

  const isListLoading = listStatus === "loading";
  const isPreviewLoading = previewState.status === "loading";
  const hasAppliedFilter = Boolean(appliedQuery.status);
  const totalPages = totalCount > 0 ? Math.ceil(totalCount / pageSize) : 0;
  const isPrevDisabled = isListLoading || page <= 1 || totalPages === 0;
  const isNextDisabled =
    isListLoading || totalPages === 0 || page >= totalPages;

  function refreshRunsList(resetToFirstPage = false) {
    setListStatus("loading");
    setListErrorMessage(null);
    setAppliedQuery((prev) => ({
      ...prev,
      page: resetToFirstPage ? 1 : prev.page,
      requestKey: prev.requestKey + 1,
    }));
  }

  function handleRetryPreview() {
    if (isPreviewLoading) {
      return;
    }

    setPreviewState({ status: "loading" });
    setPreviewReloadKey((prev) => prev + 1);
  }

  function handleRefreshAll() {
    if (!isPreviewLoading) {
      setPreviewState({ status: "loading" });
      setPreviewReloadKey((prev) => prev + 1);
    }
    if (!isListLoading) {
      refreshRunsList(false);
    }
  }

  function handleFilterSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (isListLoading) {
      return;
    }

    setListStatus("loading");
    setListErrorMessage(null);
    setAppliedQuery((prev) => ({
      page: 1,
      status: statusFilterInput,
      requestKey: prev.requestKey + 1,
    }));
  }

  function handleClearFilter() {
    if (isListLoading) {
      return;
    }

    setStatusFilterInput("");
    setListStatus("loading");
    setListErrorMessage(null);
    setAppliedQuery((prev) => ({
      page: 1,
      status: "",
      requestKey: prev.requestKey + 1,
    }));
  }

  function handlePageChange(nextPage: number) {
    if (
      isListLoading ||
      nextPage < 1 ||
      (totalPages > 0 && nextPage > totalPages) ||
      nextPage === page
    ) {
      return;
    }

    setListStatus("loading");
    setListErrorMessage(null);
    setAppliedQuery((prev) => ({
      ...prev,
      page: nextPage,
      requestKey: prev.requestKey + 1,
    }));
  }

  const isPreviewReady = previewState.status === "ready";
  const isDemoPreview =
    previewState.status === "ready" && previewState.summary.isDemo;
  const canLaunchRun = canWrite && isPreviewReady && !isSimulating;

  async function handleConfirmSimulation() {
    if (!canWrite || simulationInFlightRef.current || previewState.status !== "ready") {
      return;
    }

    const isDemo = previewState.summary.isDemo;
    simulationInFlightRef.current = true;
    setIsSimulating(true);
    setConfirmDialogOpen(false);
    setSimulationFeedback(null);

    const controller = new AbortController();
    simulationControllerRef.current = controller;

    try {
      const result = isDemo
        ? await executeHistoricalDemoRequest(controller.signal)
        : await executeHistoricalSimulationRequest(controller.signal);

      if (!isMountedRef.current) {
        return;
      }

      if (result.status === "unauthorized") {
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status === "timeout-or-unavailable") {
        setSimulationFeedback({
          kind: "warning",
          message: result.message,
        });
        return;
      }

      if (
        result.status === "forbidden" ||
        result.status === "no-active-model" ||
        result.status === "multiple-active-models" ||
        result.status === "error"
      ) {
        setSimulationFeedback({
          kind: "error",
          message: result.message,
        });
        return;
      }

      const normalizedStatus = result.run.status.trim().toLowerCase();

      if (normalizedStatus === "completed") {
        setSimulationFeedback({
          kind: "completed",
          message: isDemo
            ? `Tarihsel prototip demo çalıştırması tamamlandı. Toplam ${formatInteger(result.run.totalScored)} kayıt değerlendirildi.`
            : `Tarihsel simülasyon tamamlandı. Toplam ${formatInteger(result.run.totalScored)} kayıt değerlendirildi.`,
        });
        refreshRunsList(true);
        return;
      }

      if (normalizedStatus === "failed") {
        const safeErrorDetail = result.run.errorMessage?.trim();
        setSimulationFeedback({
          kind: "failed",
          message: isDemo
            ? "Tarihsel prototip demo çalıştırması başarısız oldu."
            : "Tarihsel simülasyon çalıştırması başarısız oldu.",
          detail:
            safeErrorDetail && safeErrorDetail.length > 0
              ? safeErrorDetail
              : "Model çıkarımı veya veri hazırlama sırasında hata oluştu.",
        });
        refreshRunsList(true);
        return;
      }

      if (normalizedStatus === "running") {
        setSimulationFeedback({
          kind: "running",
          message:
            "Çalıştırma hâlâ devam ediyor olarak bildirildi. Güncel durumu görmek için çalıştırma geçmişini yenileyebilirsiniz.",
        });
        refreshRunsList(true);
        return;
      }

      setSimulationFeedback({
        kind: "warning",
        message:
          "Çalıştırma kaydı oluşturuldu ancak beklenmeyen bir durum bildirildi. Çalıştırma geçmişinden sonucu kontrol edin.",
      });
      refreshRunsList(true);
    } catch (error: unknown) {
      if (!isMountedRef.current || isAbortError(error)) {
        return;
      }

      setSimulationFeedback({
        kind: "error",
        message: isDemo
          ? "Tarihsel prototip demo başlatılırken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin."
          : "Tarihsel simülasyon başlatılırken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.",
      });
    } finally {
      if (simulationControllerRef.current === controller) {
        simulationControllerRef.current = null;
      }
      simulationInFlightRef.current = false;
      if (isMountedRef.current) {
        setIsSimulating(false);
      }
    }
  }

  return (
    <div className="space-y-6">
      <PageHeader
        title="Tahmin Çalıştırmaları"
        description="Aktif modelin tarihsel kohort özetini inceleyin, tarihsel kayıp riski simülasyonlarını başlatın ve çalıştırma geçmişini izleyin."
        badge={
          listStatus === "ready" ? (
            <StatusBadge
              label={`${formatInteger(totalCount)} çalıştırma`}
              tone="neutral"
            />
          ) : null
        }
        actions={
          <>
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={isSimulating || (isPreviewLoading && isListLoading)}
              onClick={handleRefreshAll}
            >
              <RefreshCw
                className={
                  isPreviewLoading || isListLoading
                    ? "size-3.5 animate-spin"
                    : "size-3.5"
                }
                aria-hidden="true"
              />
              <span>Yenile</span>
            </Button>

            {canWrite ? (
              <AlertDialog
                open={confirmDialogOpen}
                onOpenChange={(open) => {
                  if (isSimulating || !isPreviewReady) {
                    return;
                  }
                  setConfirmDialogOpen(open);
                }}
              >
                <AlertDialogTrigger
                  render={
                    <Button
                      type="button"
                      variant="default"
                      size="sm"
                      disabled={!canLaunchRun}
                    />
                  }
                >
                  {isSimulating ? (
                    <>
                      <Loader2
                        className="size-3.5 animate-spin"
                        aria-hidden="true"
                      />
                      <span>
                        {isDemoPreview
                          ? "Demo çalıştırılıyor..."
                          : "Simülasyon çalıştırılıyor..."}
                      </span>
                    </>
                  ) : (
                    <>
                      <Play className="size-3.5" aria-hidden="true" />
                      <span>
                        {isDemoPreview
                          ? "Tarihsel Demo Başlat"
                          : "Tarihsel Simülasyon Başlat"}
                      </span>
                    </>
                  )}
                </AlertDialogTrigger>

                <AlertDialogContent>
                  <AlertDialogHeader>
                    <AlertDialogTitle>
                      {isDemoPreview
                        ? "Tarihsel prototip demoyu başlatmak istediğinize emin misiniz?"
                        : "Tarihsel simülasyonu başlatmak istediğinize emin misiniz?"}
                    </AlertDialogTitle>
                    <AlertDialogDescription>
                      {previewState.status === "ready" ? (
                        isDemoPreview ? (
                          <>
                            Bu işlem, üretim doğrulamasından geçmemiş{" "}
                            <span className="font-medium text-foreground">
                              {previewState.summary.modelVersion}
                            </span>{" "}
                            tarihsel prototip modeliyle{" "}
                            <span className="font-medium text-foreground">
                              {formatIsoDateToDisplay(
                                previewState.summary.observationDate
                              )}
                            </span>{" "}
                            gözlem tarihi için{" "}
                            <span className="font-medium text-foreground">
                              {formatInteger(
                                previewState.summary.preparedRecordCount
                              )}
                            </span>{" "}
                            kayıt üzerinde yalnızca gösterim amaçlı bir{" "}
                            <span className="font-medium text-foreground">
                              Tarihsel Demo
                            </span>{" "}
                            çalıştırması başlatacaktır. Demo sonuçları operasyonel
                            müdahale önerileri veya tahmin sonuç kaydı üretmez.
                          </>
                        ) : (
                          <>
                            Bu işlem,{" "}
                            <span className="font-medium text-foreground">
                              {previewState.summary.modelVersion}
                            </span>{" "}
                            model sürümü ve{" "}
                            <span className="font-medium text-foreground">
                              {formatIsoDateToDisplay(
                                previewState.summary.observationDate
                              )}
                            </span>{" "}
                            gözlem tarihi için{" "}
                            <span className="font-medium text-foreground">
                              {formatInteger(
                                previewState.summary.preparedRecordCount
                              )}
                            </span>{" "}
                            hazırlanmış kayıt (
                            {formatInteger(
                              previewState.summary.eligibleSubscriptions
                            )}{" "}
                            uygun abonelik) üzerinde senkron bir tarihsel
                            simülasyon çalıştıracaktır. İşlem tamamlanana kadar
                            lütfen bekleyin.
                          </>
                        )
                      ) : null}
                    </AlertDialogDescription>
                  </AlertDialogHeader>

                  <AlertDialogFooter>
                    <AlertDialogClose
                      disabled={isSimulating}
                      render={
                        <Button
                          type="button"
                          variant="outline"
                          size="default"
                        />
                      }
                    >
                      İptal
                    </AlertDialogClose>
                    <Button
                      type="button"
                      variant="default"
                      size="default"
                      disabled={isSimulating}
                      onClick={() => {
                        void handleConfirmSimulation();
                      }}
                    >
                      <Play className="size-4" aria-hidden="true" />
                      <span>
                        {isDemoPreview
                          ? "Evet, Demoyu Başlat"
                          : "Evet, Simülasyonu Başlat"}
                      </span>
                    </Button>
                  </AlertDialogFooter>
                </AlertDialogContent>
              </AlertDialog>
            ) : null}
          </>
        }
      />

      {!canWrite ? (
        <ReadOnlyAccessNotice
          variant="inline"
          message="Bu çalışma alanında salt okunur erişiminiz var. Tarihsel kohort önizlemesini ve çalıştırma geçmişini görüntüleyebilirsiniz ancak yeni tarihsel simülasyon veya demo başlatamazsınız."
        />
      ) : null}

      <div
        role="note"
        aria-label="Tahmin çalıştırması kapsam açıklaması"
        className="flex items-start gap-3 rounded-lg border bg-muted/40 px-4 py-3 text-xs leading-relaxed text-muted-foreground"
      >
        <Info className="mt-0.5 size-4 shrink-0 text-foreground/70" aria-hidden="true" />
        <div className="space-y-1">
          <p className="font-medium text-foreground">
            Çalıştırma Türleri: Tarihsel Simülasyon ve Tarihsel Demo (Prospektif Skorlama Değildir)
          </p>
          <p>
            <strong>Tarihsel Simülasyon</strong>, aktif ve yönetişim onaylı modelin
            belirtilen gözlem tarihindeki (<em>T0</em>) geçmiş abonelik kohortunu
            geriye dönük skorlar; Top-K müdahale önerileri ve gerçekleşme kaydı
            desteklenir. <strong>Tarihsel Demo</strong> ise yalnızca deneysel
            prototip model adayı ile gösterim amaçlı çalışır ve operasyonel
            müdahale üretmez. Her iki mod da güncel canlı portföyünüz için
            ileriye dönük (prospektif) tahmin çalıştırması değildir.
          </p>
        </div>
      </div>

      {isDemoPreview ? (
        <div
          role="status"
          className="flex items-start gap-3 rounded-lg border border-amber-300 bg-amber-50/80 px-4 py-3 text-sm text-amber-950"
        >
          <Info
            className="mt-0.5 size-4 shrink-0 text-amber-700"
            aria-hidden="true"
          />
          <div className="space-y-0.5">
            <p className="font-medium">
              Tarihsel Prototip Demo Modu (Üretim Doğrulamasız)
            </p>
            <p className="text-xs leading-relaxed text-amber-900">
              Bu önizleme, üretim için doğrulanmamış pasif bir tarihsel prototip
              model adayını kullanır. Demo çalıştırmalarının skorları
              incelenebilir; ancak operasyonel müdahale önerileri veya gerçek
              tahmin sonuç kayıtları oluşturulamaz.
            </p>
          </div>
        </div>
      ) : null}

      {isSimulating ? (
        <div
          role="status"
          aria-live="polite"
          className="flex items-start gap-3 rounded-lg border border-blue-200 bg-blue-50 px-4 py-3 text-sm text-blue-950"
        >
          <Loader2
            className="mt-0.5 size-4 shrink-0 animate-spin text-blue-700"
            aria-hidden="true"
          />
          <div className="space-y-0.5">
            <p className="font-medium">
              {isDemoPreview
                ? "Tarihsel prototip demo çalıştırılıyor"
                : "Tarihsel simülasyon çalıştırılıyor"}
            </p>
            <p className="text-xs leading-relaxed text-blue-900/90">
              Model çıkarımı sunucu tarafında senkron olarak yürütülüyor.
              Lütfen işlem tamamlanana kadar sayfayı kapatmayın ve aynı işlemi
              tekrar başlatmayın.
            </p>
          </div>
        </div>
      ) : null}

      {simulationFeedback ? (
        simulationFeedback.kind === "completed" ? (
          <div
            role="status"
            aria-live="polite"
            className="flex items-start gap-2.5 rounded-lg border border-emerald-200 bg-emerald-50 px-4 py-3 text-sm text-emerald-900"
          >
            <CheckCircle2
              className="mt-0.5 size-4 shrink-0 text-emerald-700"
              aria-hidden="true"
            />
            <p className="leading-snug">{simulationFeedback.message}</p>
          </div>
        ) : simulationFeedback.kind === "failed" ? (
          <div
            role="alert"
            aria-live="assertive"
            className="flex items-start gap-2.5 rounded-lg border border-destructive/30 bg-destructive/10 px-4 py-3 text-sm text-destructive"
          >
            <AlertCircle
              className="mt-0.5 size-4 shrink-0"
              aria-hidden="true"
            />
            <div className="space-y-1">
              <p className="font-medium leading-snug">
                {simulationFeedback.message}
              </p>
              {simulationFeedback.detail ? (
                <p className="text-xs leading-relaxed text-destructive/90">
                  {simulationFeedback.detail}
                </p>
              ) : null}
            </div>
          </div>
        ) : simulationFeedback.kind === "running" ? (
          <div
            role="status"
            aria-live="polite"
            className="flex items-start gap-2.5 rounded-lg border border-blue-200 bg-blue-50 px-4 py-3 text-sm text-blue-950"
          >
            <Info
              className="mt-0.5 size-4 shrink-0 text-blue-700"
              aria-hidden="true"
            />
            <p className="leading-snug">{simulationFeedback.message}</p>
          </div>
        ) : simulationFeedback.kind === "warning" ? (
          <div
            role="alert"
            aria-live="assertive"
            className="flex items-start gap-2.5 rounded-lg border border-amber-300 bg-amber-50 px-4 py-3 text-sm text-amber-950"
          >
            <AlertTriangle
              className="mt-0.5 size-4 shrink-0 text-amber-700"
              aria-hidden="true"
            />
            <p className="leading-snug">{simulationFeedback.message}</p>
          </div>
        ) : (
          <div
            role="alert"
            aria-live="assertive"
            className="flex items-start gap-2.5 rounded-lg border border-destructive/30 bg-destructive/10 px-4 py-3 text-sm text-destructive"
          >
            <AlertCircle
              className="mt-0.5 size-4 shrink-0"
              aria-hidden="true"
            />
            <p className="leading-snug">{simulationFeedback.message}</p>
          </div>
        )
      ) : null}

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div>
              <CardTitle className="text-base font-semibold">
                {isDemoPreview
                  ? "Tarihsel Prototip Demo Kohort Önizlemesi"
                  : "Tarihsel Kohort Önizlemesi"}
              </CardTitle>
              <CardDescription>
                {isDemoPreview
                  ? "Pasif tarihsel prototip demo adayı için değerlendirilecek abonelik kohortunun özeti."
                  : "Aktif ve doğrulanmış model sürümü için bir sonraki tarihsel simülasyonda değerlendirilecek abonelik kohortunun özeti."}
              </CardDescription>
            </div>
            {previewState.status === "ready" ? (
              isDemoPreview ? (
                <StatusBadge
                  label="Tarihsel Prototip Demo"
                  tone="warning"
                  showDot
                />
              ) : (
                <StatusBadge label="Önizleme Hazır" tone="success" showDot />
              )
            ) : previewState.status === "unavailable" ? (
              <StatusBadge
                label={
                  previewState.kind === "multiple-active-models" ||
                  previewState.kind === "multiple-demo-candidates"
                    ? "Model Çakışması"
                    : previewState.kind === "active-model-not-validated"
                      ? "Model Doğrulanmamış"
                      : "Uygun Model Yok"
                }
                tone={
                  previewState.kind === "multiple-active-models" ||
                  previewState.kind === "multiple-demo-candidates"
                    ? "danger"
                    : "warning"
                }
                showDot
              />
            ) : null}
          </div>
        </CardHeader>

        <CardContent className="pt-4">
          {previewState.status === "loading" ? (
            <div
              aria-busy="true"
              aria-label="Tarihsel kohort önizlemesi yükleniyor"
              className="grid grid-cols-1 gap-4 sm:grid-cols-2 lg:grid-cols-4"
            >
              {Array.from({ length: 8 }).map((_, index) => (
                <div
                  key={index}
                  className="space-y-2 rounded-lg border border-border/60 bg-muted/20 p-3.5"
                >
                  <Skeleton className="h-3.5 w-28 rounded" />
                  <Skeleton className="h-6 w-20 rounded" />
                </div>
              ))}
            </div>
          ) : previewState.status === "ready" ? (
            <dl className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
              <div className="rounded-lg border border-border/60 bg-muted/20 p-3.5">
                <dt className="text-xs font-medium text-muted-foreground">
                  Model Sürümü
                </dt>
                <dd className="mt-1 flex flex-wrap items-center gap-2 font-mono text-sm font-semibold text-foreground">
                  <span>{previewState.summary.modelVersion}</span>
                  <StatusBadge
                    label={
                      getModelValidationStatusMeta(
                        previewState.summary.validationStatus
                      ).label
                    }
                    tone={
                      getModelValidationStatusMeta(
                        previewState.summary.validationStatus
                      ).tone
                    }
                  />
                </dd>
              </div>

              <div className="rounded-lg border border-border/60 bg-muted/20 p-3.5">
                <dt className="text-xs font-medium text-muted-foreground">
                  Gözlem Tarihi
                </dt>
                <dd className="mt-1 text-sm font-semibold tabular-nums text-foreground">
                  {formatIsoDateToDisplay(previewState.summary.observationDate)}
                </dd>
              </div>

              <div className="rounded-lg border border-border/60 bg-muted/20 p-3.5">
                <dt className="text-xs font-medium text-muted-foreground">
                  Veri Seti Kesim Tarihi
                </dt>
                <dd className="mt-1 text-sm font-semibold tabular-nums text-foreground">
                  {formatIsoDateToDisplay(
                    previewState.summary.datasetCutoffDate
                  )}
                </dd>
              </div>

              <div className="rounded-lg border border-border/60 bg-muted/20 p-3.5">
                <dt className="text-xs font-medium text-muted-foreground">
                  Tahmin İçin Hazırlanan Kayıt
                </dt>
                <dd className="mt-1 text-sm font-semibold tabular-nums text-foreground">
                  {formatInteger(previewState.summary.preparedRecordCount)}
                </dd>
              </div>

              <div className="rounded-lg border border-border/60 bg-muted/20 p-3.5">
                <dt className="text-xs font-medium text-muted-foreground">
                  Toplam Abonelik
                </dt>
                <dd className="mt-1 text-sm font-semibold tabular-nums text-foreground">
                  {formatInteger(previewState.summary.totalSubscriptions)}
                </dd>
              </div>

              <div className="rounded-lg border border-border/60 bg-muted/20 p-3.5">
                <dt className="text-xs font-medium text-muted-foreground">
                  Tahmine Uygun Abonelik
                </dt>
                <dd className="mt-1 text-sm font-semibold tabular-nums text-foreground">
                  {formatInteger(previewState.summary.eligibleSubscriptions)}
                </dd>
              </div>

              <div className="rounded-lg border border-border/60 bg-muted/20 p-3.5">
                <dt className="text-xs font-medium text-muted-foreground">
                  Gözlem Tarihinden Sonra Başlayan
                </dt>
                <dd className="mt-1 text-sm font-semibold tabular-nums text-foreground">
                  {formatInteger(
                    previewState.summary.excludedStartedAfterObservationDate
                  )}
                </dd>
              </div>

              <div className="rounded-lg border border-border/60 bg-muted/20 p-3.5">
                <dt className="text-xs font-medium text-muted-foreground">
                  Gözlem Tarihinde/Öncesinde Sona Eren
                </dt>
                <dd className="mt-1 text-sm font-semibold tabular-nums text-foreground">
                  {formatInteger(
                    previewState.summary.excludedEndedOnOrBeforeObservationDate
                  )}
                </dd>
              </div>
            </dl>
          ) : previewState.status === "unavailable" ? (
            <div className="flex flex-col items-start gap-3 rounded-lg border border-amber-200 bg-amber-50/70 p-4 sm:flex-row sm:items-center sm:justify-between">
              <div className="flex items-start gap-3">
                <AlertTriangle
                  className="mt-0.5 size-4 shrink-0 text-amber-700"
                  aria-hidden="true"
                />
                <div className="space-y-1">
                  <p className="text-sm font-medium text-amber-950">
                    {previewState.kind === "multiple-active-models"
                      ? "Birden fazla aktif model sürümü bulundu"
                      : previewState.kind === "multiple-demo-candidates"
                        ? "Birden fazla tarihsel demo adayı bulundu"
                        : previewState.kind === "active-model-not-validated"
                          ? "Aktif model henüz üretim doğrulamasından geçmemiş"
                          : "Uygun model sürümü bulunamadı"}
                  </p>
                  <p
                    role="alert"
                    className="text-xs leading-relaxed text-amber-900"
                  >
                    {previewState.message}
                  </p>
                </div>
              </div>
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={handleRetryPreview}
              >
                <RefreshCw className="size-3.5" aria-hidden="true" />
                <span>Tekrar Kontrol Et</span>
              </Button>
            </div>
          ) : previewState.status === "forbidden" ? (
            <div className="flex items-start gap-3 rounded-lg border border-border bg-muted/30 p-4">
              <ShieldAlert
                className="mt-0.5 size-4 shrink-0 text-muted-foreground"
                aria-hidden="true"
              />
              <p role="alert" className="text-sm text-muted-foreground">
                {previewState.message}
              </p>
            </div>
          ) : (
            <div className="flex flex-col items-start gap-3 rounded-lg border border-destructive/30 bg-destructive/5 p-4 sm:flex-row sm:items-center sm:justify-between">
              <div className="flex items-start gap-3">
                <AlertCircle
                  className="mt-0.5 size-4 shrink-0 text-destructive"
                  aria-hidden="true"
                />
                <p role="alert" className="text-sm text-foreground">
                  {previewState.message}
                </p>
              </div>
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={handleRetryPreview}
              >
                <RefreshCw className="size-3.5" aria-hidden="true" />
                <span>Tekrar Dene</span>
              </Button>
            </div>
          )}
        </CardContent>
      </Card>

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div>
              <CardTitle className="text-base font-semibold">
                Çalıştırma Geçmişi
              </CardTitle>
              <CardDescription>
                En son oluşturulan kayıttan geriye doğru sıralanan tahmin
                çalıştırmaları.
              </CardDescription>
            </div>
            {hasAppliedFilter ? (
              <StatusBadge label="Filtre Aktif" tone="info" showDot />
            ) : null}
          </div>
        </CardHeader>

        <CardContent className="space-y-4 pt-4">
          <form
            onSubmit={handleFilterSubmit}
            className="flex flex-col gap-3 sm:flex-row sm:items-end"
          >
            <div className="w-full space-y-1.5 sm:max-w-xs">
              <label
                htmlFor="prediction-run-status-filter"
                className="block text-xs font-medium text-foreground"
              >
                Durum
              </label>
              <select
                id="prediction-run-status-filter"
                name="status"
                value={statusFilterInput}
                onChange={(event) => setStatusFilterInput(event.target.value)}
                disabled={isListLoading}
                className="flex h-9 w-full rounded-md border border-input bg-transparent px-3 py-1 text-sm shadow-2xs transition-colors focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none disabled:cursor-not-allowed disabled:opacity-50"
              >
                {PREDICTION_RUN_STATUS_FILTER_OPTIONS.map((option) => (
                  <option key={option.value || "all"} value={option.value}>
                    {option.label}
                  </option>
                ))}
              </select>
            </div>

            <div className="flex flex-wrap items-center gap-2">
              <Button type="submit" size="sm" disabled={isListLoading}>
                <Filter className="size-3.5" aria-hidden="true" />
                <span>Filtrele</span>
              </Button>
              <Button
                type="button"
                variant="outline"
                size="sm"
                disabled={
                  isListLoading || (!hasAppliedFilter && !statusFilterInput)
                }
                onClick={handleClearFilter}
              >
                <RotateCcw className="size-3.5" aria-hidden="true" />
                <span>Filtreyi Temizle</span>
              </Button>
            </div>
          </form>

          {listStatus === "loading" ? (
            <div
              aria-busy="true"
              aria-label="Tahmin çalıştırmaları yükleniyor"
              className="space-y-2.5"
            >
              <Skeleton className="h-10 w-full rounded-md" />
              <Skeleton className="h-12 w-full rounded-md" />
              <Skeleton className="h-12 w-full rounded-md" />
              <Skeleton className="h-12 w-full rounded-md" />
              <Skeleton className="h-12 w-full rounded-md" />
            </div>
          ) : listStatus === "error" ? (
            <div className="flex flex-col items-center justify-center rounded-lg border border-border/60 px-6 py-12 text-center">
              <div className="flex size-10 items-center justify-center rounded-lg bg-destructive/10 text-destructive">
                <AlertCircle className="size-5" aria-hidden="true" />
              </div>
              <p
                role="alert"
                className="mt-3 max-w-md text-sm font-medium text-foreground"
              >
                {listErrorMessage ??
                  "Tahmin çalıştırmaları yüklenirken bir hata oluştu."}
              </p>
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="mt-4"
                onClick={() => refreshRunsList(false)}
              >
                <RefreshCw className="size-3.5" aria-hidden="true" />
                <span>Tekrar Dene</span>
              </Button>
            </div>
          ) : items.length === 0 ? (
            <div className="flex flex-col items-center justify-center rounded-lg border border-border/60 px-6 py-12 text-center">
              <div className="flex size-11 items-center justify-center rounded-xl bg-muted text-muted-foreground ring-1 ring-border">
                <Activity className="size-5" aria-hidden="true" />
              </div>
              <h3 className="mt-3 text-sm font-semibold text-foreground">
                {hasAppliedFilter
                  ? "Seçilen duruma uygun çalıştırma bulunamadı"
                  : "Henüz tahmin çalıştırması bulunmuyor"}
              </h3>
              <p className="mt-1 max-w-md text-xs leading-relaxed text-muted-foreground">
                {hasAppliedFilter
                  ? "Durum filtresini temizleyerek tüm tahmin çalıştırmalarını görüntüleyebilirsiniz."
                  : canWrite
                    ? "Aktif model ve kohort hazırsa yukarıdaki Tarihsel Simülasyon Başlat düğmesiyle ilk çalıştırmayı oluşturabilirsiniz."
                    : "Bu çalışma alanında henüz kayıtlı bir tahmin çalıştırması bulunmuyor."}
              </p>
              {hasAppliedFilter ? (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  className="mt-4"
                  onClick={handleClearFilter}
                >
                  <RotateCcw className="size-3.5" aria-hidden="true" />
                  <span>Filtreyi Temizle</span>
                </Button>
              ) : null}
            </div>
          ) : (
            <div className="space-y-4">
              <Table>
                <TableHeader>
                  <TableRow className="bg-muted/35 hover:bg-muted/35">
                    <TableHead>Oluşturulma Zamanı</TableHead>
                    <TableHead>Model Sürümü</TableHead>
                    <TableHead>Model Doğrulama</TableHead>
                    <TableHead>Model Adı</TableHead>
                    <TableHead>Çalıştırma Türü</TableHead>
                    <TableHead>Gözlem Tarihi</TableHead>
                    <TableHead>Durum</TableHead>
                    <TableHead className="text-right">
                      Tahmin Edilen Kayıt
                    </TableHead>
                    <TableHead className="text-right">Detay</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {items.map((run) => {
                    const statusMeta = getPredictionRunStatusMeta(run.status);
                    const validationMeta = getModelValidationStatusMeta(
                      run.modelVersion.validationStatus
                    );

                    return (
                      <TableRow key={run.id}>
                        <TableCell className="whitespace-nowrap text-xs text-muted-foreground">
                          <span className="inline-flex items-center gap-1.5 tabular-nums">
                            <Clock
                              className="size-3.5 shrink-0 text-muted-foreground/70"
                              aria-hidden="true"
                            />
                            {formatDateTimeToDisplay(run.createdAt)}
                          </span>
                        </TableCell>
                        <TableCell className="font-mono text-xs font-medium text-foreground">
                          <Link
                            href={`/prediction-runs/${run.id}`}
                            className="underline-offset-4 hover:underline"
                          >
                            {run.modelVersion.version}
                          </Link>
                        </TableCell>
                        <TableCell>
                          <StatusBadge
                            label={validationMeta.label}
                            tone={validationMeta.tone}
                          />
                        </TableCell>
                        <TableCell className="max-w-[220px] truncate text-sm text-foreground">
                          {run.modelVersion.modelName}
                        </TableCell>
                        <TableCell className="text-sm text-foreground">
                          {formatPredictionRunType(run.runType)}
                        </TableCell>
                        <TableCell className="whitespace-nowrap text-sm tabular-nums text-foreground">
                          {formatIsoDateToDisplay(run.observationDate)}
                        </TableCell>
                        <TableCell>
                          <StatusBadge
                            label={statusMeta.label}
                            tone={statusMeta.tone}
                            showDot
                          />
                        </TableCell>
                        <TableCell className="text-right font-medium tabular-nums text-foreground">
                          {formatInteger(run.totalScored)}
                        </TableCell>
                        <TableCell className="text-right">
                          <Link
                            href={`/prediction-runs/${run.id}`}
                            className="inline-flex items-center gap-1 text-xs font-medium text-primary underline-offset-4 hover:underline"
                          >
                            Detay
                            <ChevronRight
                              className="size-3.5"
                              aria-hidden="true"
                            />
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
                  çalıştırma • Sayfa{" "}
                  <span className="font-medium text-foreground">{page}</span> /{" "}
                  <span className="font-medium text-foreground">
                    {Math.max(totalPages, 1)}
                  </span>
                </p>

                <div className="flex items-center gap-2">
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    disabled={isPrevDisabled}
                    onClick={() => handlePageChange(page - 1)}
                    aria-label="Önceki sayfa"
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
                    aria-label="Sonraki sayfa"
                  >
                    <span>Sonraki</span>
                    <ChevronRight className="size-3.5" aria-hidden="true" />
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
