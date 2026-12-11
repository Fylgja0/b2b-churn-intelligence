import type { Metadata } from "next";
import { Building2 } from "lucide-react";
import { PlaceholderPage } from "@/components/shared/placeholder-page";

export const metadata: Metadata = {
  title: "Hesaplar",
};

export default function AccountsPage() {
  return (
    <PlaceholderPage
      title="Hesaplar"
      description="B2B müşteri hesaplarını, segment bilgilerini ve risk durumlarını tek bir listeden yönetin."
      sectionLabel="Müşteri Yönetimi"
      icon={Building2}
      plannedCapabilities={[
        "Segment, sektör ve risk düzeyine göre hesap listeleme ve filtreleme",
        "Hesap detay görünümünde abonelik özeti ve müdahale geçmişi",
        "Yeni müşteri hesabı ekleme ve temel hesap bilgilerini güncelleme",
      ]}
      nextStepNote="Hesap yönetimi API uç noktaları bağlandığında bu ekranda aranabilir ve filtrelenebilir kurumsal hesap tablosu yer alacaktır."
    />
  );
}
