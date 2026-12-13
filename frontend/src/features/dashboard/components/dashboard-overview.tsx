import Link from "next/link";
import type { LucideIcon } from "lucide-react";
import {
  AlertTriangle,
  ArrowRight,
  ArrowUpRight,
  Building2,
  CalendarClock,
  CreditCard,
  Info,
  ShieldAlert,
  Users,
} from "lucide-react";
import { buttonVariants } from "@/components/ui/button";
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
  DASHBOARD_DEMO_NOTICE,
  DASHBOARD_KPI_METRICS,
  DASHBOARD_NEXT_STEPS,
  PRIORITY_INTERVENTIONS,
  RECENT_PREDICTION_RUNS,
  type DashboardMetricId,
} from "@/features/dashboard/data/dashboard-demo-data";
import { cn } from "@/lib/utils";

const METRIC_ICONS: Record<DashboardMetricId, LucideIcon> = {
  "total-accounts": Building2,
  "active-subscriptions": CreditCard,
  "high-risk-accounts": AlertTriangle,
  "open-interventions": ShieldAlert,
};

export function DashboardOverview() {
  return (
    <div className="space-y-6">
      <div
        role="note"
        aria-label="Örnek veri bilgilendirmesi"
        className="flex flex-col gap-3 rounded-xl border border-indigo-200/90 bg-indigo-50/70 px-4 py-3.5 sm:flex-row sm:items-start sm:justify-between"
      >
        <div className="flex items-start gap-3">
          <div className="mt-0.5 flex size-7 shrink-0 items-center justify-center rounded-md bg-indigo-100 text-indigo-700">
            <Info className="size-4" aria-hidden="true" />
          </div>
          <div className="space-y-0.5">
            <div className="flex flex-wrap items-center gap-2">
              <p className="text-sm font-semibold text-indigo-950">
                {DASHBOARD_DEMO_NOTICE.title}
              </p>
              <StatusBadge
                label={DASHBOARD_DEMO_NOTICE.badge}
                tone="demo"
              />
            </div>
            <p className="text-xs leading-relaxed text-indigo-900/85">
              {DASHBOARD_DEMO_NOTICE.description}
            </p>
          </div>
        </div>
      </div>

      <PageHeader
        title="Genel Bakış"
        description="B2B müşteri portföyü, aktif abonelikler, tahmin çalıştırmaları ve öncelikli müdahale süreçlerinin özet görünümü."
        actions={
          <>
            <Link
              href="/accounts"
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              <span>Hesapları İncele</span>
            </Link>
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

      <section aria-label="Özet metrikler">
        <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 xl:grid-cols-4">
          {DASHBOARD_KPI_METRICS.map((metric) => (
            <StatCard
              key={metric.id}
              title={metric.title}
              value={metric.value}
              description={metric.description}
              metaLabel={metric.metaLabel}
              tone={metric.tone}
              icon={METRIC_ICONS[metric.id]}
            />
          ))}
        </div>
      </section>

      <section
        aria-label="Tahmin çalıştırmaları ve öncelikli müdahaleler"
        className="grid grid-cols-1 gap-6 xl:grid-cols-12"
      >
        <div className="xl:col-span-7">
          <RecentRunsTable runs={RECENT_PREDICTION_RUNS} />
        </div>

        <div className="xl:col-span-5">
          <Card className="h-full shadow-2xs">
            <CardHeader className="border-b border-border/60">
              <div className="flex flex-wrap items-center gap-2">
                <CardTitle className="text-base font-semibold">
                  Öncelikli Müdahaleler
                </CardTitle>
                <StatusBadge label="Örnek Veri" tone="demo" />
              </div>
              <CardDescription>
                Yakın takip gerektiren örnek müşteri elde tutma aksiyonları.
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
              {PRIORITY_INTERVENTIONS.length === 0 ? (
                <div className="flex flex-col items-center justify-center py-10 text-center">
                  <div className="flex size-10 items-center justify-center rounded-lg bg-muted text-muted-foreground">
                    <ShieldAlert className="size-5" aria-hidden="true" />
                  </div>
                  <h3 className="mt-3 text-sm font-semibold text-foreground">
                    Açık öncelikli müdahale bulunmuyor
                  </h3>
                  <p className="mt-1 max-w-xs text-xs leading-relaxed text-muted-foreground">
                    Yüksek riskli hesaplar belirlendiğinde önerilen aksiyonlar bu
                    alanda öncelik sırasına göre gösterilecektir.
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
                  {PRIORITY_INTERVENTIONS.map((item) => (
                    <li
                      key={item.id}
                      className="space-y-2 py-3.5 first:pt-1 last:pb-1"
                    >
                      <div className="flex flex-wrap items-start justify-between gap-2">
                        <div className="min-w-0">
                          <p className="truncate text-sm font-medium text-foreground">
                            {item.accountName}
                          </p>
                          <p className="text-xs text-muted-foreground">
                            {item.segment} Segmenti
                          </p>
                        </div>
                        <div className="flex shrink-0 flex-wrap items-center gap-1.5">
                          <StatusBadge
                            label={item.priorityLabel}
                            tone={item.priorityTone}
                            showDot
                          />
                          <StatusBadge
                            label={item.statusLabel}
                            tone={item.statusTone}
                          />
                        </div>
                      </div>

                      <p className="text-xs leading-relaxed text-muted-foreground">
                        {item.actionSummary}
                      </p>

                      <div className="flex flex-wrap items-center justify-between gap-2 pt-0.5 text-[11px] text-muted-foreground">
                        <span className="inline-flex items-center gap-1.5">
                          <Users className="size-3.5" aria-hidden="true" />
                          <span>{item.ownerTeam}</span>
                        </span>
                        <span className="inline-flex items-center gap-1.5 tabular-nums">
                          <CalendarClock
                            className="size-3.5"
                            aria-hidden="true"
                          />
                          <span>Hedef: {item.dueDate}</span>
                        </span>
                      </div>
                    </li>
                  ))}
                </ul>
              )}
            </CardContent>
          </Card>
        </div>
      </section>

      <section aria-label="Sonraki adımlar ve modül yönlendirmeleri">
        <Card className="shadow-2xs">
          <CardHeader className="border-b border-border/60">
            <CardTitle className="text-base font-semibold">
              Sonraki Adımlar ve Modül Yönlendirmeleri
            </CardTitle>
            <CardDescription>
              Gerçek backend ve ML servisi entegrasyonu tamamlandığında bu
              paneller canlı müşteri verileriyle beslenecektir. Aşağıdaki
              bağlantılardan ilgili modül iskeletlerini inceleyebilirsiniz.
            </CardDescription>
          </CardHeader>
          <CardContent className="grid grid-cols-1 gap-4 pt-2 md:grid-cols-3">
            {DASHBOARD_NEXT_STEPS.map((step) => (
              <div
                key={step.href}
                className="flex flex-col justify-between gap-4 rounded-lg border border-border/80 bg-muted/30 p-4"
              >
                <div className="space-y-1.5">
                  <h3 className="text-sm font-semibold text-foreground">
                    {step.title}
                  </h3>
                  <p className="text-xs leading-relaxed text-muted-foreground">
                    {step.description}
                  </p>
                </div>
                <div>
                  <Link
                    href={step.href}
                    className={cn(
                      buttonVariants({ variant: "outline", size: "sm" }),
                      "w-full justify-between"
                    )}
                  >
                    <span>{step.ctaLabel}</span>
                    <ArrowRight className="size-3.5" aria-hidden="true" />
                  </Link>
                </div>
              </div>
            ))}
          </CardContent>
        </Card>
      </section>
    </div>
  );
}
