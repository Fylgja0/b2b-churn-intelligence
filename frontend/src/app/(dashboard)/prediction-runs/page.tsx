import type { Metadata } from "next";
import { PredictionRunsWorkspace } from "@/features/prediction-runs/components/prediction-runs-workspace";

export const metadata: Metadata = {
  title: "Tahmin Çalıştırmaları",
};

export default function PredictionRunsPage() {
  return <PredictionRunsWorkspace />;
}
