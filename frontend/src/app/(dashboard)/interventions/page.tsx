import type { Metadata } from "next";
import { InterventionsWorkspace } from "@/features/interventions/components/interventions-workspace";

export const metadata: Metadata = {
  title: "Müdahaleler",
};

export default async function InterventionsPage({
  searchParams,
}: {
  searchParams: Promise<{ runId?: string | string[] }>;
}) {
  const resolved = await searchParams;
  const initialRunId =
    typeof resolved.runId === "string" ? resolved.runId : undefined;

  return <InterventionsWorkspace initialRunId={initialRunId} />;
}
