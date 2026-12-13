import type { Metadata } from "next";
import { RecommendationDetail } from "@/features/interventions/components/recommendation-detail";

export const metadata: Metadata = {
  title: "Müdahale Önerisi Detayı",
};

export default async function RecommendationDetailPage({
  params,
}: {
  params: Promise<{ id: string; recommendationId: string }>;
}) {
  const { id, recommendationId } = await params;

  return (
    <RecommendationDetail
      key={`${id}:${recommendationId}`}
      runId={id}
      recommendationId={recommendationId}
    />
  );
}
