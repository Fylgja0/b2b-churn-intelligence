import Link from "next/link";
import { ArrowLeft, Lock } from "lucide-react";
import { buttonVariants } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { PageHeader } from "@/components/shared/page-header";
import { StatusBadge } from "@/components/shared/status-badge";
import { cn } from "@/lib/utils";

export const DEFAULT_READ_ONLY_ACCESS_MESSAGE =
  "Bu çalışma alanında salt okunur erişiminiz var. Kayıtları görüntüleyebilirsiniz ancak yeni kayıt oluşturamaz veya mevcut kayıtları değiştiremezsiniz.";

export interface ReadOnlyAccessNoticeProps {
  variant?: "page" | "inline";
  pageTitle?: string;
  pageDescription?: string;
  backHref?: string;
  backLabel?: string;
  message?: string;
}

export function ReadOnlyAccessNotice({
  variant = "page",
  pageTitle = "Salt Okunur Erişim",
  pageDescription = "",
  backHref = "/dashboard",
  backLabel = "Geri Dön",
  message = DEFAULT_READ_ONLY_ACCESS_MESSAGE,
}: ReadOnlyAccessNoticeProps) {
  if (variant === "inline") {
    return (
      <div
        role="status"
        className="flex items-start gap-3 rounded-lg border border-border bg-muted/40 px-4 py-3 text-sm text-muted-foreground"
      >
        <Lock
          className="mt-0.5 size-4 shrink-0 text-foreground/70"
          aria-hidden="true"
        />
        <div className="space-y-0.5">
          <p className="font-medium text-foreground">Salt okunur erişim</p>
          <p className="leading-relaxed">{message}</p>
        </div>
      </div>
    );
  }

  return (
    <div className="space-y-6">
      <PageHeader
        title={pageTitle}
        description={pageDescription}
        badge={<StatusBadge label="Salt Okunur" tone="neutral" />}
        actions={
          <Link
            href={backHref}
            className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
          >
            <ArrowLeft className="size-3.5" aria-hidden="true" />
            <span>{backLabel}</span>
          </Link>
        }
      />

      <Card className="shadow-2xs">
        <CardContent className="flex flex-col items-center justify-center px-6 py-12 text-center">
          <div className="flex size-11 items-center justify-center rounded-xl bg-muted text-muted-foreground ring-1 ring-border">
            <Lock className="size-5" aria-hidden="true" />
          </div>
          <h2 className="mt-3 text-base font-semibold text-foreground">
            Salt okunur erişim
          </h2>
          <p
            role="status"
            className="mt-1.5 max-w-lg text-sm leading-relaxed text-muted-foreground"
          >
            {message}
          </p>
          <Link
            href={backHref}
            className={cn(
              buttonVariants({ variant: "default", size: "sm" }),
              "mt-5"
            )}
          >
            <ArrowLeft className="size-3.5" aria-hidden="true" />
            <span>{backLabel}</span>
          </Link>
        </CardContent>
      </Card>
    </div>
  );
}
