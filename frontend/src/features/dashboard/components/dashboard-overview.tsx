"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  Activity,
  AlertCircle,
  ArrowRight,
  ArrowUpRight,
  Building2,
  CreditCard,
  RefreshCw,
  ShieldAlert,
  Upload,
} from "lucide-react";
import { Button, buttonVariants } from "@/components/ui/button";
import {
  Card,
  CardAction,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { PageHeader } from "@/components/shared/page-header";
import { StatCard } from "@/components/shared/stat-card";
import { StatusBadge } from "@/components/shared/status-badge";
import { RecentRunsTable } from "@/features/dashboard/components/recent-runs-table";
import {
  fetchDashboardSummaryClient,
  formatInterventionStatus,
} from "@/features/dashboard/lib/dashboard-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import { cn } from "@/lib/utils";
import type { DashboardSummaryDto } from "@/types/dashboard";

export interface DashboardOverviewProps {
  initialSummary: DashboardSummaryDto | null;
  initialError?: string | null;
}

export function DashboardOverview({
  initialSummary,
  initialError = null,
}: DashboardOverviewProps) {
  const router = useRouter();
  const { canWrite } = useTenantPermissions();

  const [summary, setSummary] = React.useState<DashboardSummaryDto | null>(
    initialSummary
  );
  const [errorMessage, setErrorMessage] = React.useState<string | null>(
    initialError
  );
  const [isRefreshing, setIsRefreshing] = React.useState(false);

  const handleRefresh = async () => {
    if (isRefreshing) {
      return;
    }

    setIsRefreshing(true);
    setErrorMessage(null);

    try {
      const result = await fetchDashboardSummaryClient();
      if (result.status === "unauthorized") {
        router.replace("/login");
        return;
      }

      if (result.status !== "ok") {
        setErrorMessage(result.message);
        return;
      }

      setSummary(result.summary);
    } finally {
      setIsRefreshing(false);
    }
  };

  return (
    <div className="space-y-6">
      <PageHeader
        title="Genel Bakış"
        description="Aktif çalışma alanına ait müşteri hesapları, abonelikler, tahmin çalıştırmaları ve açık müdahale önerilerinin canlı özeti."
        actions={
          <>
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={isRefreshing}
              onClick={handleRefresh}
            >
              <RefreshCw
                className={cn("size-3.5", isRefreshing && "animate-spin")}
                aria-hidden="true"
              />
              <span>Yenile</span>
            </Button>
            {canWrite && (
              <Link
                href="/data-imports"
                className={cn(
                  buttonVariants({ variant: "outline", size: "sm" })
                )}
              >
                <Upload className="size-3.5" aria-hidden="true" />
                <span>CSV İçe Aktar</span>
              </Link>
            )}
            <Link
              href="/prediction-runs"
              className={cn(buttonVariants({ variant: "default", size: "sm" }))}
            >
              <span>Tahmin Çalıştırmaları</span>
              <ArrowUpRight className="size-3.5" aria-hidden="true" />
            </Link>
          </>
        }
      />

      {errorMessage && (
        <div
          role="alert"
          className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-destructive/40 bg-destructive/10 px-4 py-3 text-xs text-destructive"
        >
          <div className="flex items-center gap-2.5">
            <AlertCircle className="size-4 shrink-0" aria-hidden="true" />
            <p>{errorMessage}</p>
          </div>
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={isRefreshing}
            onClick={handleRefresh}
          >
            Tekrar Dene
          </Button>
        </div>
      )}

      {summary && (
        <>
          <section aria-label="Özet metrikler">
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 xl:grid-cols-4">
              <StatCard
                title="Toplam Hesap"
                value={summary.totalAccounts.toLocaleString("tr-TR")}
                description="Çalışma alanındaki kayıtlı B2B müşteri hesapları"
                metaLabel="Hesaplar"
                tone="default"
                icon={Building2}
              />
              <StatCard
                title="Aktif Abonelik"
                value={summary.activeSubscriptions.toLocaleString("tr-TR")}
                description="Durumu active olan sözleşme kayıtları"
                metaLabel="Abonelikler"
                tone="info"
                icon={CreditCard}
              />
              <StatCard
                title="Tahmin Çalıştırmaları"
                value={summary.totalPredictionRuns.toLocaleString("tr-TR")}
                description={`${summary.completedPredictionRuns.toLocaleString("tr-TR")} tamamlanmış çalıştırma`}
                metaLabel="Skorlama"
                tone="info"
                icon={Activity}
              />
              <StatCard
                title="Açık Müdahaleler"
                value={summary.openInterventions.toLocaleString("tr-TR")}
                description="Beklemede veya işlemde olan müdahale önerileri"
                metaLabel="Operasyon"
                tone={summary.openInterventions > 0 ? "warning" : "default"}
                icon={ShieldAlert}
              />
            </div>
          </section>

          <section
            aria-label="Tahmin çalıştırmaları ve açık müdahale önerileri"
            className="grid grid-cols-1 gap-6 xl:grid-cols-12"
          >
            <div className="xl:col-span-7">
              <RecentRunsTable runs={summary.recentPredictionRuns} />
            </div>

            <div className="xl:col-span-5">
              <Card className="h-full shadow-2xs">
                <CardHeader className="border-b border-border/60">
                  <CardTitle className="text-base font-semibold">
                    Açık Müdahale Önerileri
                  </CardTitle>
                  <CardDescription>
                    Takip bekleyen (pending / in_progress) son müdahale
                    önerileri.
                  </CardDescription>
                  <CardAction>
                    <Link
                      href="/interventions"
                      className={cn(
                        buttonVariants({ variant: "ghost", size: "sm" }),
                        "text-muted-foreground hover:text-foreground"
                      )}
                    >
                      <span>Tümü</span>
                      <ArrowUpRight className="size-3.5" aria-hidden="true" />
                    </Link>
                  </CardAction>
                </CardHeader>

                <CardContent className="pt-2">
                  {summary.recentOpenInterventions.length === 0 ? (
                    <div className="flex flex-col items-center justify-center py-10 text-center">
                      <div className="flex size-10 items-center justify-center rounded-lg bg-muted text-muted-foreground">
                        <ShieldAlert className="size-5" aria-hidden="true" />
                      </div>
                      <h3 className="mt-3 text-sm font-semibold text-foreground">
                        Açık müdahale önerisi bulunmuyor
                      </h3>
                      <p className="mt-1 max-w-xs text-xs leading-relaxed text-muted-foreground">
                        Bir tahmin çalıştırması için Top-K müdahale önerisi
                        üretildiğinde açık kayıtlar burada listelenecektir.
                      </p>
                      <Link
                        href="/interventions"
                        className={cn(
                          buttonVariants({ variant: "outline", size: "sm" }),
                          "mt-4"
                        )}
                      >
                        Müdahaleler Sayfasına Git
                      </Link>
                    </div>
                  ) : (
                    <ul className="divide-y divide-border/70">
                      {summary.recentOpenInterventions.map((item) => {
                        const statusBadge = formatInterventionStatus(
                          item.status
                        );
                        return (
                          <li
                            key={item.id}
                            className="space-y-2 py-3.5 first:pt-1 last:pb-1"
                          >
                            <div className="flex flex-wrap items-start justify-between gap-2">
                              <div className="min-w-0">
                                <Link
                                  href={`/accounts/${item.accountId}`}
                                  className="truncate text-sm font-medium text-foreground hover:underline"
                                >
                                  {item.accountDisplayName}
                                </Link>
                                <p className="text-xs text-muted-foreground">
                                  {item.segment} · Öncelik #{item.priorityRank}
                                </p>
                              </div>
                              <StatusBadge
                                label={statusBadge.label}
                                tone={statusBadge.tone}
                                showDot
                              />
                            </div>

                            <div className="flex items-center justify-between gap-2 text-xs text-muted-foreground">
                              <span className="font-mono">
                                {item.recommendationType}
                              </span>
                              <Link
                                href={`/prediction-runs/${item.predictionRunId}`}
                                className="inline-flex items-center gap-1 font-medium text-primary hover:underline"
                              >
                                <span>Çalıştırmaya Git</span>
                                <ArrowRight
                                  className="size-3"
                                  aria-hidden="true"
                                />
                              </Link>
                            </div>
                          </li>
                        );
                      })}
                    </ul>
                  )}
                </CardContent>
              </Card>
            </div>
          </section>

          <section aria-label="Hızlı işlemler">
            <Card className="shadow-2xs">
              <CardHeader className="border-b border-border/60">
                <CardTitle className="text-base font-semibold">
                  Hızlı Geçişler
                </CardTitle>
                <CardDescription>
                  Veri yükleme, portföy yönetimi ve skorlama modüllerine doğrudan
                  erişin.
                </CardDescription>
              </CardHeader>
              <CardContent className="grid grid-cols-1 gap-3 pt-4 sm:grid-cols-2 lg:grid-cols-4">
                <Link
                  href="/accounts"
                  className="flex items-center justify-between rounded-lg border border-border/80 bg-muted/20 px-4 py-3 text-xs font-medium text-foreground transition-colors hover:bg-muted/40"
                >
                  <span>Hesaplar ({summary.totalAccounts})</span>
                  <ArrowUpRight className="size-3.5 text-muted-foreground" />
                </Link>
                <Link
                  href="/subscriptions"
                  className="flex items-center justify-between rounded-lg border border-border/80 bg-muted/20 px-4 py-3 text-xs font-medium text-foreground transition-colors hover:bg-muted/40"
                >
                  <span>Aktif Abonelikler ({summary.activeSubscriptions})</span>
                  <ArrowUpRight className="size-3.5 text-muted-foreground" />
                </Link>
                <Link
                  href="/prediction-runs"
                  className="flex items-center justify-between rounded-lg border border-border/80 bg-muted/20 px-4 py-3 text-xs font-medium text-foreground transition-colors hover:bg-muted/40"
                >
                  <span>Tahmin Çalıştırmaları</span>
                  <ArrowUpRight className="size-3.5 text-muted-foreground" />
                </Link>
                {canWrite ? (
                  <Link
                    href="/data-imports"
                    className="flex items-center justify-between rounded-lg border border-border/80 bg-muted/20 px-4 py-3 text-xs font-medium text-foreground transition-colors hover:bg-muted/40"
                  >
                    <span>CSV Veri İçe Aktarma</span>
                    <ArrowUpRight className="size-3.5 text-muted-foreground" />
                  </Link>
                ) : (
                  <Link
                    href="/interventions"
                    className="flex items-center justify-between rounded-lg border border-border/80 bg-muted/20 px-4 py-3 text-xs font-medium text-foreground transition-colors hover:bg-muted/40"
                  >
                    <span>Müdahaleler</span>
                    <ArrowUpRight className="size-3.5 text-muted-foreground" />
                  </Link>
                )}
              </CardContent>
            </Card>
          </section>
        </>
      )}
    </div>
  );
}
