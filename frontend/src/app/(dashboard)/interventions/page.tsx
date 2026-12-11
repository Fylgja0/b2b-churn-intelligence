import type { Metadata } from "next";
import { ShieldAlert } from "lucide-react";
import { PlaceholderPage } from "@/components/shared/placeholder-page";

export const metadata: Metadata = {
  title: "Müdahaleler",
};

export default function InterventionsPage() {
  return (
    <PlaceholderPage
      title="Müdahaleler"
      description="Yüksek riskli B2B hesaplar için planlanan müşteri elde tutma aksiyonlarını ve ekip atamalarını yönetin."
      sectionLabel="Operasyon"
      icon={ShieldAlert}
      plannedCapabilities={[
        "Açık, incelemede ve tamamlanan müdahale kayıtlarının öncelik sırasıyla takibi",
        "Sorumlu müşteri başarısı ekibi, hedef tarih ve aksiyon notları",
        "Hesap ve tahmin çalıştırması kayıtlarıyla doğrudan ilişkilendirme",
      ]}
      nextStepNote="Operasyon iş akışları ve backend uç noktaları eklendiğinde müdahale oluşturma, durum güncelleme ve sonuç takibi bu sayfada aktif hale gelecektir."
    />
  );
}
