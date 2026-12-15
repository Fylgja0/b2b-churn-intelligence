import {
  bffJsonResponse,
  handleBffError,
  requireBffSessionAndTenant,
} from "@/lib/api/bff-route-helpers";
import { getDashboardSummary } from "@/lib/dashboard/service";

export async function GET() {
  const session = await requireBffSessionAndTenant();
  if (!session.ok) {
    return session.response;
  }

  try {
    const summary = await getDashboardSummary(
      session.accessToken,
      session.tenantId
    );
    return bffJsonResponse(summary, 200);
  } catch (error) {
    return handleBffError(error);
  }
}
