"use client";

import { useEffect, useRef } from "react";
import { useRouter } from "next/navigation";
import { Loader2 } from "lucide-react";
import {
  ABSOLUTE_EXPIRY_STORAGE_KEY,
  ACCESS_EXPIRY_STORAGE_KEY,
  LAST_ACTIVITY_STORAGE_KEY,
} from "@/features/auth/lib/session-activity";

export function SessionRestoreGate() {
  const router = useRouter();
  const attemptedRef = useRef(false);

  useEffect(() => {
    if (attemptedRef.current) return;
    attemptedRef.current = true;

    const restore = async () => {
      try {
        const response = await fetch("/api/auth/refresh", {
          method: "POST",
          credentials: "same-origin",
          cache: "no-store",
        });

        if (response.ok) {
          try {
            const payload = (await response.json()) as {
              session?: {
                accessTokenExpiresAt?: string;
                absoluteExpiresAt?: string;
              };
            };
            const now = Date.now();
            window.localStorage.setItem(LAST_ACTIVITY_STORAGE_KEY, String(now));
            if (payload.session?.accessTokenExpiresAt) {
              const ms = Date.parse(payload.session.accessTokenExpiresAt);
              if (Number.isFinite(ms)) {
                window.localStorage.setItem(ACCESS_EXPIRY_STORAGE_KEY, String(ms));
              }
            }
            if (payload.session?.absoluteExpiresAt) {
              const ms = Date.parse(payload.session.absoluteExpiresAt);
              if (Number.isFinite(ms)) {
                window.localStorage.setItem(ABSOLUTE_EXPIRY_STORAGE_KEY, String(ms));
              }
            }
          } catch {
            // Storage metadata update is best-effort.
          }

          router.refresh();
          return;
        }
      } catch {
        // Fall through to login redirect.
      }

      router.replace("/login?reason=session_expired");
      router.refresh();
    };

    void restore();
  }, [router]);

  return (
    <main className="flex min-h-screen items-center justify-center bg-background p-6">
      <div className="flex items-center gap-2.5 text-sm text-muted-foreground">
        <Loader2 className="size-4 animate-spin" aria-hidden="true" />
        <span>Oturumunuz doğrulanıyor...</span>
      </div>
    </main>
  );
}
