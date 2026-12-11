import { Suspense } from "react";
import type * as React from "react";
import { redirect } from "next/navigation";
import { Radar } from "lucide-react";
import { AccessUnavailable } from "@/components/shared/access-unavailable";
import { resolveDashboardAccess } from "@/lib/auth/guards";

function AuthAccessFallback() {
  return (
    <main
      aria-busy="true"
      aria-live="polite"
      className="flex min-h-svh items-center justify-center bg-muted/25 px-4 py-10"
    >
      <div className="flex flex-col items-center gap-3 text-center">
        <div
          aria-hidden="true"
          className="size-8 animate-spin rounded-full border-2 border-border border-t-primary"
        />
        <div className="space-y-1">
          <p className="text-sm font-medium text-foreground">
            Oturum durumu kontrol ediliyor
          </p>
          <p className="text-xs text-muted-foreground">
            Lütfen bekleyin.
          </p>
        </div>
      </div>
    </main>
  );
}

async function AuthPageGate({ children }: { children: React.ReactNode }) {
  const access = await resolveDashboardAccess();

  if (access.status === "authorized") {
    redirect("/dashboard");
  }

  if (access.status === "tenant-required") {
    redirect("/tenants");
  }

  if (access.status === "unavailable") {
    return <AccessUnavailable retryHref="/login" />;
  }

  return (
    <main className="flex min-h-svh flex-col items-center justify-center bg-muted/25 px-4 py-10">
      <div className="mb-6 flex items-center gap-2.5">
        <div className="flex size-9 items-center justify-center rounded-lg bg-primary text-primary-foreground shadow-2xs">
          <Radar className="size-4" aria-hidden="true" />
        </div>
        <div className="leading-tight">
          <p className="text-sm font-semibold tracking-tight text-foreground">
            Churn Intelligence
          </p>
          <p className="text-[11px] text-muted-foreground">
            B2B Kayıp Riski Yönetimi
          </p>
        </div>
      </div>
      <div className="w-full max-w-md">{children}</div>
    </main>
  );
}

export default function AuthGroupLayout({
  children,
}: {
  children: React.ReactNode;
}) {
  return (
    <Suspense fallback={<AuthAccessFallback />}>
      <AuthPageGate>{children}</AuthPageGate>
    </Suspense>
  );
}
