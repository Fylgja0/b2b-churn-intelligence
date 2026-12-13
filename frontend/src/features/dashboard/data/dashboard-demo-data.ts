import type { StatusTone } from "@/components/shared/status-badge";

export type DashboardMetricId =
  | "total-accounts"
  | "active-subscriptions"
  | "high-risk-accounts"
  | "open-interventions";

export interface DashboardDemoMetric {
  id: DashboardMetricId;
  title: string;
  value: string;
  description: string;
  metaLabel: string;
  tone: "default" | "info" | "warning" | "danger";
}

export interface DemoPredictionRun {
  id: string;
  runCode: string;
  periodLabel: string;
  modelVersion: string;
  evaluatedAccounts: number;
  statusLabel: string;
  statusTone: StatusTone;
  executedAt: string;
}

export interface DemoPriorityIntervention {
  id: string;
  accountName: string;
  segment: string;
  priorityLabel: string;
  priorityTone: StatusTone;
  statusLabel: string;
  statusTone: StatusTone;
  ownerTeam: string;
  actionSummary: string;
  dueDate: string;
}

export interface DashboardNextStep {
  title: string;
  description: string;
  href: string;
  ctaLabel: string;
}

export const DASHBOARD_DEMO_NOTICE = {
  badge: "Örnek Veri Önizlemesi",
  title: "Bu ekrandaki veriler yalnızca arayüz önizlemesi içindir",
  description:
    "Gösterilen hesap sayıları, tahmin çalıştırmaları ve müdahale kayıtları örnek verilerden oluşur. Gerçek müşteri verilerini veya doğrulanmış model sonuçlarını temsil etmez.",
} as const;

export const DASHBOARD_KPI_METRICS: readonly DashboardDemoMetric[] = [
  {
    id: "total-accounts",
    title: "Toplam Hesap",
    value: "248",
    description: "Örnek B2B portföyünde izlenen kayıtlı müşteri hesabı.",
    metaLabel: "Örnek veri",
    tone: "default",
  },
  {
    id: "active-subscriptions",
    title: "Aktif Abonelik",
    value: "214",
    description: "Geçerli sözleşme dönemi devam eden örnek abonelik kaydı.",
    metaLabel: "Örnek veri",
    tone: "info",
  },
  {
    id: "high-risk-accounts",
    title: "Yüksek Riskli Hesap",
    value: "19",
    description: "Yakın takip gerektiren örnek yüksek öncelikli hesap grubu.",
    metaLabel: "Örnek veri",
    tone: "danger",
  },
  {
    id: "open-interventions",
    title: "Açık Müdahale",
    value: "12",
    description: "Müşteri başarı ekiplerine atanmış devam eden örnek aksiyon.",
    metaLabel: "Örnek veri",
    tone: "warning",
  },
];

export const RECENT_PREDICTION_RUNS: readonly DemoPredictionRun[] = [
  {
    id: "run-01",
    runCode: "ORN-2026-041",
    periodLabel: "Aylık Portföy Taraması",
    modelVersion: "taslak-v0.3",
    evaluatedAccounts: 214,
    statusLabel: "Tamamlandı",
    statusTone: "success",
    executedAt: "10 Ara 2026, 09:15",
  },
  {
    id: "run-02",
    runCode: "ORN-2026-040",
    periodLabel: "Kurumsal Segment Kontrolü",
    modelVersion: "taslak-v0.3",
    evaluatedAccounts: 64,
    statusLabel: "Tamamlandı",
    statusTone: "success",
    executedAt: "08 Ara 2026, 14:40",
  },
  {
    id: "run-03",
    runCode: "ORN-2026-039",
    periodLabel: "Yenileme Dönemi Önizlemesi",
    modelVersion: "taslak-v0.2",
    evaluatedAccounts: 48,
    statusLabel: "Sırada",
    statusTone: "info",
    executedAt: "06 Ara 2026, 11:20",
  },
  {
    id: "run-04",
    runCode: "ORN-2026-038",
    periodLabel: "Deneme Veri Seti Çalıştırması",
    modelVersion: "taslak-v0.2",
    evaluatedAccounts: 120,
    statusLabel: "Taslak",
    statusTone: "neutral",
    executedAt: "03 Ara 2026, 16:05",
  },
];

export const PRIORITY_INTERVENTIONS: readonly DemoPriorityIntervention[] = [
  {
    id: "int-01",
    accountName: "Anadolu Lojistik Sistemleri A.Ş.",
    segment: "Kurumsal",
    priorityLabel: "Yüksek Öncelik",
    priorityTone: "danger",
    statusLabel: "İncelemede",
    statusTone: "warning",
    ownerTeam: "Müşteri Başarısı",
    actionSummary:
      "Sözleşme yenilemesi öncesi yönetici görüşmesi ve kullanım değerlendirmesi planlandı.",
    dueDate: "14 Ara 2026",
  },
  {
    id: "int-02",
    accountName: "Kuzey Bulut Teknoloji Ltd.",
    segment: "Orta Ölçekli",
    priorityLabel: "Yüksek Öncelik",
    priorityTone: "danger",
    statusLabel: "Açık",
    statusTone: "info",
    ownerTeam: "Hesap Yönetimi",
    actionSummary:
      "Son dönem destek taleplerinin gözden geçirilmesi ve teknik ekip eşleştirmesi öneriliyor.",
    dueDate: "16 Ara 2026",
  },
  {
    id: "int-03",
    accountName: "Marmara Endüstriyel Çözümler",
    segment: "Kurumsal",
    priorityLabel: "Orta Öncelik",
    priorityTone: "warning",
    statusLabel: "Planlandı",
    statusTone: "neutral",
    ownerTeam: "Ürün Adaptasyonu",
    actionSummary:
      "Düşük modül kullanımına yönelik kullanıcı eğitimi ve iş akışı değerlendirmesi yapılacak.",
    dueDate: "19 Ara 2026",
  },
];

export const DASHBOARD_NEXT_STEPS: readonly DashboardNextStep[] = [
  {
    title: "Hesap ve Abonelik Yapısını İncele",
    description:
      "Müşteri hesapları ve abonelik dönemleri için ayrılan modül sayfalarına göz atarak veri görünümünü planlayın.",
    href: "/accounts",
    ctaLabel: "Hesaplara Git",
  },
  {
    title: "Tahmin Çalıştırmalarını Takip Et",
    description:
      "Backend ve ML servisi entegre edildiğinde toplu çalıştırma geçmişi bu bölümde canlı olarak listelenecektir.",
    href: "/prediction-runs",
    ctaLabel: "Çalıştırmaları Gör",
  },
  {
    title: "Model Sürümlerini İzle",
    description:
      "Sürüm kayıtları, yaşam döngüsü etiketleri ve dağıtım durumu bu ekrandan yönetilecektir.",
    href: "/model-versions",
    ctaLabel: "Model Sürümlerine Git",
  },
];
