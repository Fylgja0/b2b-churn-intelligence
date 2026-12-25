"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  AlertCircle,
  ArrowLeftRight,
  ChevronDown,
  Loader2,
  LogOut,
} from "lucide-react";
import { Avatar, AvatarFallback } from "@/components/ui/avatar";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { broadcastLogoutAcrossTabs } from "@/features/auth/components/session-activity-monitor";

export interface UserMenuProps {
  userEmail: string;
}

function getUserInitial(email: string): string {
  const match = email.trim().match(/[a-zA-Z0-9]/);
  return match ? match[0].toUpperCase() : "K";
}

function mapLogoutErrorStatus(status: number): string {
  if (status === 403) {
    return "Güvenlik doğrulaması başarısız oldu. Sayfayı yenileyip tekrar deneyin.";
  }

  if (status >= 500) {
    return "Uygulama servisine şu anda ulaşılamıyor. Lütfen daha sonra tekrar deneyin.";
  }

  return "Çıkış işlemi tamamlanamadı. Lütfen tekrar deneyin.";
}

export function UserMenu({ userEmail }: UserMenuProps) {
  const router = useRouter();
  const logoutInFlightRef = React.useRef(false);
  const [isLoggingOut, setIsLoggingOut] = React.useState(false);
  const [logoutError, setLogoutError] = React.useState<string | null>(null);

  const initial = getUserInitial(userEmail);

  async function handleLogout() {
    if (logoutInFlightRef.current) {
      return;
    }

    logoutInFlightRef.current = true;
    setIsLoggingOut(true);
    setLogoutError(null);

    try {
      const response = await fetch("/api/auth/logout", {
        method: "POST",
        credentials: "same-origin",
        cache: "no-store",
      });

      if (response.status !== 204) {
        setLogoutError(mapLogoutErrorStatus(response.status));
        setIsLoggingOut(false);
        logoutInFlightRef.current = false;
        return;
      }

      broadcastLogoutAcrossTabs("logout");
      router.replace("/login");
      router.refresh();
    } catch {
      setLogoutError(
        "Sunucu ile bağlantı kurulamadı. İnternet bağlantınızı kontrol edip tekrar deneyin."
      );
      setIsLoggingOut(false);
      logoutInFlightRef.current = false;
    }
  }

  return (
    <DropdownMenu
      onOpenChange={(open) => {
        if (!open && !isLoggingOut) {
          setLogoutError(null);
        }
      }}
    >
      <DropdownMenuTrigger
        aria-label="Kullanıcı menüsü"
        className="inline-flex h-9 max-w-[210px] items-center gap-2 rounded-lg border border-border/80 bg-background px-2 text-left text-sm transition-colors hover:bg-muted/60 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
      >
        <Avatar size="sm">
          <AvatarFallback className="bg-primary text-[11px] font-semibold text-primary-foreground">
            {initial}
          </AvatarFallback>
        </Avatar>
        <span className="hidden truncate text-xs font-medium text-foreground lg:inline">
          {userEmail}
        </span>
        <ChevronDown
          className="size-3.5 shrink-0 text-muted-foreground"
          aria-hidden="true"
        />
      </DropdownMenuTrigger>

      <DropdownMenuContent align="end" className="w-64">
        <DropdownMenuGroup>
          <DropdownMenuLabel className="space-y-0.5 py-2">
            <span className="block text-[11px] font-normal text-muted-foreground">
              Oturum Açık
            </span>
            <span
              className="block truncate text-xs font-semibold text-foreground"
              title={userEmail}
            >
              {userEmail}
            </span>
          </DropdownMenuLabel>
        </DropdownMenuGroup>

        <DropdownMenuSeparator />

        <DropdownMenuItem
          disabled={isLoggingOut}
          render={<Link href="/tenants" />}
        >
          <ArrowLeftRight aria-hidden="true" />
          <span>Çalışma Alanını Değiştir</span>
        </DropdownMenuItem>

        <DropdownMenuSeparator />

        <DropdownMenuItem
          variant="destructive"
          closeOnClick={false}
          disabled={isLoggingOut}
          onClick={() => {
            void handleLogout();
          }}
        >
          {isLoggingOut ? (
            <>
              <Loader2 className="animate-spin" aria-hidden="true" />
              <span>Çıkış yapılıyor...</span>
            </>
          ) : (
            <>
              <LogOut aria-hidden="true" />
              <span>Çıkış Yap</span>
            </>
          )}
        </DropdownMenuItem>

        {logoutError ? (
          <div
            role="alert"
            aria-live="assertive"
            className="mx-1 mt-1 mb-1 flex items-start gap-2 rounded-lg border border-destructive/30 bg-destructive/10 px-2.5 py-2 text-xs text-destructive"
          >
            <AlertCircle className="mt-0.5 size-3.5 shrink-0" aria-hidden="true" />
            <p className="leading-snug">{logoutError}</p>
          </div>
        ) : null}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
