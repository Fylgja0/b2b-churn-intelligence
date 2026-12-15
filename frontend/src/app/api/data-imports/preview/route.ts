import { handleDataImportRoute } from "@/lib/data-imports/service";

export async function POST(request: Request) {
  return handleDataImportRoute(request, "preview");
}
