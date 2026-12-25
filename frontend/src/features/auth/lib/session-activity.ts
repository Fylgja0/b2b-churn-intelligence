export const SESSION_IDLE_TIMEOUT_MS = 2 * 60 * 60 * 1000; // 2 saat
export const SESSION_ABSOLUTE_LIMIT_MS = 12 * 60 * 60 * 1000; // 12 saat
export const ACTIVITY_SYNC_THROTTLE_MS = 2 * 60 * 1000; // En fazla 2 dakikada bir sunucu senkronizasyonu
export const ACCESS_TOKEN_REFRESH_LEAD_MS = 2 * 60 * 1000; // 15 dk token bitmeden 2 dk önce yenileme
export const SESSION_CHECK_INTERVAL_MS = 30 * 1000; // Yalnızca yerel duvar saati kontrolü (ağ isteği değil)

export const SESSION_BROADCAST_CHANNEL = "ci_auth_session_events";
export const LAST_ACTIVITY_STORAGE_KEY = "ci_session_last_activity_ms";
export const ABSOLUTE_EXPIRY_STORAGE_KEY = "ci_session_absolute_expiry_ms";
export const ACCESS_EXPIRY_STORAGE_KEY = "ci_session_access_expiry_ms";
export const LOGOUT_BROADCAST_STORAGE_KEY = "ci_session_logout_ms";

export interface SessionTimerState {
  lastActivityAtMs: number;
  lastServerSyncAtMs: number;
  accessTokenExpiresAtMs: number | null;
  absoluteExpiresAtMs: number | null;
  hasUnsyncedActivity: boolean;
}

export type SessionAction =
  | { type: "none" }
  | { type: "logout"; reason: "idle_timeout" | "absolute_timeout" }
  | { type: "refresh" }
  | { type: "sync-activity" };

/**
 * Gerçek kullanıcı etkinliği (pointerdown, keydown, scroll, touchstart) olmadan
 * asla ağ isteği (heartbeat veya refresh) önermez.
 */
export function evaluateSessionAction(
  state: SessionTimerState,
  nowMs: number,
  options?: {
    idleTimeoutMs?: number;
    activityThrottleMs?: number;
    refreshLeadMs?: number;
  }
): SessionAction {
  const idleTimeoutMs = options?.idleTimeoutMs ?? SESSION_IDLE_TIMEOUT_MS;
  const activityThrottleMs =
    options?.activityThrottleMs ?? ACTIVITY_SYNC_THROTTLE_MS;
  const refreshLeadMs = options?.refreshLeadMs ?? ACCESS_TOKEN_REFRESH_LEAD_MS;

  if (
    state.absoluteExpiresAtMs !== null &&
    nowMs >= state.absoluteExpiresAtMs
  ) {
    return { type: "logout", reason: "absolute_timeout" };
  }

  if (nowMs - state.lastActivityAtMs >= idleTimeoutMs) {
    return { type: "logout", reason: "idle_timeout" };
  }

  // Hareketsiz kullanıcı için yapay heartbeat veya refresh üretilmez.
  if (!state.hasUnsyncedActivity) {
    return { type: "none" };
  }

  if (
    state.accessTokenExpiresAtMs !== null &&
    nowMs >= state.accessTokenExpiresAtMs - refreshLeadMs
  ) {
    return { type: "refresh" };
  }

  if (nowMs - state.lastServerSyncAtMs >= activityThrottleMs) {
    return { type: "sync-activity" };
  }

  return { type: "none" };
}

/**
 * Yalnızca gizli olmayan oturum zaman damgalarını (accessTokenExpiresAt, absoluteExpiresAt,
 * lastActivityAt) istemci oturum izleyicisi için başlatır. Access/refresh token hiçbir
 * koşulda saklanmaz.
 */
export function persistSessionMetadata(
  session?: {
    accessTokenExpiresAt?: string;
    absoluteExpiresAt?: string;
  } | null,
  nowMs: number = Date.now()
): void {
  if (typeof window === "undefined") {
    return;
  }

  const parsedAccess = session?.accessTokenExpiresAt
    ? Date.parse(session.accessTokenExpiresAt)
    : NaN;
  const parsedAbsolute = session?.absoluteExpiresAt
    ? Date.parse(session.absoluteExpiresAt)
    : NaN;

  try {
    window.localStorage.setItem(LAST_ACTIVITY_STORAGE_KEY, String(nowMs));
    if (Number.isFinite(parsedAccess) && parsedAccess > 0) {
      window.localStorage.setItem(
        ACCESS_EXPIRY_STORAGE_KEY,
        String(parsedAccess)
      );
    }
    if (Number.isFinite(parsedAbsolute) && parsedAbsolute > 0) {
      window.localStorage.setItem(
        ABSOLUTE_EXPIRY_STORAGE_KEY,
        String(parsedAbsolute)
      );
    }
  } catch {
    // Private browsing / quota errors ignored safely.
  }

  try {
    if (typeof BroadcastChannel !== "undefined") {
      const channel = new BroadcastChannel(SESSION_BROADCAST_CHANNEL);
      channel.postMessage({
        type: "session-updated",
        accessTokenExpiresAtMs: Number.isFinite(parsedAccess)
          ? parsedAccess
          : null,
        absoluteExpiresAtMs: Number.isFinite(parsedAbsolute)
          ? parsedAbsolute
          : null,
        lastActivityAtMs: nowMs,
      });
      channel.close();
    }
  } catch {
    // Broadcast errors ignored safely.
  }
}
