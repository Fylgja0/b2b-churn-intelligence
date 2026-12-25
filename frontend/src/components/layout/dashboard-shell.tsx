"use client";

import type * as React from "react";
import { SidebarInset, SidebarProvider } from "@/components/ui/sidebar";
import { TooltipProvider } from "@/components/ui/tooltip";
import { AppSidebar } from "@/components/layout/app-sidebar";
import { DashboardHeader } from "@/components/layout/dashboard-header";
import { SessionActivityMonitor } from "@/features/auth/components/session-activity-monitor";
import { TenantPermissionsProvider } from "@/features/tenants/components/tenant-permissions-provider";
import type { TenantSummaryResponse } from "@/types/tenant";

export interface DashboardShellProps {
  userId?: string;
  userEmail: string;
  activeTenant: TenantSummaryResponse;
  children: React.ReactNode;
}

export function DashboardShell({
  userId,
  userEmail,
  activeTenant,
  children,
}: DashboardShellProps) {
  return (
    <TenantPermissionsProvider role={activeTenant.role} userId={userId}>
      <SessionActivityMonitor />
      <TooltipProvider delay={150}>
        <SidebarProvider defaultOpen>
          <AppSidebar />
          <SidebarInset className="min-w-0 bg-muted/25">
            <DashboardHeader
              userEmail={userEmail}
              activeTenant={activeTenant}
            />
            <div className="mx-auto w-full max-w-7xl flex-1 px-4 py-6 sm:px-6 lg:px-8">
              {children}
            </div>
          </SidebarInset>
        </SidebarProvider>
      </TooltipProvider>
    </TenantPermissionsProvider>
  );
}
