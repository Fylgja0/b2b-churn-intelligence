"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import { Building2 } from "lucide-react";
import { Avatar, AvatarFallback } from "@/components/ui/avatar";
import {
  Breadcrumb,
  BreadcrumbItem,
  BreadcrumbLink,
  BreadcrumbList,
  BreadcrumbPage,
  BreadcrumbSeparator,
} from "@/components/ui/breadcrumb";
import { Separator } from "@/components/ui/separator";
import { SidebarTrigger } from "@/components/ui/sidebar";
import { StatusBadge } from "@/components/shared/status-badge";
import { getActiveNavItem } from "@/components/layout/navigation";
import { UserMenu } from "@/features/auth/components/user-menu";
import type { TenantRole, TenantSummaryResponse } from "@/types/tenant";

const TENANT_ROLE_LABELS: Record<TenantRole, string> = {
  owner: "Sahip",
  admin: "Yönetici",
  analyst: "Analist",
  viewer: "Görüntüleyici",
};

export interface DashboardHeaderProps {
  userEmail: string;
  activeTenant: TenantSummaryResponse;
}

export function DashboardHeader({
  userEmail,
  activeTenant,
}: DashboardHeaderProps) {
  const pathname = usePathname();
  const activeItem = getActiveNavItem(pathname);
  const isDashboardRoot = activeItem.href === "/dashboard";
  const roleLabel = TENANT_ROLE_LABELS[activeTenant.role];

  return (
    <header className="sticky top-0 z-20 flex h-14 shrink-0 items-center justify-between gap-2 border-b border-border/80 bg-background/95 px-4 backdrop-blur-sm sm:gap-3 sm:px-6">
      <div className="flex min-w-0 items-center gap-2.5">
        <SidebarTrigger
          className="-ml-1 shrink-0"
          aria-label="Kenar çubuğunu aç veya kapat"
          title="Kenar çubuğunu aç veya kapat"
        />
        <Separator
          orientation="vertical"
          className="mr-1 h-4 bg-border/90"
        />
        <Breadcrumb aria-label="Sayfa konumu" className="min-w-0">
          <BreadcrumbList className="flex-nowrap">
            {!isDashboardRoot ? (
              <>
                <BreadcrumbItem className="shrink-0">
                  <BreadcrumbLink
                    render={<Link href="/dashboard" />}
                    className="text-xs font-medium text-muted-foreground hover:text-foreground"
                  >
                    Genel Bakış
                  </BreadcrumbLink>
                </BreadcrumbItem>
                <BreadcrumbSeparator className="shrink-0" />
              </>
            ) : null}
            <BreadcrumbItem className="min-w-0">
              <BreadcrumbPage className="truncate text-sm font-medium text-foreground">
                {activeItem.title}
              </BreadcrumbPage>
            </BreadcrumbItem>
          </BreadcrumbList>
        </Breadcrumb>
      </div>

      <div className="flex shrink-0 items-center gap-2 sm:gap-2.5">
        <StatusBadge
          label="Örnek Veri"
          tone="demo"
          showDot
          className="hidden xl:inline-flex"
        />

        <div
          className="flex max-w-[150px] items-center gap-2 rounded-lg border border-border/80 bg-muted/40 px-2 py-1 sm:max-w-[200px] sm:px-2.5"
          aria-label={`Aktif çalışma alanı: ${activeTenant.name}, Rol: ${roleLabel}`}
          title={`${activeTenant.name} (${roleLabel})`}
        >
          <Avatar size="sm" className="shrink-0">
            <AvatarFallback className="bg-primary/10 text-[11px] font-semibold text-primary">
              <Building2 className="size-3.5" aria-hidden="true" />
            </AvatarFallback>
          </Avatar>
          <div className="hidden min-w-0 text-left leading-tight sm:block">
            <p className="truncate text-xs font-medium text-foreground">
              {activeTenant.name}
            </p>
            <p className="truncate text-[10px] text-muted-foreground">
              {roleLabel}
            </p>
          </div>
        </div>

        <UserMenu userEmail={userEmail} />
      </div>
    </header>
  );
}
