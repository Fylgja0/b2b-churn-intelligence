import Link from "next/link";
import type { LucideIcon } from "lucide-react";
import { ArrowLeft, Circle, Clock } from "lucide-react";
import { buttonVariants } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { PageHeader } from "@/components/shared/page-header";
import { StatusBadge } from "@/components/shared/status-badge";
import { cn } from "@/lib/utils";

export interface PlaceholderPageProps {
  title: string;
  description: string;
  sectionLabel: string;
  icon: LucideIcon;
  plannedCapabilities: readonly string[];
  nextStepNote: string;
}

export function PlaceholderPage({
  title,
  description,
  sectionLabel,
  icon: Icon,
  plannedCapabilities,
  nextStepNote,
}: PlaceholderPageProps) {
  return (
    <div className="space-y-6">
      <PageHeader
        title={title}
        description={description}
        badge={<StatusBadge label="Geliştirme Aşamasında" tone="info" showDot />}
        actions={
          <Link
            href="/dashboard"
            className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
          >
            <ArrowLeft className="size-3.5" aria-hidden="true" />
            <span>Genel Bakışa Dön</span>
          </Link>
        }
      />

      <Card className="shadow-2xs">
        <CardHeader className="border-b border-border/60">
          <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
            <div className="flex items-center gap-3">
              <div className="flex size-10 shrink-0 items-center justify-center rounded-lg bg-muted text-foreground ring-1 ring-border">
                <Icon className="size-5" aria-hidden="true" />
              </div>
              <div>
                <p className="text-xs font-medium text-muted-foreground">
                  {sectionLabel}
                </p>
                <CardTitle className="mt-0.5 text-base">
                  {title} modülü sonraki aşamada devreye alınacak
                </CardTitle>
              </div>
            </div>
            <StatusBadge label="Arayüz İskeleti Hazır" tone="neutral" />
          </div>
          <CardDescription className="pt-1">
            Bu sayfa navigasyon yapısını ve kurumsal yerleşimi doğrulamak için
            hazırlanmıştır. Gerçek servis entegrasyonu sonraki geliştirme
            aşamalarında eklenecektir.
          </CardDescription>
        </CardHeader>

        <CardContent className="grid gap-6 pt-2 lg:grid-cols-3">
          <div className="space-y-3 lg:col-span-2">
            <h2 className="text-sm font-semibold text-foreground">
              Planlanan Yetenekler
            </h2>
            <ul className="space-y-2.5">
              {plannedCapabilities.map((capability) => (
                <li
                  key={capability}
                  className="flex items-start gap-2.5 text-sm text-muted-foreground"
                >
                  <Circle
                    className="mt-1.5 size-2.5 shrink-0 text-muted-foreground/70"
                    aria-hidden="true"
                  />
                  <span>{capability}</span>
                </li>
              ))}
            </ul>
          </div>

          <div className="rounded-lg border border-border/80 bg-muted/40 p-4">
            <div className="flex items-center gap-2 text-xs font-semibold text-foreground">
              <Clock className="size-3.5 text-muted-foreground" aria-hidden="true" />
              <span>Sonraki Adım</span>
            </div>
            <p className="mt-2 text-xs leading-relaxed text-muted-foreground">
              {nextStepNote}
            </p>
            <div className="mt-4">
              <Link
                href="/dashboard"
                className={cn(
                  buttonVariants({ variant: "secondary", size: "sm" }),
                  "w-full"
                )}
              >
                Genel Bakış Özetini İncele
              </Link>
            </div>
          </div>
        </CardContent>
      </Card>
    </div>
  );
}
