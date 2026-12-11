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

export function DashboardHeader() {
  const pathname = usePathname();
  const activeItem = getActiveNavItem(pathname);
  const isDashboardRoot = activeItem.href === "/dashboard";

  return (
    <header className="sticky top-0 z-20 flex h-14 shrink-0 items-center justify-between gap-3 border-b border-border/80 bg-background/95 px-4 backdrop-blur-sm sm:px-6">
      <div className="flex min-w-0 items-center gap-2.5">
        <SidebarTrigger
          className="-ml-1"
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

      <div className="flex shrink-0 items-center gap-3">
        <StatusBadge
          label="Örnek Veri"
          tone="demo"
          showDot
          className="hidden sm:inline-flex"
        />

        <div
          className="flex items-center gap-2.5 rounded-lg border border-border/80 bg-muted/40 px-2.5 py-1"
          aria-label="Çalışma alanı bilgisi"
        >
          <Avatar size="sm">
            <AvatarFallback className="bg-primary/10 text-[11px] font-semibold text-primary">
              <Building2 className="size-3.5" aria-hidden="true" />
            </AvatarFallback>
          </Avatar>
          <div className="hidden text-left leading-tight md:block">
            <p className="text-xs font-medium text-foreground">
              Kurumsal Çalışma Alanı
            </p>
            <p className="text-[10px] text-muted-foreground">
              B2B SaaS Önizleme
            </p>
          </div>
        </div>
      </div>
    </header>
  );
}
