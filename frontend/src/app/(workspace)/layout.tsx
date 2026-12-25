import { Suspense } from "react";
import type * as React from "react";
import { redirect } from "next/navigation";
import { Radar } from "lucide-react";
import { AccessUnavailable } from "@/components/shared/access-unavailable";
import { SessionActivityMonitor } from "@/features/auth/components/session-activity-monitor";
import { SessionRestoreGate } from "@/features/auth/components/session-restore-gate";
import { resolveRequestSession } from "@/lib/auth/guards";

function WorkspaceAccessFallback() {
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
            Oturum doğrulanıyor
          </p>
          <p className="text-xs text-muted-foreground">
            Çalışma alanı ekranı hazırlanıyor.
          </p>
        </div>
      </div>
    </main>
  );
}

async function WorkspaceAccessGate({
  children,
}: {
  children: React.ReactNode;
}) {
  const session = await resolveRequestSession();

  if (session.status === "refresh-required") {
    return <SessionRestoreGate />;
  }

  if (session.status === "unauthenticated") {
    redirect("/login");
  }

  if (session.status === "unavailable") {
    return <AccessUnavailable retryHref="/tenants" />;
  }

  return (
    <div className="flex min-h-svh flex-col bg-muted/25">
      <SessionActivityMonitor />
      <header className="border-b border-border/80 bg-background/95 px-4 py-3.5 sm:px-6">
        <div className="mx-auto flex w-full max-w-4xl items-center gap-2.5">
          <div className="flex size-8 shrink-0 items-center justify-center rounded-lg bg-primary text-primary-foreground shadow-2xs">
            <Radar className="size-4" aria-hidden="true" />
          </div>
          <div className="leading-tight">
            <p className="text-sm font-semibold tracking-tight text-foreground">
              Churn Intelligence
            </p>
            <p className="text-[11px] text-muted-foreground">
              Çalışma Alanı Yönetimi
            </p>
          </div>
        </div>
      </header>
      <main className="mx-auto flex w-full max-w-4xl flex-1 flex-col justify-center px-4 py-10 sm:px-6">
        {children}
      </main>
    </div>
  );
}

export default function WorkspaceGroupLayout({
  children,
}: {
  children: React.ReactNode;
}) {
  return (
    <Suspense fallback={<WorkspaceAccessFallback />}>
      <WorkspaceAccessGate>{children}</WorkspaceAccessGate>
    </Suspense>
  );
}
