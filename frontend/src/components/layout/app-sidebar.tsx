"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import { Radar } from "lucide-react";
import {
  Sidebar,
  SidebarContent,
  SidebarFooter,
  SidebarGroup,
  SidebarGroupContent,
  SidebarGroupLabel,
  SidebarHeader,
  SidebarMenu,
  SidebarMenuButton,
  SidebarMenuItem,
  SidebarRail,
  SidebarSeparator,
  useSidebar,
} from "@/components/ui/sidebar";
import { DASHBOARD_NAV_GROUPS } from "@/components/layout/navigation";

export function AppSidebar() {
  const pathname = usePathname();
  const { isMobile, setOpenMobile } = useSidebar();

  const handleNavigate = () => {
    if (isMobile) {
      setOpenMobile(false);
    }
  };

  return (
    <Sidebar collapsible="icon" variant="sidebar" aria-label="Ana gezinme">
      <SidebarHeader className="border-b border-sidebar-border/80 px-2 py-2.5">
        <SidebarMenu>
          <SidebarMenuItem>
            <SidebarMenuButton
              size="lg"
              tooltip="B2B Churn Intelligence"
              render={<Link href="/dashboard" onClick={handleNavigate} />}
              className="hover:bg-sidebar-accent/70"
            >
              <div className="flex size-8 shrink-0 items-center justify-center rounded-lg bg-primary text-primary-foreground shadow-2xs">
                <Radar className="size-4" aria-hidden="true" />
              </div>
              <div className="grid flex-1 text-left leading-tight">
                <span className="truncate text-sm font-semibold tracking-tight text-sidebar-foreground">
                  Churn Intelligence
                </span>
                <span className="truncate text-[11px] text-muted-foreground">
                  B2B Kayıp Riski Yönetimi
                </span>
              </div>
            </SidebarMenuButton>
          </SidebarMenuItem>
        </SidebarMenu>
      </SidebarHeader>

      <SidebarContent className="py-2">
        {DASHBOARD_NAV_GROUPS.map((group) => (
          <SidebarGroup key={group.label} className="py-1.5">
            <SidebarGroupLabel className="text-[11px] font-semibold tracking-wider text-muted-foreground/80 uppercase">
              {group.label}
            </SidebarGroupLabel>
            <SidebarGroupContent>
              <SidebarMenu className="gap-0.5">
                {group.items.map((item) => {
                  const Icon = item.icon;
                  const isActive =
                    pathname === item.href ||
                    pathname.startsWith(`${item.href}/`);

                  return (
                    <SidebarMenuItem key={item.href}>
                      <SidebarMenuButton
                        isActive={isActive}
                        tooltip={item.title}
                        aria-current={isActive ? "page" : undefined}
                        render={
                          <Link href={item.href} onClick={handleNavigate} />
                        }
                        className="h-9 rounded-lg px-2.5 text-sidebar-foreground/85 transition-colors hover:text-sidebar-foreground data-active:bg-sidebar-primary data-active:font-medium data-active:text-sidebar-primary-foreground data-active:shadow-2xs data-active:hover:bg-sidebar-primary/90 data-active:hover:text-sidebar-primary-foreground"
                      >
                        <Icon className="size-4" aria-hidden="true" />
                        <span>{item.title}</span>
                      </SidebarMenuButton>
                    </SidebarMenuItem>
                  );
                })}
              </SidebarMenu>
            </SidebarGroupContent>
          </SidebarGroup>
        ))}
      </SidebarContent>

      <SidebarSeparator className="mx-0" />

      <SidebarFooter className="p-2.5">
        <div className="flex items-center gap-2.5 rounded-lg border border-sidebar-border/80 bg-background/80 px-2.5 py-2 group-data-[collapsible=icon]:justify-center group-data-[collapsible=icon]:border-transparent group-data-[collapsible=icon]:bg-transparent group-data-[collapsible=icon]:px-0">
          <span
            aria-hidden="true"
            className="size-2 shrink-0 rounded-full bg-indigo-500 ring-4 ring-indigo-500/15"
          />
          <div className="min-w-0 flex-1 group-data-[collapsible=icon]:hidden">
            <p className="truncate text-xs font-medium text-sidebar-foreground">
              Önizleme Modu
            </p>
            <p className="truncate text-[11px] text-muted-foreground">
              Örnek veri katmanı aktif
            </p>
          </div>
        </div>
      </SidebarFooter>

      <SidebarRail aria-label="Kenar çubuğunu daralt veya genişlet" title="Kenar çubuğunu daralt veya genişlet" />
    </Sidebar>
  );
}
