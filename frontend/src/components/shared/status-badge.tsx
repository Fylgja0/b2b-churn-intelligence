import { Badge } from "@/components/ui/badge";
import { cn } from "@/lib/utils";

export type StatusTone =
  | "neutral"
  | "info"
  | "success"
  | "warning"
  | "danger"
  | "demo";

const STATUS_TONE_CLASSES: Record<StatusTone, string> = {
  neutral: "border-border bg-muted/70 text-muted-foreground",
  info: "border-sky-200 bg-sky-50 text-sky-800",
  success: "border-emerald-200 bg-emerald-50 text-emerald-800",
  warning: "border-amber-200 bg-amber-50 text-amber-800",
  danger: "border-rose-200 bg-rose-50 text-rose-800",
  demo: "border-indigo-200 bg-indigo-50 text-indigo-800",
};

const STATUS_DOT_CLASSES: Record<StatusTone, string> = {
  neutral: "bg-muted-foreground/70",
  info: "bg-sky-600",
  success: "bg-emerald-600",
  warning: "bg-amber-600",
  danger: "bg-rose-600",
  demo: "bg-indigo-600",
};

export interface StatusBadgeProps {
  label: string;
  tone?: StatusTone;
  showDot?: boolean;
  className?: string;
}

export function StatusBadge({
  label,
  tone = "neutral",
  showDot = false,
  className,
}: StatusBadgeProps) {
  return (
    <Badge
      variant="outline"
      className={cn(
        "h-5.5 gap-1.5 rounded-full px-2.5 text-[11px] font-medium tracking-tight",
        STATUS_TONE_CLASSES[tone],
        className
      )}
    >
      {showDot ? (
        <span
          aria-hidden="true"
          className={cn("size-1.5 rounded-full", STATUS_DOT_CLASSES[tone])}
        />
      ) : null}
      <span>{label}</span>
    </Badge>
  );
}
