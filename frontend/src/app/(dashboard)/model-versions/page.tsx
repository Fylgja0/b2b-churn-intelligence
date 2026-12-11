import type { Metadata } from "next";
import { Layers } from "lucide-react";
import { PlaceholderPage } from "@/components/shared/placeholder-page";

export const metadata: Metadata = {
  title: "Model Sürümleri",
};

export default function ModelVersionsPage() {
  return (
    <PlaceholderPage
      title="Model Sürümleri"
      description="Kayıtlı kayıp tahmini model sürümlerini, yaşam döngüsü durumlarını ve sürüm notlarını takip edin."
      sectionLabel="Analiz"
      icon={Layers}
      plannedCapabilities={[
        "Model sürüm kataloğu ve taslak, değerlendirme veya aktif durum etiketleri",
        "Her sürümün oluşturma tarihi, eğitim kapsamı ve sürüm açıklamaları",
        "Tahmin çalıştırmaları ile ilişkili model sürümü izlenebilirliği",
      ]}
      nextStepNote="ML kayıt defteri ve backend entegrasyonu tamamlandığında doğrulanmış model sürüm bilgileri yalnızca gerçek servis verileriyle burada görüntülenecektir."
    />
  );
}
