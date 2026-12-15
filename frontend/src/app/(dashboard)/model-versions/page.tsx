import type { Metadata } from "next";
import { ModelVersionsWorkspace } from "@/features/model-versions/components/model-versions-workspace";

export const metadata: Metadata = {
  title: "Model Sürümleri",
};

export default function ModelVersionsPage() {
  return <ModelVersionsWorkspace />;
}
