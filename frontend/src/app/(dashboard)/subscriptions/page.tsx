import type { Metadata } from "next";
import { CreditCard } from "lucide-react";
import { PlaceholderPage } from "@/components/shared/placeholder-page";

export const metadata: Metadata = {
  title: "Abonelikler",
};

export default function SubscriptionsPage() {
  return (
    <PlaceholderPage
      title="Abonelikler"
      description="Aktif B2B abonelik planlarını, sözleşme dönemlerini ve yaklaşan yenileme tarihlerini takip edin."
      sectionLabel="Müşteri Yönetimi"
      icon={CreditCard}
      plannedCapabilities={[
        "Aktif, yenileme yaklaşan ve iptal edilen abonelik kayıtlarının takibi",
        "Plan kademesi, dönem ve sözleşme bitiş tarihine göre görünüm",
        "Hesap bazlı abonelik değişiklik geçmişinin incelenmesi",
      ]}
      nextStepNote="Abonelik veri modeli servis katmanına bağlandığında yenileme takvimi ve plan dağılımları bu ekrandan izlenebilecektir."
    />
  );
}
