"use client";

import { useEffect, useRef } from "react";
import { useRouter } from "next/navigation";
import {
  ABSOLUTE_EXPIRY_STORAGE_KEY,
  ACCESS_EXPIRY_STORAGE_KEY,
  evaluateSessionAction,
  LAST_ACTIVITY_STORAGE_KEY,
  LOGOUT_BROADCAST_STORAGE_KEY,
  SESSION_BROADCAST_CHANNEL,
  SESSION_CHECK_INTERVAL_MS,
  type SessionTimerState,
} from "@/features/auth/lib/session-activity";

type BroadcastMessage =
  | { type: "activity"; atMs: number }
  | {
      type: "session-updated";
      accessTokenExpiresAtMs: number | null;
      absoluteExpiresAtMs: number | null;
      lastActivityAtMs: number;
    }
  | { type: "logout"; reason: string };

function readNumericStorage(key: string): number | null {
  try {
    const raw = window.localStorage.getItem(key);
    if (!raw) return null;
    const parsed = Number(raw);
    return Number.isFinite(parsed) && parsed > 0 ? parsed : null;
  } catch {
    return null;
  }
}

function writeNumericStorage(key: string, value: number): void {
  try {
    window.localStorage.setItem(key, String(value));
  } catch {
    // Private browsing / quota errors ignored safely.
  }
}

function clearSessionTimestamps(): void {
  try {
    window.localStorage.removeItem(LAST_ACTIVITY_STORAGE_KEY);
    window.localStorage.removeItem(ABSOLUTE_EXPIRY_STORAGE_KEY);
    window.localStorage.removeItem(ACCESS_EXPIRY_STORAGE_KEY);
  } catch {
    // Ignore storage errors.
  }
}

export function broadcastLogoutAcrossTabs(reason = "logout"): void {
  clearSessionTimestamps();
  writeNumericStorage(LOGOUT_BROADCAST_STORAGE_KEY, Date.now());
  try {
    if (typeof BroadcastChannel !== "undefined") {
      const channel = new BroadcastChannel(SESSION_BROADCAST_CHANNEL);
      channel.postMessage({ type: "logout", reason } satisfies BroadcastMessage);
      channel.close();
    }
  } catch {
    // Ignore broadcast failures.
  }
}

async function runWithMultiTabLock<T>(
  lockName: string,
  fn: () => Promise<T>
): Promise<T> {
  if (typeof navigator !== "undefined" && "locks" in navigator && navigator.locks) {
    return navigator.locks.request(lockName, fn);
  }

  return fn();
}

export function SessionActivityMonitor() {
  const router = useRouter();
  const isLoggingOutRef = useRef(false);
  const isNetworkBusyRef = useRef(false);
  const stateRef = useRef<SessionTimerState>({
    lastActivityAtMs: 0,
    lastServerSyncAtMs: 0,
    accessTokenExpiresAtMs: null,
    absoluteExpiresAtMs: null,
    hasUnsyncedActivity: false,
  });

  useEffect(() => {
    const now = Date.now();
    const storedActivity = readNumericStorage(LAST_ACTIVITY_STORAGE_KEY);
    const storedAbsolute = readNumericStorage(ABSOLUTE_EXPIRY_STORAGE_KEY);
    const storedAccess = readNumericStorage(ACCESS_EXPIRY_STORAGE_KEY);

    stateRef.current = {
      lastActivityAtMs: storedActivity && storedActivity <= now ? storedActivity : now,
      lastServerSyncAtMs: now,
      accessTokenExpiresAtMs: storedAccess,
      absoluteExpiresAtMs: storedAbsolute,
      hasUnsyncedActivity: false,
    };

    if (!storedActivity) {
      writeNumericStorage(LAST_ACTIVITY_STORAGE_KEY, now);
    }

    let channel: BroadcastChannel | null = null;
    try {
      if (typeof BroadcastChannel !== "undefined") {
        channel = new BroadcastChannel(SESSION_BROADCAST_CHANNEL);
      }
    } catch {
      channel = null;
    }

    const redirectToLogin = (reason: string) => {
      if (isLoggingOutRef.current) return;
      isLoggingOutRef.current = true;
      clearSessionTimestamps();
      router.replace(`/login?reason=${encodeURIComponent(reason)}`);
      router.refresh();
    };

    const performLogout = async (reason: "idle_timeout" | "absolute_timeout") => {
      if (isLoggingOutRef.current) return;
      isLoggingOutRef.current = true;

      try {
        await fetch("/api/auth/logout", {
          method: "POST",
          credentials: "same-origin",
          cache: "no-store",
        });
      } catch {
        // Ağ hatasında bile istemci yönlendirilir.
      }

      broadcastLogoutAcrossTabs(reason);
      router.replace(`/login?reason=${encodeURIComponent(reason)}`);
      router.refresh();
    };

    const syncOrRefresh = async (mode: "refresh" | "sync-activity") => {
      if (isNetworkBusyRef.current || isLoggingOutRef.current) return;
      isNetworkBusyRef.current = true;

      try {
        await runWithMultiTabLock("ci_auth_session_network", async () => {
          const endpoint =
            mode === "refresh" ? "/api/auth/refresh" : "/api/auth/activity";
          const response = await fetch(endpoint, {
            method: "POST",
            credentials: "same-origin",
            cache: "no-store",
          });

          if (response.status === 401) {
            broadcastLogoutAcrossTabs("session_expired");
            redirectToLogin("session_expired");
            return;
          }

          if (!response.ok) {
            return;
          }

          const payload = (await response.json()) as {
            session?: {
              accessTokenExpiresAt?: string;
              absoluteExpiresAt?: string;
            };
            absoluteExpiresAt?: string;
          };

          const syncedNow = Date.now();
          const accessExpStr = payload.session?.accessTokenExpiresAt;
          const absExpStr =
            payload.session?.absoluteExpiresAt ?? payload.absoluteExpiresAt;

          const parsedAccess = accessExpStr ? Date.parse(accessExpStr) : NaN;
          const parsedAbs = absExpStr ? Date.parse(absExpStr) : NaN;

          if (Number.isFinite(parsedAccess)) {
            stateRef.current.accessTokenExpiresAtMs = parsedAccess;
            writeNumericStorage(ACCESS_EXPIRY_STORAGE_KEY, parsedAccess);
          }

          if (Number.isFinite(parsedAbs)) {
            stateRef.current.absoluteExpiresAtMs = parsedAbs;
            writeNumericStorage(ABSOLUTE_EXPIRY_STORAGE_KEY, parsedAbs);
          }

          stateRef.current.lastServerSyncAtMs = syncedNow;
          stateRef.current.hasUnsyncedActivity = false;

          channel?.postMessage({
            type: "session-updated",
            accessTokenExpiresAtMs: stateRef.current.accessTokenExpiresAtMs,
            absoluteExpiresAtMs: stateRef.current.absoluteExpiresAtMs,
            lastActivityAtMs: stateRef.current.lastActivityAtMs,
          } satisfies BroadcastMessage);
        });
      } catch {
        // Geçici ağ hatalarında mevcut oturum bozulmaz, sonraki etkinlikte tekrar denenir.
      } finally {
        isNetworkBusyRef.current = false;
      }
    };

    const evaluateNow = () => {
      if (isLoggingOutRef.current) return;

      // Diğer sekmelerden gelen daha güncel aktiviteyi oku
      const sharedActivity = readNumericStorage(LAST_ACTIVITY_STORAGE_KEY);
      if (sharedActivity && sharedActivity > stateRef.current.lastActivityAtMs) {
        stateRef.current.lastActivityAtMs = sharedActivity;
      }

      const action = evaluateSessionAction(stateRef.current, Date.now());
      if (action.type === "logout") {
        void performLogout(action.reason);
      } else if (action.type === "refresh") {
        void syncOrRefresh("refresh");
      } else if (action.type === "sync-activity") {
        void syncOrRefresh("sync-activity");
      }
    };

    const onRealUserActivity = () => {
      if (isLoggingOutRef.current) return;
      const activityAt = Date.now();

      // Önce hareketsizlik veya mutlak sınır aşılmış mı kontrol et
      const preCheck = evaluateSessionAction(stateRef.current, activityAt);
      if (preCheck.type === "logout") {
        void performLogout(preCheck.reason);
        return;
      }

      const deltaSinceLast = activityAt - stateRef.current.lastActivityAtMs;
      stateRef.current.lastActivityAtMs = activityAt;
      stateRef.current.hasUnsyncedActivity = true;

      if (deltaSinceLast >= 5_000) {
        writeNumericStorage(LAST_ACTIVITY_STORAGE_KEY, activityAt);
        channel?.postMessage({
          type: "activity",
          atMs: activityAt,
        } satisfies BroadcastMessage);
      }

      evaluateNow();
    };

    const onVisibilityOrFocus = () => {
      if (document.visibilityState === "visible") {
        evaluateNow();
      }
    };

    const onBroadcast = (event: MessageEvent<BroadcastMessage>) => {
      const msg = event.data;
      if (!msg || typeof msg !== "object") return;

      if (msg.type === "logout") {
        redirectToLogin(msg.reason || "logout");
        return;
      }

      if (msg.type === "activity" && msg.atMs > stateRef.current.lastActivityAtMs) {
        stateRef.current.lastActivityAtMs = msg.atMs;
      }

      if (msg.type === "session-updated") {
        if (msg.accessTokenExpiresAtMs) {
          stateRef.current.accessTokenExpiresAtMs = msg.accessTokenExpiresAtMs;
        }
        if (msg.absoluteExpiresAtMs) {
          stateRef.current.absoluteExpiresAtMs = msg.absoluteExpiresAtMs;
        }
        if (msg.lastActivityAtMs > stateRef.current.lastActivityAtMs) {
          stateRef.current.lastActivityAtMs = msg.lastActivityAtMs;
        }
        stateRef.current.lastServerSyncAtMs = Date.now();
        stateRef.current.hasUnsyncedActivity = false;
      }
    };

    const onStorage = (event: StorageEvent) => {
      if (event.key === LOGOUT_BROADCAST_STORAGE_KEY && event.newValue) {
        redirectToLogin("logout");
      } else if (event.key === LAST_ACTIVITY_STORAGE_KEY && event.newValue) {
        const parsed = Number(event.newValue);
        if (Number.isFinite(parsed) && parsed > stateRef.current.lastActivityAtMs) {
          stateRef.current.lastActivityAtMs = parsed;
        }
      }
    };

    window.addEventListener("pointerdown", onRealUserActivity, { passive: true });
    window.addEventListener("keydown", onRealUserActivity, { passive: true });
    window.addEventListener("scroll", onRealUserActivity, { passive: true });
    window.addEventListener("touchstart", onRealUserActivity, { passive: true });
    document.addEventListener("visibilitychange", onVisibilityOrFocus);
    window.addEventListener("focus", onVisibilityOrFocus);
    window.addEventListener("storage", onStorage);
    channel?.addEventListener("message", onBroadcast);

    // Yalnızca yerel duvar saati süre kontrolü (hareketsizken ağ isteği GÖNDERMEZ)
    const intervalId = window.setInterval(evaluateNow, SESSION_CHECK_INTERVAL_MS);

    return () => {
      window.clearInterval(intervalId);
      window.removeEventListener("pointerdown", onRealUserActivity);
      window.removeEventListener("keydown", onRealUserActivity);
      window.removeEventListener("scroll", onRealUserActivity);
      window.removeEventListener("touchstart", onRealUserActivity);
      document.removeEventListener("visibilitychange", onVisibilityOrFocus);
      window.removeEventListener("focus", onVisibilityOrFocus);
      window.removeEventListener("storage", onStorage);
      channel?.removeEventListener("message", onBroadcast);
      channel?.close();
    };
  }, [router]);

  return null;
}
