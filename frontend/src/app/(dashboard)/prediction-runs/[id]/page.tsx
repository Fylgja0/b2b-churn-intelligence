import type { Metadata } from "next";
import { PredictionRunDetail } from "@/features/prediction-runs/components/prediction-run-detail";

export const metadata: Metadata = {
  title: "Tahmin Çalıştırması Detayı",
};

export default async function PredictionRunDetailPage({
  params,
}: {
  params: Promise<{ id: string }>;
}) {
  const { id } = await params;

  return <PredictionRunDetail key={id} runId={id} />;
}
