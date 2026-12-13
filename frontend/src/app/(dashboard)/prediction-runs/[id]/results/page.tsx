import type { Metadata } from "next";
import { PredictionRunResults } from "@/features/prediction-runs/components/prediction-run-results";

export const metadata: Metadata = {
  title: "Tahmin Sonuçları",
};

export default async function PredictionRunResultsPage({
  params,
}: {
  params: Promise<{ id: string }>;
}) {
  const { id } = await params;

  return <PredictionRunResults key={id} runId={id} />;
}
