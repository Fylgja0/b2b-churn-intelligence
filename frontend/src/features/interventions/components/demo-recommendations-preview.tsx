"use client";

import * as React from "react";
import { AlertCircle, Eye, FlaskConical, Loader2, ShieldAlert } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import {
  Card,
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
import { SUPPORTED_TOP_K_CAPACITIES } from "@/lib/validation/intervention-schemas";
import type {
  DemoRecommendationPreviewDto,
  TopKCapacityPct,
} from "@/types/intervention";

const CURRENCY_FORMATTER = new Intl.NumberFormat("tr-TR", {
  style: "currency",
  currency: "USD",
  maximumFractionDigits: 2,
});

function formatProbability(probability: number): string {
  return `%${(probability * 100).toFixed(2)}`;
}

export interface DemoRecommendationsPreviewProps {
  runId: string;
}

export function DemoRecommendationsPreview({
  runId,
}: DemoRecommendationsPreviewProps) {
  const [capacityPct, setCapacityPct] = React.useState<TopKCapacityPct>(10);
  const [preview, setPreview] =
    React.useState<DemoRecommendationPreviewDto | null>(null);
  const [isLoading, setIsLoading] = React.useState(true);
  const [errorMessage, setErrorMessage] = React.useState<string | null>(null);

  React.useEffect(() => {
    const controller = new AbortController();
    let isActive = true;

    async function loadPreview() {
      setIsLoading(true);
      setErrorMessage(null);

      try {
        const response = await fetch(
          `/api/prediction-runs/${encodeURIComponent(runId)}/recommendations/preview?capacityPct=${capacityPct}`,
          {
            method: "GET",
            credentials: "same-origin",
            cache: "no-store",
            signal: controller.signal,
          }
        );

        if (!isActive) {
          return;
        }

        if (!response.ok) {
          const body = (await response.json().catch(() => null)) as {
            detail?: string;
          } | null;
          setPreview(null);
          setErrorMessage(
            body?.detail ??
              "Demo müdahale önerisi önizlemesi şu anda yüklenemedi."
          );
          return;
        }

        const data = (await response.json()) as DemoRecommendationPreviewDto;
        if (isActive) {
          setPreview(data);
        }
      } catch (error) {
        if (!isActive || (error instanceof DOMException && error.name === "AbortError")) {
          return;
        }
        setPreview(null);
        setErrorMessage(
          "Önizleme yüklenirken sunucu bağlantısı kurulamadı. Lütfen tekrar deneyin."
        );
      } finally {
        if (isActive) {
          setIsLoading(false);
        }
      }
    }

    void loadPreview();
    return () => {
      isActive = false;
      controller.abort();
    };
  }, [runId, capacityPct]);

  return (
    <Card className="border-amber-500/40 bg-amber-500/[0.03] shadow-2xs">
      <CardHeader className="space-y-3 border-b border-amber-500/20 pb-4">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="space-y-1">
            <div className="flex flex-wrap items-center gap-2">
              <Badge
                variant="outline"
                className="border-amber-500/50 bg-amber-500/15 text-amber-900 dark:text-amber-200"
              >
                <FlaskConical className="mr-1 size-3" aria-hidden="true" />
                Salt Okunur Demo Önizlemesi
              </Badge>
              <Badge variant="secondary" className="font-mono text-xs">
                <Eye className="mr-1 size-3" aria-hidden="true" />
                Kaydedilmez · Kural Tabanlı Öneri
              </Badge>
            </div>
            <CardTitle className="text-lg font-semibold tracking-tight">
              Tarihsel Prototip Top-K Müdahale Önerisi Önizlemesi
            </CardTitle>
            <CardDescription className="text-xs leading-relaxed">
              Bu ekran yalnızca tamamlanmış <code>historical_demo</code>{" "}
              çalıştırması için Top-K karar motorunun önceliklendirdiği ve
              açıklanabilir kural motorunun sınıflandırdığı önerileri salt
              okunur olarak gösterir. Veritabanına öneri veya olay kaydı
              yazılmaz; atama, durum değişikliği, müşteri iletişimi ve sonuç
              kaydı kapalıdır.
            </CardDescription>
          </div>

          <div
            role="group"
            aria-label="Demo Top-K kapasite seçimi"
            className="flex items-center gap-1.5"
          >
            {SUPPORTED_TOP_K_CAPACITIES.map((pct) => (
              <Button
                key={pct}
                type="button"
                size="sm"
                variant={capacityPct === pct ? "default" : "outline"}
                onClick={() => setCapacityPct(pct)}
                disabled={isLoading && capacityPct === pct}
              >
                %{pct}
              </Button>
            ))}
          </div>
        </div>

        {preview ? (
          <div className="grid grid-cols-2 gap-3 pt-1 text-xs sm:grid-cols-4">
            <div className="rounded-md border border-border/60 bg-background/80 px-3 py-2">
              <p className="text-muted-foreground">Model & Gözlem Tarihi</p>
              <p className="mt-0.5 font-mono font-medium text-foreground">
                {preview.modelVersion} · {preview.observationDate}
              </p>
            </div>
            <div className="rounded-md border border-border/60 bg-background/80 px-3 py-2">
              <p className="text-muted-foreground">Seçilen / Skorlanan</p>
              <p className="mt-0.5 font-mono font-medium text-foreground">
                {preview.selectedCount} / {preview.totalScored} (%{preview.capacityPct})
              </p>
            </div>
            <div className="rounded-md border border-border/60 bg-background/80 px-3 py-2">
              <p className="text-muted-foreground">Eşik Olasılık (Cutoff)</p>
              <p className="mt-0.5 font-mono font-medium text-foreground">
                {formatProbability(preview.cutoffProbability)}
              </p>
            </div>
            <div className="rounded-md border border-border/60 bg-background/80 px-3 py-2">
              <p className="text-muted-foreground">Politika & Kural</p>
              <p className="mt-0.5 font-mono font-medium text-foreground">
                {preview.ruleCode} · {preview.recommendationType}
              </p>
            </div>
          </div>
        ) : null}
      </CardHeader>

      <CardContent className="pt-4">
        {isLoading ? (
          <div className="flex items-center justify-center gap-2 py-10 text-sm text-muted-foreground">
            <Loader2 className="size-4 animate-spin" aria-hidden="true" />
            <span>Demo Top-K önizlemesi hesaplanıyor...</span>
          </div>
        ) : errorMessage ? (
          <div
            role="alert"
            className="flex items-start gap-2.5 rounded-lg border border-destructive/30 bg-destructive/5 p-3.5 text-sm text-destructive"
          >
            <AlertCircle className="mt-0.5 size-4 shrink-0" aria-hidden="true" />
            <span>{errorMessage}</span>
          </div>
        ) : preview && preview.items.length > 0 ? (
          <div className="space-y-3">
            <div className="flex items-center gap-2 rounded-md border border-amber-500/30 bg-amber-500/10 px-3 py-2 text-xs text-amber-950 dark:text-amber-100">
              <ShieldAlert className="size-4 shrink-0" aria-hidden="true" />
              <span>
                Operasyonel önerilerden ayrıdır: Bu listede atama, durum
                güncelleme, iletişim kaydı ve sonuç kaydı işlemleri
                devre dışıdır.
              </span>
            </div>

            <div className="overflow-x-auto rounded-md border border-border/70 bg-background">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead className="w-16">Sıra</TableHead>
                    <TableHead>Müşteri / Abonelik</TableHead>
                    <TableHead>Plan & MRR</TableHead>
                    <TableHead>Kayıp Olasılığı</TableHead>
                    <TableHead>Öneri & Öncelik</TableHead>
                    <TableHead className="min-w-[260px]">Gerekçe & Önerilen Aksiyon</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {preview.items.map((item) => (
                    <TableRow key={item.churnPredictionId}>
                      <TableCell className="font-mono text-xs font-semibold">
                        #{item.priorityRank}
                      </TableCell>
                      <TableCell>
                        <div className="space-y-0.5">
                          <p className="text-sm font-medium text-foreground">
                            {item.accountName ?? item.externalAccountId}
                          </p>
                          <p className="font-mono text-xs text-muted-foreground">
                            {item.externalAccountId} · {item.externalSubscriptionId}
                            {item.accountSegment ? ` · ${item.accountSegment}` : ""}
                          </p>
                        </div>
                      </TableCell>
                      <TableCell>
                        <div className="space-y-0.5">
                          <p className="text-sm font-medium text-foreground">
                            {item.planName}
                          </p>
                          <p className="font-mono text-xs text-muted-foreground">
                            {CURRENCY_FORMATTER.format(item.mrrAmount)}
                            {item.seats !== null ? ` · ${item.seats} koltuk` : ""}
                          </p>
                        </div>
                      </TableCell>
                      <TableCell className="font-mono text-sm font-semibold text-amber-800 dark:text-amber-300">
                        {formatProbability(item.churnProbability)}
                      </TableCell>
                      <TableCell>
                        <div className="space-y-1">
                          <p className="text-xs font-semibold text-foreground">
                            {item.recommendationTitle ?? item.recommendationType}
                          </p>
                          <div className="flex flex-wrap items-center gap-1">
                            <Badge variant="outline" className="font-mono text-[10px]">
                              {item.recommendationType}
                            </Badge>
                            {item.priorityLevel ? (
                              <Badge
                                variant={
                                  item.priorityLevel === "critical"
                                    ? "destructive"
                                    : "secondary"
                                }
                                className="text-[10px]"
                              >
                                {item.priorityLevel === "critical"
                                  ? "Kritik"
                                  : item.priorityLevel === "high"
                                    ? "Yüksek"
                                    : item.priorityLevel === "medium"
                                      ? "Orta"
                                      : "Standart"}
                              </Badge>
                            ) : null}
                          </div>
                        </div>
                      </TableCell>
                      <TableCell>
                        <div className="space-y-1 text-xs leading-relaxed">
                          {item.recommendationReason ? (
                            <p className="text-foreground">
                              {item.recommendationReason}
                            </p>
                          ) : null}
                          {item.suggestedAction ? (
                            <p className="text-muted-foreground">
                              <span className="font-medium text-foreground">
                                Aksiyon:
                              </span>{" "}
                              {item.suggestedAction}
                            </p>
                          ) : (
                            <span className="text-muted-foreground">
                              Salt okunur önizleme
                            </span>
                          )}
                        </div>
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </div>
          </div>
        ) : (
          <p className="py-6 text-center text-sm text-muted-foreground">
            Önizlenecek demo tahmin kaydı bulunamadı.
          </p>
        )}
      </CardContent>
    </Card>
  );
}
