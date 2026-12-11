"use client";

import type * as React from "react";
import { SidebarInset, SidebarProvider } from "@/components/ui/sidebar";
import { TooltipProvider } from "@/components/ui/tooltip";
import { AppSidebar } from "@/components/layout/app-sidebar";
import { DashboardHeader } from "@/components/layout/dashboard-header";
import type { TenantSummaryResponse } from "@/types/tenant";

export interface DashboardShellProps {
  userEmail: string;
  activeTenant: TenantSummaryResponse;
  children: React.ReactNode;
}

export function DashboardShell({
  userEmail,
  activeTenant,
  children,
}: DashboardShellProps) {
  return (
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
  );
}
