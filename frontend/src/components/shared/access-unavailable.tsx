import { AlertTriangle, RefreshCw } from "lucide-react";
import { buttonVariants } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { cn } from "@/lib/utils";

export interface AccessUnavailableProps {
  retryHref: string;
}

export function AccessUnavailable({ retryHref }: AccessUnavailableProps) {
  return (
    <main className="flex min-h-svh items-center justify-center bg-muted/25 px-4 py-10">
      <Card className="w-full max-w-md shadow-2xs">
        <CardHeader className="space-y-3 text-center">
          <div className="mx-auto flex size-11 items-center justify-center rounded-xl bg-amber-50 text-amber-700 ring-1 ring-amber-200/80">
            <AlertTriangle className="size-5" aria-hidden="true" />
          </div>
          <div className="space-y-1">
            <CardTitle className="text-lg font-semibold tracking-tight text-foreground">
              Uygulamaya şu anda ulaşılamıyor
            </CardTitle>
            <CardDescription className="text-sm leading-relaxed">
              Oturum veya çalışma alanı doğrulaması şu anda tamamlanamadı.
              Lütfen birkaç dakika sonra tekrar deneyin.
            </CardDescription>
          </div>
        </CardHeader>

        <CardContent className="flex flex-col items-center gap-3 pt-1">
          <a
            href={retryHref}
            className={cn(
              buttonVariants({ variant: "default", size: "default" }),
              "w-full"
            )}
          >
            <RefreshCw className="size-4" aria-hidden="true" />
            <span>Tekrar Dene</span>
          </a>
          <p className="text-center text-xs text-muted-foreground">
            Sorun devam ederse sistem yöneticinizle iletişime geçin.
          </p>
        </CardContent>
      </Card>
    </main>
  );
}
