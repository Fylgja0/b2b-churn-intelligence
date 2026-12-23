import { readFile } from "node:fs/promises";
import path from "node:path";
import { NextResponse } from "next/server";

const ALLOWED_SAMPLE_FILES = new Set([
  "plans.csv",
  "accounts.csv",
  "subscriptions.csv",
]);

export async function GET(
  _request: Request,
  context: { params: Promise<{ filename: string }> }
): Promise<NextResponse> {
  const { filename } = await context.params;
  if (!ALLOWED_SAMPLE_FILES.has(filename)) {
    return NextResponse.json(
      {
        status: 404,
        title: "Dosya bulunamadı.",
        detail: "Yalnızca izin verilen örnek CSV dosyaları indirilebilir.",
      },
      { status: 404, headers: { "Cache-Control": "no-store" } }
    );
  }

  try {
    const filePath = path.join(process.cwd(), "public", "samples", filename);
    const content = await readFile(filePath, "utf-8");

    return new NextResponse(content, {
      status: 200,
      headers: {
        "Content-Type": "text/csv; charset=utf-8",
        "Content-Disposition": `attachment; filename="${filename}"`,
        "Cache-Control": "public, max-age=3600",
      },
    });
  } catch {
    return NextResponse.json(
      {
        status: 404,
        title: "Örnek dosya okunamadı.",
        detail: "İstenen örnek CSV dosyası sunucuda bulunamadı.",
      },
      { status: 404, headers: { "Cache-Control": "no-store" } }
    );
  }
}
