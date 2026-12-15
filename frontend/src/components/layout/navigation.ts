import type { LucideIcon } from "lucide-react";
import {
  Activity,
  Building2,
  CreditCard,
  Layers,
  LayoutDashboard,
  ShieldAlert,
  Upload,
  Users,
} from "lucide-react";

export interface NavItem {
  title: string;
  href: string;
  icon: LucideIcon;
  description: string;
}

export interface NavGroup {
  label: string;
  items: readonly NavItem[];
}

export const DASHBOARD_NAV_GROUPS: readonly NavGroup[] = [
  {
    label: "Genel",
    items: [
      {
        title: "Genel Bakış",
        href: "/dashboard",
        icon: LayoutDashboard,
        description: "Portföy özeti, son çalıştırmalar ve öncelikli müdahaleler",
      },
    ],
  },
  {
    label: "Müşteri Yönetimi",
    items: [
      {
        title: "Hesaplar",
        href: "/accounts",
        icon: Building2,
        description: "B2B müşteri hesapları ve segment bilgileri",
      },
      {
        title: "Abonelikler",
        href: "/subscriptions",
        icon: CreditCard,
        description: "Aktif sözleşmeler, planlar ve yenileme dönemleri",
      },
      {
        title: "Veri İçe Aktarma",
        href: "/data-imports",
        icon: Upload,
        description: "CSV dosyaları ile hesap ve abonelik verilerini içe aktarın",
      },
    ],
  },
  {
    label: "Analiz",
    items: [
      {
        title: "Tahmin Çalıştırmaları",
        href: "/prediction-runs",
        icon: Activity,
        description: "Toplu risk skorlama çalıştırmaları ve işlem geçmişi",
      },
      {
        title: "Model Sürümleri",
        href: "/model-versions",
        icon: Layers,
        description: "Kayıtlı model sürümleri ve yaşam döngüsü durumları",
      },
    ],
  },
  {
    label: "Operasyon",
    items: [
      {
        title: "Müdahaleler",
        href: "/interventions",
        icon: ShieldAlert,
        description: "Müşteri elde tutma aksiyonları ve takip kayıtları",
      },
    ],
  },
  {
    label: "Ayarlar",
    items: [
      {
        title: "Üye Yönetimi",
        href: "/settings/members",
        icon: Users,
        description: "Çalışma alanı üyeleri, roller ve erişim yönetimi",
      },
    ],
  },
];

export function getActiveNavItem(pathname: string): NavItem {
  for (const group of DASHBOARD_NAV_GROUPS) {
    for (const item of group.items) {
      if (pathname === item.href || pathname.startsWith(`${item.href}/`)) {
        return item;
      }
    }
  }

  return DASHBOARD_NAV_GROUPS[0].items[0];
}
