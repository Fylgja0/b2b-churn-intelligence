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
import {
  formatRunStatus,
  formatRunType,
} from "@/features/dashboard/lib/dashboard-api";
import { cn } from "@/lib/utils";
import type { DashboardRecentRunDto } from "@/types/dashboard";

export interface RecentRunsTableProps {
  runs: readonly DashboardRecentRunDto[];
}

function formatDateDisplay(isoDate: string): string {
  const parts = isoDate.split("-");
  if (parts.length !== 3) {
    return isoDate;
  }
  return `${parts[2]}.${parts[1]}.${parts[0]}`;
}

export function RecentRunsTable({ runs }: RecentRunsTableProps) {
  return (
    <Card className="h-full shadow-2xs">
      <CardHeader className="border-b border-border/60">
        <CardTitle className="text-base font-semibold">
          Son Tahmin Çalıştırmaları
        </CardTitle>
        <CardDescription>
          Aktif çalışma alanındaki son toplu risk skorlama çalıştırmaları ve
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
              Hesap ve abonelik verilerini içe aktardıktan sonra Tahmin
              Çalıştırmaları sayfasından yeni bir skorlama başlatabilirsiniz.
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
                  Tür
                </TableHead>
                <TableHead className="text-xs font-semibold text-muted-foreground">
                  Gözlem Tarihi
                </TableHead>
                <TableHead className="text-xs font-semibold text-muted-foreground">
                  Model Sürümü
                </TableHead>
                <TableHead className="text-right text-xs font-semibold text-muted-foreground">
                  Skorlanan
                </TableHead>
                <TableHead className="pr-4 text-xs font-semibold text-muted-foreground">
                  Durum
                </TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {runs.map((run) => {
                const statusBadge = formatRunStatus(run.status);
                return (
                  <TableRow key={run.id}>
                    <TableCell className="pl-4 text-xs font-medium text-foreground">
                      <Link
                        href={`/prediction-runs/${run.id}`}
                        className="hover:underline"
                      >
                        {formatRunType(run.runType)}
                      </Link>
                    </TableCell>
                    <TableCell className="font-mono text-xs text-muted-foreground">
                      {formatDateDisplay(run.observationDate)}
                    </TableCell>
                    <TableCell className="font-mono text-xs text-muted-foreground">
                      {run.modelVersion}
                    </TableCell>
                    <TableCell className="text-right text-xs font-medium tabular-nums text-foreground">
                      {run.totalScored.toLocaleString("tr-TR")}
                    </TableCell>
                    <TableCell className="pr-4">
                      <StatusBadge
                        label={statusBadge.label}
                        tone={statusBadge.tone}
                        showDot
                      />
                    </TableCell>
                  </TableRow>
                );
              })}
            </TableBody>
          </Table>
        )}
      </CardContent>
    </Card>
  );
}
