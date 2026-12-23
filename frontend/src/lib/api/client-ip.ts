/**
 * Extracts a trusted client IP address ONLY from platform-overwritten edge headers
 * (e.g. Vercel's `x-vercel-forwarded-for` or `x-real-ip`).
 *
 * Intentionally NEVER reads `x-forwarded-for`, because clients can spoof its
 * leftmost entries when behind arbitrary proxies. If no trusted platform header
 * is present, returns `undefined` so the backend safely falls back to
 * `HttpContext.Connection.RemoteIpAddress`.
 */
export function extractIncomingClientIp(request: Request): string | undefined {
  const vercelForwardedFor = request.headers
    .get("x-vercel-forwarded-for")
    ?.trim();
  if (vercelForwardedFor) {
    // Vercel Edge sets a single verified client IP in x-vercel-forwarded-for.
    const candidate = vercelForwardedFor.split(",")[0]?.trim();
    if (candidate) {
      return candidate;
    }
  }

  const realIp = request.headers.get("x-real-ip")?.trim();
  if (realIp) {
    return realIp;
  }

  return undefined;
}
