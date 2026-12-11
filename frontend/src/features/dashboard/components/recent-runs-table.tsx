import Link from "next/link";
import { Activity, ArrowUpRight } from "lucide-react";
import { buttonVariants } from "@/components/ui/button";
import {
  Card,
  CardAction,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { StatusBadge } from "@/components/shared/status-badge";
import type { DemoPredictionRun } from "@/features/dashboard/data/dashboard-demo-data";
import { cn } from "@/lib/utils";

export interface RecentRunsTableProps {
  runs: readonly DemoPredictionRun[];
}

export function RecentRunsTable({ runs }: RecentRunsTableProps) {
  return (
    <Card className="h-full shadow-2xs">
      <CardHeader className="border-b border-border/60">
        <div className="flex flex-wrap items-center gap-2">
          <CardTitle className="text-base font-semibold">
            Son Tahmin Çalıştırmaları
          </CardTitle>
          <StatusBadge label="Örnek Veri" tone="demo" />
        </div>
        <CardDescription>
          Örnek portföy üzerinde listelenen son çalıştırma kayıtları ve işlem
          durumları.
        </CardDescription>
        <CardAction>
          <Link
            href="/prediction-runs"
            className={cn(
              buttonVariants({ variant: "ghost", size: "sm" }),
              "text-muted-foreground hover:text-foreground"
            )}
          >
            <span>Tümünü Gör</span>
            <ArrowUpRight className="size-3.5" aria-hidden="true" />
          </Link>
        </CardAction>
      </CardHeader>

      <CardContent className="px-0 pt-0">
        {runs.length === 0 ? (
          <div className="flex flex-col items-center justify-center px-6 py-12 text-center">
            <div className="flex size-10 items-center justify-center rounded-lg bg-muted text-muted-foreground">
              <Activity className="size-5" aria-hidden="true" />
            </div>
            <h3 className="mt-3 text-sm font-semibold text-foreground">
              Henüz tahmin çalıştırması bulunmuyor
            </h3>
            <p className="mt-1 max-w-sm text-xs leading-relaxed text-muted-foreground">
              Servis entegrasyonu tamamlandığında yeni çalıştırmalar burada
              durum ve kapsanan hesap bilgileriyle listelenecektir.
            </p>
            <Link
              href="/prediction-runs"
              className={cn(
                buttonVariants({ variant: "outline", size: "sm" }),
                "mt-4"
              )}
            >
              Çalıştırmalar Sayfasına Git
            </Link>
          </div>
        ) : (
          <Table>
            <TableHeader>
              <TableRow className="bg-muted/35 hover:bg-muted/35">
                <TableHead className="pl-4 text-xs font-semibold text-muted-foreground">
                  Çalıştırma Kodu
                </TableHead>
                <TableHead className="text-xs font-semibold text-muted-foreground">
                  Kapsam
                </TableHead>
                <TableHead className="text-xs font-semibold text-muted-foreground">
                  Model Sürümü
                </TableHead>
                <TableHead className="text-right text-xs font-semibold text-muted-foreground">
                  Hesap
                </TableHead>
                <TableHead className="text-xs font-semibold text-muted-foreground">
                  Durum
                </TableHead>
                <TableHead className="pr-4 text-right text-xs font-semibold text-muted-foreground">
                  Tarih
                </TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {runs.map((run) => (
                <TableRow key={run.id}>
                  <TableCell className="pl-4 font-mono text-xs font-medium text-foreground">
                    {run.runCode}
                  </TableCell>
                  <TableCell className="text-xs text-foreground">
                    {run.periodLabel}
                  </TableCell>
                  <TableCell className="font-mono text-xs text-muted-foreground">
                    {run.modelVersion}
                  </TableCell>
                  <TableCell className="text-right text-xs font-medium tabular-nums text-foreground">
                    {run.evaluatedAccounts}
                  </TableCell>
                  <TableCell>
                    <StatusBadge
                      label={run.statusLabel}
                      tone={run.statusTone}
                      showDot
                    />
                  </TableCell>
                  <TableCell className="pr-4 text-right text-xs text-muted-foreground tabular-nums">
                    {run.executedAt}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </CardContent>
    </Card>
  );
}
