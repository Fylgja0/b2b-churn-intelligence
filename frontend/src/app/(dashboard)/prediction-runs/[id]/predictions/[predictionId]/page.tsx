import type { Metadata } from "next";
import { PredictionOutcomeDetail } from "@/features/interventions/components/prediction-outcome-detail";

export const metadata: Metadata = {
  title: "Tahmin ve Gerçekleşme Sonucu",
};

export default async function PredictionOutcomeDetailPage({
  params,
}: {
  params: Promise<{ id: string; predictionId: string }>;
}) {
  const { id, predictionId } = await params;

  return (
    <PredictionOutcomeDetail
      key={`${id}:${predictionId}`}
      runId={id}
      predictionId={predictionId}
    />
  );
}
