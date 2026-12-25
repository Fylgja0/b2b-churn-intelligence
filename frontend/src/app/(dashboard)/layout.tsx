import { Suspense } from "react";
import type * as React from "react";
import { redirect } from "next/navigation";
import { DashboardShell } from "@/components/layout/dashboard-shell";
import { AccessUnavailable } from "@/components/shared/access-unavailable";
import { SessionRestoreGate } from "@/features/auth/components/session-restore-gate";
import { resolveDashboardAccess } from "@/lib/auth/guards";

function DashboardAccessFallback() {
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
            Erişim doğrulanıyor
          </p>
          <p className="text-xs text-muted-foreground">
            Oturum ve aktif çalışma alanı kontrol ediliyor.
          </p>
        </div>
      </div>
    </main>
  );
}

async function DashboardAccessGate({
  children,
}: {
  children: React.ReactNode;
}) {
  const access = await resolveDashboardAccess();

  if (access.status === "refresh-required") {
    return <SessionRestoreGate />;
  }

  if (access.status === "unauthenticated") {
    redirect("/login");
  }

  if (access.status === "tenant-required") {
    redirect("/tenants");
  }

  if (access.status === "unavailable") {
    return <AccessUnavailable retryHref="/dashboard" />;
  }

  return (
    <DashboardShell
      userId={access.user.id}
      userEmail={access.user.email}
      activeTenant={access.tenant}
    >
      {children}
    </DashboardShell>
  );
}

export default function DashboardGroupLayout({
  children,
}: {
  children: React.ReactNode;
}) {
  return (
    <Suspense fallback={<DashboardAccessFallback />}>
      <DashboardAccessGate>{children}</DashboardAccessGate>
    </Suspense>
  );
}
