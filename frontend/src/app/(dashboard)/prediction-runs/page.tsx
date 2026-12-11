import type { Metadata } from "next";
import { Activity } from "lucide-react";
import { PlaceholderPage } from "@/components/shared/placeholder-page";

export const metadata: Metadata = {
  title: "Tahmin Çalıştırmaları",
};

export default function PredictionRunsPage() {
  return (
    <PlaceholderPage
      title="Tahmin Çalıştırmaları"
      description="Toplu kayıp riski tahmin çalıştırmalarını, işlem durumlarını ve çalıştırma detaylarını izleyin."
      sectionLabel="Analiz"
      icon={Activity}
      plannedCapabilities={[
        "Çalıştırma geçmişi, durum takibi ve değerlendirilen hesap sayılarının listelenmesi",
        "Her çalıştırma için kullanılan model sürümü ve zaman damgası detayları",
        "Çalıştırma çıktılarının hesap bazlı inceleme ekranlarına bağlanması",
      ]}
      nextStepNote="Backend orkestrasyon ve ML tahmin servisi bağlandığında yeni çalıştırma başlatma ve sonuç inceleme akışları burada yer alacaktır."
    />
  );
}
