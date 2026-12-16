"use client";

import * as React from "react";
import {
  AlertCircle,
  AlertTriangle,
  ChevronLeft,
  ChevronRight,
  Info,
  Layers,
  RefreshCw,
  ShieldCheck,
} from "lucide-react";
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
import { StatusBadge } from "@/components/shared/status-badge";
import {
  fetchModelVersionByIdRequest,
  fetchModelVersionsRequest,
  formatDateTimeToDisplay,
  formatIsoDateToDisplay,
  getModelGovernanceStatusMeta,
  isPrototypeModelVersion,
  MODEL_ACTIVE_FILTER_OPTIONS,
} from "@/features/model-versions/lib/model-version-api";
import { isAbortError } from "@/features/prediction-runs/lib/prediction-run-api";
import { cn } from "@/lib/utils";
import type {
  ModelVersionDto,
  PagedModelVersionsResponse,
} from "@/types/model-version";
import { useRouter } from "next/navigation";

const DEFAULT_PAGE_SIZE = 20;

type ListState =
  | { status: "loading" }
  | { status: "ready"; data: PagedModelVersionsResponse }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

type DetailState =
  | { status: "idle" }
  | { status: "loading"; modelId: string }
  | { status: "ready"; model: ModelVersionDto }
  | { status: "error"; modelId: string; message: string };

export function ModelVersionsWorkspace() {
  const router = useRouter();

  const [page, setPage] = React.useState(1);
  const [activeFilter, setActiveFilter] = React.useState<"" | "true" | "false">(
    ""
  );
  const [reloadKey, setReloadKey] = React.useState(0);
  const [listState, setListState] = React.useState<ListState>({
    status: "loading",
  });

  const [selectedModelId, setSelectedModelId] = React.useState<string | null>(
    null
  );
  const selectedModelIdRef = React.useRef<string | null>(null);
  React.useEffect(() => {
    selectedModelIdRef.current = selectedModelId;
  }, [selectedModelId]);
  const [detailReloadKey, setDetailReloadKey] = React.useState(0);
  const [detailState, setDetailState] = React.useState<DetailState>({
    status: "idle",
  });

  React.useEffect(() => {
    const controller = new AbortController();

    fetchModelVersionsRequest(
      {
        page,
        pageSize: DEFAULT_PAGE_SIZE,
        isActive:
          activeFilter === ""
            ? undefined
            : activeFilter === "true",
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
          setListState({ status: "forbidden", message: result.message });
          return;
        }

        if (result.status === "error") {
          setListState({ status: "error", message: result.message });
          return;
        }

        setListState({ status: "ready", data: result.data });

        const items = result.data.items;
        const currentSelectedId = selectedModelIdRef.current;
        const nextSelectedId =
          currentSelectedId && items.some((item) => item.id === currentSelectedId)
            ? currentSelectedId
            : (items.find((item) => item.isActive)?.id ?? items[0]?.id ?? null);

        if (nextSelectedId !== currentSelectedId) {
          if (nextSelectedId) {
            setDetailState({ status: "loading", modelId: nextSelectedId });
          } else {
            setDetailState({ status: "idle" });
          }
          setSelectedModelId(nextSelectedId);
        }
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }
        setListState({
          status: "error",
          message: "Model sürümleri yüklenirken beklenmeyen bir hata oluştu.",
        });
      });

    return () => controller.abort();
  }, [activeFilter, page, reloadKey, router]);

  React.useEffect(() => {
    if (!selectedModelId) {
      return;
    }

    const controller = new AbortController();

    fetchModelVersionByIdRequest(selectedModelId, controller.signal)
      .then((result) => {
        if (controller.signal.aborted) {
          return;
        }

        if (result.status === "unauthorized") {
          router.replace("/login");
          router.refresh();
          return;
        }

        if (result.status === "ok") {
          setDetailState({ status: "ready", model: result.data });
          return;
        }

        setDetailState({
          status: "error",
          modelId: selectedModelId,
          message: result.message,
        });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }
        setDetailState({
          status: "error",
          modelId: selectedModelId,
          message: "Model sürümü detayı alınırken beklenmeyen bir hata oluştu.",
        });
      });

    return () => controller.abort();
  }, [selectedModelId, detailReloadKey, router]);

  const totalCount =
    listState.status === "ready" ? listState.data.totalCount : 0;
  const totalPages = Math.max(1, Math.ceil(totalCount / DEFAULT_PAGE_SIZE));

  function handleRefreshList() {
    setListState({ status: "loading" });
    setReloadKey((k) => k + 1);
  }

  function handleFilterChange(nextFilter: "" | "true" | "false") {
    setListState({ status: "loading" });
    setActiveFilter(nextFilter);
    setPage(1);
  }

  function handlePageChange(nextPage: number) {
    setListState({ status: "loading" });
    setPage(nextPage);
  }

  function handleSelectModel(modelId: string) {
    if (modelId === selectedModelId && detailState.status === "ready") {
      return;
    }

    setDetailState({ status: "loading", modelId });
    setSelectedModelId(modelId);
  }

  function handleRetryDetail() {
    if (!selectedModelId) {
      return;
    }

    setDetailState({ status: "loading", modelId: selectedModelId });
    setDetailReloadKey((k) => k + 1);
  }

  return (
    <div className="space-y-6">
      <PageHeader
        title="Model Sürümleri"
        description="Kayıtlı kayıp tahmini model sürümlerini, aktiflik durumlarını, yönetişim etiketlerini ve gözlem/kesim tarihlerini salt okunur olarak inceleyin."
        actions={
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={handleRefreshList}
            disabled={listState.status === "loading"}
          >
            <RefreshCw
              className={cn(
                "size-3.5",
                listState.status === "loading" && "animate-spin"
              )}
              aria-hidden="true"
            />
            Listeyi Yenile
          </Button>
        }
      />

      {/* Governance vs Scientific Acceptance Disclaimer */}
      <Card className="border-amber-200/80 bg-amber-50/70">
        <CardHeader className="pb-2">
          <div className="flex items-start gap-2.5">
            <AlertTriangle
              className="mt-0.5 size-5 shrink-0 text-amber-700"
              aria-hidden="true"
            />
            <div className="space-y-1">
              <CardTitle className="text-sm font-semibold text-amber-950">
                Yönetişim Durumu ve Deneysel Prototip Kabul Bildirimi
              </CardTitle>
              <CardDescription className="text-xs leading-relaxed text-amber-900">
                Kayıt defterindeki <strong>&quot;validated&quot;</strong> yönetişim durumu,
                yalnızca sürümün sistem içi terfi iş akışı açısından uygun işaretlendiğini
                gösterir; <strong>bağımsız zamansal doğrulama veya üretim kabulü anlamına gelmez</strong>.
              </CardDescription>
            </div>
          </div>
        </CardHeader>
        <CardContent className="space-y-2 pt-0 text-xs leading-relaxed text-amber-950/90">
          <p>
            Mevcut <strong>1.0.0-prototype</strong> adayı <strong>deneysel bir prototiptir</strong>.
            Hesap-ayrık zamansal geri test (account-disjoint temporal backtest) değerlendirmesinde:
            Average Precision ≈ <strong>0.1952</strong> (dummy baz oran <strong>0.1817</strong>),
            ROC-AUC ≈ <strong>0.4927</strong> (dummy <strong>0.5000</strong>) ve kalibrasyonsuz Brier
            skoru ≈ <strong>0.1630</strong> (dummy <strong>0.1488</strong>) ölçülmüştür.
          </p>
          <p>
            Bu sonuçlar üretim hazırlığını doğrulamaz; mevcut model çıktıları güvenilir üretim
            müşteri kaybı kararları olarak değerlendirilmemelidir.
          </p>
        </CardContent>
      </Card>

      {/* Catalog List Card */}
      <Card>
        <CardHeader className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
          <div>
            <CardTitle className="text-base">Kayıtlı Model Kataloğu</CardTitle>
            <CardDescription>
              Global model kayıt defterindeki sürümler. Terfi işlemleri yalnızca
              operasyonel CLI (<code className="text-xs">ChurnIntelligence.ModelGovernance</code>)
              üzerinden yürütülür.
            </CardDescription>
          </div>
          <div className="flex items-center gap-2">
            <label
              htmlFor="model-active-filter"
              className="text-xs font-medium text-muted-foreground"
            >
              Durum:
            </label>
            <select
              id="model-active-filter"
              value={activeFilter}
              onChange={(event) =>
                handleFilterChange(
                  event.target.value as "" | "true" | "false"
                )
              }
              className="h-8 rounded-md border border-input bg-background px-2.5 text-xs focus:outline-none focus:ring-2 focus:ring-ring"
            >
              {MODEL_ACTIVE_FILTER_OPTIONS.map((opt) => (
                <option key={opt.value} value={opt.value}>
                  {opt.label}
                </option>
              ))}
            </select>
          </div>
        </CardHeader>

        <CardContent>
          {listState.status === "loading" && (
            <div className="space-y-3" aria-label="Model sürümleri yükleniyor">
              <Skeleton className="h-10 w-full" />
              <Skeleton className="h-12 w-full" />
              <Skeleton className="h-12 w-full" />
            </div>
          )}

          {listState.status === "forbidden" && (
            <div className="flex items-start gap-2.5 rounded-lg border border-red-200 bg-red-50/70 p-4 text-sm text-red-900">
              <AlertCircle className="mt-0.5 size-4 shrink-0" aria-hidden="true" />
              <div>{listState.message}</div>
            </div>
          )}

          {listState.status === "error" && (
            <div className="flex flex-col gap-3 rounded-lg border border-red-200 bg-red-50/70 p-4 text-sm text-red-900 sm:flex-row sm:items-center sm:justify-between">
              <div className="flex items-start gap-2.5">
                <AlertCircle className="mt-0.5 size-4 shrink-0" aria-hidden="true" />
                <span>{listState.message}</span>
              </div>
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={handleRefreshList}
              >
                Tekrar Dene
              </Button>
            </div>
          )}

          {listState.status === "ready" && listState.data.items.length === 0 && (
            <div className="flex flex-col items-center justify-center rounded-lg border border-dashed py-10 text-center">
              <Layers
                className="mb-2 size-8 text-muted-foreground"
                aria-hidden="true"
              />
              <p className="text-sm font-medium text-foreground">
                Kayıtlı model sürümü bulunamadı
              </p>
              <p className="mt-1 max-w-md text-xs text-muted-foreground">
                Seçilen filtreye uygun model sürümü yok veya veritabanına henüz
                model kaydı eklenmemiş.
              </p>
            </div>
          )}

          {listState.status === "ready" && listState.data.items.length > 0 && (
            <div className="space-y-4">
              <div className="overflow-x-auto">
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Model / Sürüm</TableHead>
                      <TableHead>Aktiflik</TableHead>
                      <TableHead>Yönetişim Durumu</TableHead>
                      <TableHead>Hedef</TableHead>
                      <TableHead>Konfigürasyon</TableHead>
                      <TableHead>Kalibrasyon</TableHead>
                      <TableHead>Gözlem Tarihi</TableHead>
                      <TableHead>Kesim Tarihi</TableHead>
                      <TableHead className="text-right">İncele</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {listState.data.items.map((model) => {
                      const govMeta = getModelGovernanceStatusMeta(
                        model.validationStatus
                      );
                      const isSelected = selectedModelId === model.id;
                      const isProto = isPrototypeModelVersion(model);

                      return (
                        <TableRow
                          key={model.id}
                          data-state={isSelected ? "selected" : undefined}
                          className={cn(
                            isSelected && "bg-muted/60"
                          )}
                        >
                          <TableCell>
                            <div className="font-medium text-foreground">
                              {model.modelName}
                            </div>
                            <div className="flex flex-wrap items-center gap-1.5 text-xs text-muted-foreground">
                              <span>v{model.version}</span>
                              {isProto && (
                                <span className="rounded bg-amber-100 px-1.5 py-0.5 text-[10px] font-medium text-amber-900">
                                  Prototip
                                </span>
                              )}
                            </div>
                          </TableCell>
                          <TableCell>
                            <StatusBadge
                              tone={model.isActive ? "success" : "neutral"}
                              label={model.isActive ? "Aktif" : "Pasif"}
                              showDot={model.isActive}
                            />
                          </TableCell>
                          <TableCell>
                            <StatusBadge
                              tone={govMeta.tone}
                              label={govMeta.label}
                            />
                          </TableCell>
                          <TableCell className="font-mono text-xs">
                            {model.targetName}
                          </TableCell>
                          <TableCell className="font-mono text-xs">
                            {model.configurationKey}
                          </TableCell>
                          <TableCell className="text-xs">
                            {model.calibrationMethod}
                          </TableCell>
                          <TableCell className="text-xs">
                            {formatIsoDateToDisplay(model.observationDate)}
                          </TableCell>
                          <TableCell className="text-xs">
                            {formatIsoDateToDisplay(model.datasetCutoffDate)}
                          </TableCell>
                          <TableCell className="text-right">
                            <Button
                              type="button"
                              variant={isSelected ? "secondary" : "ghost"}
                              size="sm"
                              onClick={() => handleSelectModel(model.id)}
                            >
                              {isSelected ? "Seçili" : "Detay"}
                            </Button>
                          </TableCell>
                        </TableRow>
                      );
                    })}
                  </TableBody>
                </Table>
              </div>

              {totalPages > 1 && (
                <div className="flex items-center justify-between border-t pt-3 text-xs text-muted-foreground">
                  <span>
                    Toplam {totalCount} sürüm (Sayfa {page} / {totalPages})
                  </span>
                  <div className="flex items-center gap-2">
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      disabled={page <= 1}
                      onClick={() => handlePageChange(Math.max(1, page - 1))}
                    >
                      <ChevronLeft className="size-3.5" aria-hidden="true" />
                      Önceki
                    </Button>
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      disabled={page >= totalPages}
                      onClick={() =>
                        handlePageChange(Math.min(totalPages, page + 1))
                      }
                    >
                      Sonraki
                      <ChevronRight className="size-3.5" aria-hidden="true" />
                    </Button>
                  </div>
                </div>
              )}
            </div>
          )}
        </CardContent>
      </Card>

      {/* Selected Model Detail Card */}
      {selectedModelId && (
        <Card>
          <CardHeader>
            <div className="flex items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <ShieldCheck
                  className="size-4 text-muted-foreground"
                  aria-hidden="true"
                />
                <CardTitle className="text-base">Model Sürümü Detayı</CardTitle>
              </div>
              {detailState.status === "ready" && (
                <StatusBadge
                  tone={detailState.model.isActive ? "success" : "neutral"}
                  label={detailState.model.isActive ? "Aktif Model" : "Pasif Model"}
                  showDot={detailState.model.isActive}
                />
              )}
            </div>
            <CardDescription>
              Seçili kaydın backend API tarafından sunulan tüm yönetişim ve
              tarih meta verileri.
            </CardDescription>
          </CardHeader>

          <CardContent>
            {detailState.status === "loading" && (
              <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
                <Skeleton className="h-14 w-full" />
                <Skeleton className="h-14 w-full" />
                <Skeleton className="h-14 w-full" />
              </div>
            )}

            {detailState.status === "error" && (
              <div className="flex items-center justify-between gap-3 rounded-lg border border-red-200 bg-red-50/70 p-4 text-sm text-red-900">
                <span>{detailState.message}</span>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={handleRetryDetail}
                >
                  Tekrar Dene
                </Button>
              </div>
            )}

            {detailState.status === "ready" && (
              <div className="space-y-4">
                <dl className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
                  <div className="rounded-lg border p-3">
                    <dt className="text-xs text-muted-foreground">Sürüm / ID</dt>
                    <dd className="mt-1 font-medium text-sm">
                      {detailState.model.version}
                    </dd>
                    <dd className="mt-0.5 truncate font-mono text-[11px] text-muted-foreground">
                      {detailState.model.id}
                    </dd>
                  </div>
                  <div className="rounded-lg border p-3">
                    <dt className="text-xs text-muted-foreground">
                      Model ve Konfigürasyon
                    </dt>
                    <dd className="mt-1 text-sm font-medium">
                      {detailState.model.modelName}
                    </dd>
                    <dd className="mt-0.5 font-mono text-xs text-muted-foreground">
                      {detailState.model.configurationKey}
                    </dd>
                  </div>
                  <div className="rounded-lg border p-3">
                    <dt className="text-xs text-muted-foreground">
                      Hedef ve Kalibrasyon
                    </dt>
                    <dd className="mt-1 font-mono text-sm font-medium">
                      {detailState.model.targetName}
                    </dd>
                    <dd className="mt-0.5 text-xs text-muted-foreground">
                      Kalibrasyon: {detailState.model.calibrationMethod} •
                      Senaryo: {detailState.model.scenario}
                    </dd>
                  </div>
                  <div className="rounded-lg border p-3">
                    <dt className="text-xs text-muted-foreground">
                      Gözlem Tarihi (T0)
                    </dt>
                    <dd className="mt-1 text-sm font-medium">
                      {formatIsoDateToDisplay(detailState.model.observationDate)}
                    </dd>
                  </div>
                  <div className="rounded-lg border p-3">
                    <dt className="text-xs text-muted-foreground">
                      Veri Kesim Tarihi
                    </dt>
                    <dd className="mt-1 text-sm font-medium">
                      {formatIsoDateToDisplay(detailState.model.datasetCutoffDate)}
                    </dd>
                  </div>
                  <div className="rounded-lg border p-3">
                    <dt className="text-xs text-muted-foreground">
                      Kayıt Oluşturma Zamanı
                    </dt>
                    <dd className="mt-1 text-sm font-medium">
                      {formatDateTimeToDisplay(detailState.model.createdAt)}
                    </dd>
                  </div>
                </dl>

                <div className="rounded-lg border bg-muted/30 p-3.5 text-xs text-muted-foreground">
                  <div className="flex items-start gap-2">
                    <Info className="mt-0.5 size-4 shrink-0" aria-hidden="true" />
                    <div className="space-y-1">
                      <p className="font-medium text-foreground">
                        Yönetişim Durumu: {detailState.model.validationStatus}
                      </p>
                      <p>
                        {
                          getModelGovernanceStatusMeta(
                            detailState.model.validationStatus
                          ).description
                        }
                      </p>
                      <p>
                        Güvenlik ve kapsülleme politikası gereği iç artifact dosya
                        yolları, SHA-256 özeti, ham özellik şeması ve hiperparametre
                        ayrıntıları kiracı okuma API&apos;si üzerinden dışa açılmaz.
                      </p>
                    </div>
                  </div>
                </div>
              </div>
            )}
          </CardContent>
        </Card>
      )}
    </div>
  );
}
