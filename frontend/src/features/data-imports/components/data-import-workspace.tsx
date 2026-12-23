"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  AlertCircle,
  CheckCircle2,
  Download,
  FileSpreadsheet,
  Info,
  Loader2,
  Play,
  SearchCheck,
  Upload,
} from "lucide-react";
import {
  AlertDialog,
  AlertDialogClose,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Button, buttonVariants } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { Input } from "@/components/ui/input";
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
import { submitDataImportRequest } from "@/features/data-imports/lib/data-import-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import {
  MAX_CSV_ROWS_PER_FILE,
  validateSelectedImportFiles,
  type SelectedImportFiles,
} from "@/lib/validation/data-import-schemas";
import type { TenantDataImportReport } from "@/types/data-import";

function formatFileSize(bytes: number): string {
  if (bytes < 1024) {
    return `${bytes} B`;
  }
  if (bytes < 1024 * 1024) {
    return `${(bytes / 1024).toFixed(1)} KB`;
  }
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

interface FileSlotConfig {
  key: keyof SelectedImportFiles;
  label: string;
  fileNameHint: string;
  requiredColumns: string;
}

const FILE_SLOTS: readonly FileSlotConfig[] = [
  {
    key: "plansFile",
    label: "Plan Eşleştirme CSV",
    fileNameHint: "plans.csv",
    requiredColumns: "plan_id, plan_name",
  },
  {
    key: "accountsFile",
    label: "Hesaplar CSV",
    fileNameHint: "accounts.csv",
    requiredColumns:
      "account_id, created_at, region, segment, acquisition_channel",
  },
  {
    key: "subscriptionsFile",
    label: "Abonelikler CSV",
    fileNameHint: "subscriptions.csv",
    requiredColumns:
      "subscription_id, account_id, plan_id, started_at, ended_at, status, seats, mrr",
  },
];

export function DataImportWorkspace() {
  const router = useRouter();
  const { canWrite } = useTenantPermissions();

  const [files, setFiles] = React.useState<SelectedImportFiles>({
    plansFile: null,
    accountsFile: null,
    subscriptionsFile: null,
  });
  const [previewReport, setPreviewReport] =
    React.useState<TenantDataImportReport | null>(null);
  const [applyReport, setApplyReport] =
    React.useState<TenantDataImportReport | null>(null);
  const [errorMessage, setErrorMessage] = React.useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = React.useState(false);
  const [activeOperation, setActiveOperation] = React.useState<
    "preview" | "apply" | null
  >(null);
  const [confirmOpen, setConfirmOpen] = React.useState(false);

  const handleFileChange = (
    key: keyof SelectedImportFiles,
    file: File | null
  ) => {
    setFiles((prev) => ({ ...prev, [key]: file }));
    // Any change to selected files invalidates previous preview/apply reports and closes confirmation.
    setConfirmOpen(false);
    setPreviewReport(null);
    setApplyReport(null);
    setErrorMessage(null);
  };

  const handlePreview = async () => {
    if (!canWrite || isSubmitting) {
      return;
    }

    const validation = validateSelectedImportFiles(files);
    if (!validation.valid) {
      setErrorMessage(validation.error ?? "Seçilen dosyalar geçersiz.");
      return;
    }

    setErrorMessage(null);
    setApplyReport(null);
    setIsSubmitting(true);
    setActiveOperation("preview");

    try {
      const result = await submitDataImportRequest("preview", files);
      if (result.status === "unauthorized") {
        router.replace("/login");
        return;
      }

      if (result.status !== "ok") {
        setPreviewReport(null);
        setErrorMessage(result.message);
        return;
      }

      setPreviewReport(result.report);
    } finally {
      setIsSubmitting(false);
      setActiveOperation(null);
    }
  };

  const handleApplyConfirmed = async () => {
    if (!canWrite || isSubmitting) {
      return;
    }

    if (!previewReport) {
      setConfirmOpen(false);
      setErrorMessage(
        "Uygulama öncesinde seçili dosyalar için geçerli bir önizleme oluşturmanız gerekiyor."
      );
      return;
    }

    const validation = validateSelectedImportFiles(files);
    if (!validation.valid) {
      setConfirmOpen(false);
      setPreviewReport(null);
      setErrorMessage(validation.error ?? "Seçilen dosyalar geçersiz.");
      return;
    }

    // Invalidate the prior preview immediately so a failed or ambiguous apply cannot reuse it.
    setConfirmOpen(false);
    setPreviewReport(null);
    setErrorMessage(null);
    setIsSubmitting(true);
    setActiveOperation("apply");

    try {
      const result = await submitDataImportRequest("apply", files);
      if (result.status === "unauthorized") {
        router.replace("/login");
        return;
      }

      if (result.status !== "ok") {
        setErrorMessage(result.message);
        return;
      }

      setApplyReport(result.report);
    } finally {
      setIsSubmitting(false);
      setActiveOperation(null);
    }
  };

  const totalSelectedBytes =
    (files.plansFile?.size ?? 0) +
    (files.accountsFile?.size ?? 0) +
    (files.subscriptionsFile?.size ?? 0);

  const activeReport = applyReport ?? previewReport;

  return (
    <div className="space-y-6">
      <PageHeader
        title="Veri İçe Aktarma"
        description="Aktif çalışma alanına plans.csv, accounts.csv ve subscriptions.csv dosyalarını yükleyerek önizleyin ve atomik olarak içe aktarın."
      />

      <Card className="border-primary/20 bg-primary/[0.02] shadow-2xs">
        <CardHeader className="border-b border-border/60 pb-4">
          <div className="flex flex-wrap items-center gap-2">
            <Download className="size-4 text-primary" aria-hidden="true" />
            <CardTitle className="text-base font-semibold">
              Sergi / Hızlı Başlangıç Örnek Veri Seti (Sentetik)
            </CardTitle>
          </div>
          <CardDescription>
            Kişisel veri içermeyen sentetik B2B veri setini indirip kendi
            çalışma alanınıza aktarabilirsiniz. Tüm veriler yalnızca aktif
            çalışma alanınızda (tenant) saklanır.
          </CardDescription>
        </CardHeader>
        <CardContent className="space-y-4 pt-4">
          <div className="flex flex-wrap gap-2.5">
            <a
              href="/api/samples/plans.csv"
              download="plans.csv"
              className={buttonVariants({ variant: "outline", size: "sm" })}
            >
              <Download className="size-3.5" aria-hidden="true" />
              plans.csv (4 plan)
            </a>
            <a
              href="/api/samples/accounts.csv"
              download="accounts.csv"
              className={buttonVariants({ variant: "outline", size: "sm" })}
            >
              <Download className="size-3.5" aria-hidden="true" />
              accounts.csv (1.999 geçerli hesap)
            </a>
            <a
              href="/api/samples/subscriptions.csv"
              download="subscriptions.csv"
              className={buttonVariants({ variant: "outline", size: "sm" })}
            >
              <Download className="size-3.5" aria-hidden="true" />
              subscriptions.csv (1.999 geçerli abonelik)
            </a>
          </div>
          <ol className="list-decimal space-y-1 pl-5 text-xs text-muted-foreground">
            <li>Yukarıdaki üç örnek CSV dosyasını bilgisayarınıza indirin.</li>
            <li>
              Aşağıdaki ilgili alanlara <code>plans.csv</code>,{" "}
              <code>accounts.csv</code> ve <code>subscriptions.csv</code>{" "}
              dosyalarını seçin.
            </li>
            <li>
              Önce <strong>Önizle</strong>, ardından{" "}
              <strong>İçe Aktar</strong> adımıyla verileri kendi çalışma
              alanınıza kaydedin.
            </li>
            <li>
              <Link
                href="/prediction-runs"
                className="font-medium text-foreground underline-offset-4 hover:underline"
              >
                Tahmin Çalıştırmaları
              </Link>{" "}
              sayfasından <strong>Tarihsel Prototip Demo</strong> çalıştırmasını
              başlatın (<code>T0 = 2024-12-31</code>, 1.242 uygun abonelik).
            </li>
            <li>
              <Link
                href="/interventions"
                className="font-medium text-foreground underline-offset-4 hover:underline"
              >
                Müdahale Yönetimi
              </Link>{" "}
              ekranında tamamlanan demo çalıştırması için salt okunur Top-K
              öneri önizlemesini (%5, %10, %15, %20) inceleyin.
            </li>
          </ol>
        </CardContent>
      </Card>

      {!canWrite ? (
        <ReadOnlyAccessNotice message="Görüntüleyici (viewer) rolü CSV veri içe aktarma işlemi yapamaz. Veri yüklemek için sahip, yönetici veya analist rolü gereklidir." />
      ) : (
        <>
          <Card className="shadow-2xs">
            <CardHeader className="border-b border-border/60">
              <div className="flex flex-wrap items-center gap-2">
                <Upload className="size-4 text-primary" aria-hidden="true" />
                <CardTitle className="text-base font-semibold">
                  CSV Dosyalarını Seçin
                </CardTitle>
              </div>
              <CardDescription>
                Üç dosya da zorunludur. Toplam multipart istek boyutu{" "}
                <strong>10 MiB</strong> sınırını aşmamalıdır ve dosya başına en
                fazla{" "}
                <strong>
                  {MAX_CSV_ROWS_PER_FILE.toLocaleString("tr-TR")}
                </strong>{" "}
                veri satırı desteklenir. Mevcut harici kimliğe sahip kayıtların
                üzerine yazılmaz.
              </CardDescription>
            </CardHeader>

            <CardContent className="space-y-5 pt-5">
              <div className="grid grid-cols-1 gap-4 lg:grid-cols-3">
                {FILE_SLOTS.map((slot) => {
                  const selected = files[slot.key];
                  return (
                    <div
                      key={slot.key}
                      className="flex flex-col justify-between gap-3 rounded-lg border border-border/80 bg-muted/20 p-4"
                    >
                      <div className="space-y-1.5">
                        <div className="flex items-center justify-between gap-2">
                          <label
                            htmlFor={`input-${slot.key}`}
                            className="text-sm font-semibold text-foreground"
                          >
                            {slot.label}
                          </label>
                          <span className="rounded bg-muted px-1.5 py-0.5 font-mono text-[11px] text-muted-foreground">
                            {slot.fileNameHint}
                          </span>
                        </div>
                        <p className="text-[11px] leading-relaxed text-muted-foreground">
                          Sütunlar:{" "}
                          <span className="font-mono">
                            {slot.requiredColumns}
                          </span>
                        </p>
                      </div>

                      <div className="space-y-2">
                        <Input
                          id={`input-${slot.key}`}
                          type="file"
                          accept=".csv,text/csv"
                          disabled={isSubmitting}
                          onChange={(e) => {
                            const nextFile = e.target.files?.[0] ?? null;
                            handleFileChange(slot.key, nextFile);
                          }}
                          className="cursor-pointer bg-background text-xs file:mr-2 file:rounded file:border-0 file:bg-muted file:px-2 file:py-1 file:text-xs file:font-medium"
                        />
                        {selected ? (
                          <div className="flex items-center gap-1.5 text-xs text-foreground">
                            <FileSpreadsheet
                              className="size-3.5 shrink-0 text-emerald-600"
                              aria-hidden="true"
                            />
                            <span className="truncate font-medium">
                              {selected.name}
                            </span>
                            <span className="shrink-0 text-muted-foreground">
                              ({formatFileSize(selected.size)})
                            </span>
                          </div>
                        ) : (
                          <p className="text-[11px] text-muted-foreground">
                            Henüz dosya seçilmedi.
                          </p>
                        )}
                      </div>
                    </div>
                  );
                })}
              </div>

              <div className="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-border/70 bg-muted/30 px-4 py-3 text-xs text-muted-foreground">
                <div className="flex items-center gap-2">
                  <Info className="size-4 shrink-0" aria-hidden="true" />
                  <span>
                    Seçili toplam dosya boyutu:{" "}
                    <strong className="text-foreground">
                      {formatFileSize(totalSelectedBytes)}
                    </strong>{" "}
                    / 10.00 MB toplam istek sınırı (multipart başlık yükü
                    dahil).
                  </span>
                </div>

                <div className="flex flex-wrap items-center gap-2">
                  <Button
                    type="button"
                    variant="outline"
                    disabled={isSubmitting}
                    onClick={handlePreview}
                  >
                    {activeOperation === "preview" ? (
                      <>
                        <Loader2
                          className="size-4 animate-spin"
                          aria-hidden="true"
                        />
                        <span>Önizleniyor...</span>
                      </>
                    ) : (
                      <>
                        <SearchCheck className="size-4" aria-hidden="true" />
                        <span>Önizleme Oluştur</span>
                      </>
                    )}
                  </Button>

                  <Button
                    type="button"
                    disabled={isSubmitting || !previewReport}
                    onClick={() => setConfirmOpen(true)}
                  >
                    {activeOperation === "apply" ? (
                      <>
                        <Loader2
                          className="size-4 animate-spin"
                          aria-hidden="true"
                        />
                        <span>Uygulanıyor...</span>
                      </>
                    ) : (
                      <>
                        <Play className="size-4" aria-hidden="true" />
                        <span>Veritabanına Uygula</span>
                      </>
                    )}
                  </Button>
                </div>
              </div>

              {errorMessage && (
                <div
                  role="alert"
                  className="flex items-start gap-2.5 rounded-lg border border-destructive/40 bg-destructive/10 px-4 py-3 text-xs text-destructive"
                >
                  <AlertCircle
                    className="mt-0.5 size-4 shrink-0"
                    aria-hidden="true"
                  />
                  <p className="leading-relaxed">{errorMessage}</p>
                </div>
              )}
            </CardContent>
          </Card>

          {activeReport && (
            <Card className="shadow-2xs">
              <CardHeader className="border-b border-border/60">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="flex flex-wrap items-center gap-2">
                    {activeReport.applied ? (
                      <CheckCircle2
                        className="size-4 text-emerald-600"
                        aria-hidden="true"
                      />
                    ) : (
                      <SearchCheck
                        className="size-4 text-primary"
                        aria-hidden="true"
                      />
                    )}
                    <CardTitle className="text-base font-semibold">
                      {activeReport.applied
                        ? "İçe Aktarma Tamamlandı"
                        : "Önizleme Raporu (Veritabanına Yazılmadı)"}
                    </CardTitle>
                    <StatusBadge
                      label={
                        activeReport.applied ? "Uygulandı" : "Önizleme (Dry-Run)"
                      }
                      tone={activeReport.applied ? "success" : "info"}
                    />
                  </div>
                </div>
                <CardDescription>
                  {activeReport.applied
                    ? "Yeni hesap ve abonelik kayıtları tek bir transaction içinde atomik olarak oluşturuldu."
                    : "Önizleme veritabanında değişiklik yapmaz. Uygulama aşamasında sunucu dosyaları yeniden doğrular; önceki önizleme sonucu uygulama sonucunu garanti etmez."}
                </CardDescription>
              </CardHeader>

              <CardContent className="space-y-5 pt-5">
                <div className="grid grid-cols-1 gap-4 sm:grid-cols-3">
                  <div className="rounded-lg border border-border/80 bg-muted/20 p-3.5">
                    <p className="text-xs font-medium text-muted-foreground">
                      Plan Satırları
                    </p>
                    <p className="mt-1 text-2xl font-semibold tabular-nums">
                      {activeReport.totalPlanRows}
                    </p>
                  </div>

                  <div className="rounded-lg border border-border/80 bg-muted/20 p-3.5">
                    <p className="text-xs font-medium text-muted-foreground">
                      Hesaplar (Toplam / Mevcut /{" "}
                      {activeReport.applied ? "Oluşturulan" : "Oluşturulacak"})
                    </p>
                    <p className="mt-1 text-2xl font-semibold tabular-nums">
                      {activeReport.totalAccountRows} /{" "}
                      {activeReport.existingAccounts} /{" "}
                      <span className="text-primary">
                        {activeReport.applied
                          ? activeReport.accountsCreated
                          : activeReport.accountsToCreate}
                      </span>
                    </p>
                  </div>

                  <div className="rounded-lg border border-border/80 bg-muted/20 p-3.5">
                    <p className="text-xs font-medium text-muted-foreground">
                      Abonelikler (Toplam / Mevcut /{" "}
                      {activeReport.applied ? "Oluşturulan" : "Oluşturulacak"})
                    </p>
                    <p className="mt-1 text-2xl font-semibold tabular-nums">
                      {activeReport.totalSubscriptionRows} /{" "}
                      {activeReport.existingSubscriptions} /{" "}
                      <span className="text-primary">
                        {activeReport.applied
                          ? activeReport.subscriptionsCreated
                          : activeReport.subscriptionsToCreate}
                      </span>
                    </p>
                  </div>
                </div>

                {activeReport.skippedRecords.length > 0 && (
                  <div className="space-y-2">
                    <h3 className="text-sm font-semibold text-foreground">
                      Atlanan Kayıtlar ({activeReport.skippedRecords.length})
                    </h3>
                    <div className="overflow-hidden rounded-lg border border-border/80">
                      <Table>
                        <TableHeader>
                          <TableRow className="bg-muted/35 hover:bg-muted/35">
                            <TableHead className="text-xs font-semibold">
                              Varlık Türü
                            </TableHead>
                            <TableHead className="text-xs font-semibold">
                              Harici Kimlik
                            </TableHead>
                            <TableHead className="text-xs font-semibold">
                              Atlama Nedeni
                            </TableHead>
                          </TableRow>
                        </TableHeader>
                        <TableBody>
                          {activeReport.skippedRecords.map((item, index) => (
                            <TableRow
                              key={`${item.entityType}-${item.externalId}-${index}`}
                            >
                              <TableCell className="text-xs font-medium">
                                {item.entityType}
                              </TableCell>
                              <TableCell className="font-mono text-xs">
                                {item.externalId}
                              </TableCell>
                              <TableCell className="text-xs text-muted-foreground">
                                {item.reason}
                              </TableCell>
                            </TableRow>
                          ))}
                        </TableBody>
                      </Table>
                    </div>
                  </div>
                )}

                {activeReport.applied && (
                  <div className="flex flex-wrap items-center gap-2 pt-1">
                    <Link
                      href="/accounts"
                      className={cn(
                        buttonVariants({ variant: "outline", size: "sm" })
                      )}
                    >
                      Hesapları Görüntüle
                    </Link>
                    <Link
                      href="/subscriptions"
                      className={cn(
                        buttonVariants({ variant: "outline", size: "sm" })
                      )}
                    >
                      Abonelikleri Görüntüle
                    </Link>
                  </div>
                )}
              </CardContent>
            </Card>
          )}

          <AlertDialog open={confirmOpen} onOpenChange={setConfirmOpen}>
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>
                  Veri İçe Aktarmayı Onayla
                </AlertDialogTitle>
                <AlertDialogDescription>
                  Seçili CSV dosyaları sunucu tarafından yeniden doğrulanacak ve
                  eksik hesap ile abonelik kayıtları tek bir transaction içinde
                  veritabanına yazılacaktır. Mevcut kayıtların üzerine
                  yazılmaz. Devam etmek istiyor musunuz?
                </AlertDialogDescription>
              </AlertDialogHeader>
              <AlertDialogFooter>
                <AlertDialogClose
                  disabled={isSubmitting}
                  render={<Button type="button" variant="outline" />}
                >
                  Vazgeç
                </AlertDialogClose>
                <Button
                  type="button"
                  disabled={isSubmitting}
                  onClick={handleApplyConfirmed}
                >
                  Evet, Uygula
                </Button>
              </AlertDialogFooter>
            </AlertDialogContent>
          </AlertDialog>
        </>
      )}
    </div>
  );
}
