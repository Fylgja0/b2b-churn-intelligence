import type { LucideIcon } from "lucide-react";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { cn } from "@/lib/utils";

export type StatCardTone = "default" | "warning" | "danger" | "info";

const ICON_WRAPPER_CLASSES: Record<StatCardTone, string> = {
  default: "bg-muted text-foreground",
  info: "bg-sky-50 text-sky-700 ring-1 ring-sky-200/80",
  warning: "bg-amber-50 text-amber-700 ring-1 ring-amber-200/80",
  danger: "bg-rose-50 text-rose-700 ring-1 ring-rose-200/80",
};

export interface StatCardProps {
  title: string;
  value: string | number;
  description: string;
  icon: LucideIcon;
  tone?: StatCardTone;
  metaLabel?: string;
  className?: string;
}

export function StatCard({
  title,
  value,
  description,
  icon: Icon,
  tone = "default",
  metaLabel,
  className,
}: StatCardProps) {
  return (
    <Card
      className={cn(
        "gap-3 py-4 shadow-2xs transition-shadow hover:shadow-xs",
        className
      )}
    >
      <CardHeader className="flex flex-row items-center justify-between gap-3 space-y-0 pb-0">
        <CardTitle className="text-xs font-medium tracking-wide text-muted-foreground uppercase">
          {title}
        </CardTitle>
        <div
          className={cn(
            "flex size-8 shrink-0 items-center justify-center rounded-lg",
            ICON_WRAPPER_CLASSES[tone]
          )}
        >
          <Icon className="size-4" aria-hidden="true" />
        </div>
      </CardHeader>
      <CardContent className="space-y-1.5">
        <div className="flex items-baseline justify-between gap-2">
          <p className="text-2xl font-semibold tracking-tight text-foreground tabular-nums sm:text-3xl">
            {value}
          </p>
          {metaLabel ? (
            <span className="text-[11px] font-medium text-muted-foreground">
              {metaLabel}
            </span>
          ) : null}
        </div>
        <p className="text-xs leading-relaxed text-muted-foreground">
          {description}
        </p>
      </CardContent>
    </Card>
  );
}
