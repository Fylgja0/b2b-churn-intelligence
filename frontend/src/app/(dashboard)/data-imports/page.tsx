import type { Metadata } from "next";
import { DataImportWorkspace } from "@/features/data-imports/components/data-import-workspace";

export const metadata: Metadata = {
  title: "Veri İçe Aktarma",
};

export default function DataImportsPage() {
  return <DataImportWorkspace />;
}
