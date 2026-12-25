"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  Activity,
  AlertCircle,
  ArrowLeft,
  CheckCircle2,
  ChevronLeft,
  ChevronRight,
  Clock,
  FlaskConical,
  MessageSquarePlus,
  RefreshCw,
  ShieldAlert,
  UserCheck,
  UserMinus,
} from "lucide-react";
import { Button, buttonVariants } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import { PageHeader } from "@/components/shared/page-header";
import { ReadOnlyAccessNotice } from "@/components/shared/read-only-access-notice";
import { StatusBadge } from "@/components/shared/status-badge";
import {
  canAssignRecommendation,
  createInterventionEventRequest,
  fetchInterventionEventsRequest,
  fetchRecommendationDetailRequest,
  formatInterventionChannel,
  getAllowedNextRecommendationStatuses,
  getInterventionEventTypeMeta,
  getRecommendationStatusMeta,
  INTERVENTION_USER_EVENT_CHANNEL_OPTIONS,
  INTERVENTION_USER_EVENT_TYPE_OPTIONS,
  isTerminalRecommendationStatus,
  updateRecommendationAssigneeRequest,
  updateRecommendationStatusRequest,
} from "@/features/interventions/lib/intervention-api";
import {
  fetchPredictionRunDetailRequest,
  formatDateTimeToDisplay,
  formatInteger,
  formatMrrAmount,
  formatProbabilityPercent,
  isAbortError,
  isHistoricalDemoPredictionRun,
} from "@/features/prediction-runs/lib/prediction-run-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import {
  fetchTenantMembersRequest,
  getTenantRoleMeta,
} from "@/features/tenants/lib/tenant-members-api";
import { cn } from "@/lib/utils";
import {
  assignedToUserIdSchema,
  createInterventionEventRequestSchema,
  MAX_INTERVENTION_NOTES_LENGTH,
} from "@/lib/validation/intervention-schemas";
import type {
  InterventionRecommendationDto,
  InterventionRecommendationStatus,
  InterventionUserEventChannel,
  InterventionUserEventType,
  PagedInterventionEventsResponse,
} from "@/types/intervention";
import type { PredictionRunDto } from "@/types/prediction-run";
import type { TenantMemberDto } from "@/types/tenant";

export interface RecommendationDetailProps {
  runId: string;
  recommendationId: string;
}

const EVENTS_PAGE_SIZE = 20;

type DetailState =
  | { status: "loading" }
  | { status: "ready"; recommendation: InterventionRecommendationDto }
  | { status: "forbidden"; message: string }
  | { status: "not-found"; message: string }
  | { status: "error"; message: string };

type EventsState =
  | { status: "loading" }
  | { status: "ready"; data: PagedInterventionEventsResponse }
  | { status: "error"; message: string };

export function RecommendationDetail({
  runId,
  recommendationId,
}: RecommendationDetailProps) {
  const router = useRouter();
  const { canWrite, canManageMembers, currentUserId } =
    useTenantPermissions();

  const [reloadKey, setReloadKey] = React.useState(0);
  const [detailState, setDetailState] = React.useState<DetailState>({
    status: "loading",
  });
  const [runContext, setRunContext] = React.useState<PredictionRunDto | null>(
    null
  );
  const [activeMembers, setActiveMembers] = React.useState<TenantMemberDto[]>(
    []
  );

  const [eventsPage, setEventsPage] = React.useState(1);
  const [eventsReloadKey, setEventsReloadKey] = React.useState(0);
  const [eventsState, setEventsState] = React.useState<EventsState>({
    status: "loading",
  });

  // Assignee form state
  const [assigneeInput, setAssigneeInput] = React.useState("");
  const [assigneeBusy, setAssigneeBusy] = React.useState(false);
  const [assigneeError, setAssigneeError] = React.useState<string | null>(null);
  const [assigneeSuccess, setAssigneeSuccess] = React.useState<string | null>(
    null
  );

  // Status transition form state
  const [targetStatus, setTargetStatus] = React.useState<
    "" | InterventionRecommendationStatus
  >("");
  const [statusNotes, setStatusNotes] = React.useState("");
  const [statusBusy, setStatusBusy] = React.useState(false);
  const [statusError, setStatusError] = React.useState<string | null>(null);
  const [statusSuccess, setStatusSuccess] = React.useState<string | null>(null);

  // Event creation form state
  const [eventType, setEventType] =
    React.useState<InterventionUserEventType>("contacted");
  const [eventChannel, setEventChannel] =
    React.useState<InterventionUserEventChannel>("email");
  const [eventNotes, setEventNotes] = React.useState("");
  const [eventBusy, setEventBusy] = React.useState(false);
  const [eventError, setEventError] = React.useState<string | null>(null);
  const [eventSuccess, setEventSuccess] = React.useState<string | null>(null);

  React.useEffect(() => {
    const controller = new AbortController();

    fetchPredictionRunDetailRequest(runId, controller.signal)
      .then((result) => {
        if (controller.signal.aborted) {
          return;
        }
        if (result.status === "ok") {
          setRunContext(result.run);
        }
      })
      .catch(() => {
        // Çalıştırma bağlamı isteğe bağlıdır; ana öneri yüklemesini engellemez.
      });

    return () => controller.abort();
  }, [runId]);

  React.useEffect(() => {
    if (!canManageMembers) {
      return;
    }

    const controller = new AbortController();

    fetchTenantMembersRequest(controller.signal)
      .then((result) => {
        if (controller.signal.aborted || result.status !== "ok") {
          return;
        }
        setActiveMembers(
          result.members.filter((m) => m.status === "active")
        );
      })
      .catch(() => {
        // Üye listesi yüklenemezse kullanıcı "Bana Ata" / "Atamayı Kaldır" işlemlerini kullanabilir.
      });

    return () => controller.abort();
  }, [canManageMembers]);

  React.useEffect(() => {
    const controller = new AbortController();

    fetchRecommendationDetailRequest(runId, recommendationId, controller.signal)
      .then((result) => {
        if (controller.signal.aborted) {
          return;
        }

        if (result.status === "unauthorized") {
          router.replace("/login");
          router.refresh();
          return;
        }

        if (result.status === "forbidden") {
          setDetailState({ status: "forbidden", message: result.message });
          return;
        }

        if (result.status === "not-found") {
          setDetailState({ status: "not-found", message: result.message });
          return;
        }

        if (result.status === "error") {
          setDetailState({ status: "error", message: result.message });
          return;
        }

        const rec = result.data;
        setDetailState({ status: "ready", recommendation: rec });
        setAssigneeInput(rec.assignedToUserId ?? "");
        const allowedNext = getAllowedNextRecommendationStatuses(rec.status);
        setTargetStatus(allowedNext[0] ?? "");
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }

        setDetailState({
          status: "error",
          message:
            "Müdahale önerisi yüklenirken beklenmeyen bir hata oluştu.",
        });
      });

    return () => controller.abort();
  }, [recommendationId, reloadKey, router, runId]);

  React.useEffect(() => {
    const controller = new AbortController();

    fetchInterventionEventsRequest(
      runId,
      recommendationId,
      { page: eventsPage, pageSize: EVENTS_PAGE_SIZE },
      controller.signal
    )
      .then((result) => {
        if (controller.signal.aborted) {
          return;
        }

        if (result.status === "unauthorized") {
          router.replace("/login");
          router.refresh();
          return;
        }

        if (result.status !== "ok") {
          setEventsState({ status: "error", message: result.message });
          return;
        }

        setEventsState({ status: "ready", data: result.data });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }

        setEventsState({
          status: "error",
          message:
            "Müdahale olay geçmişi yüklenirken beklenmeyen bir hata oluştu.",
        });
      });

    return () => controller.abort();
  }, [eventsPage, eventsReloadKey, recommendationId, router, runId]);

  const backToInterventions = (
    <Link
      href={`/interventions?runId=${encodeURIComponent(runId)}`}
      className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
    >
      <ArrowLeft className="size-4" aria-hidden="true" />
      Müdahalelere Dön
    </Link>
  );

  if (detailState.status === "loading") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Müdahale Önerisi"
          description="Öneri detayları ve olay geçmişi yükleniyor."
          actions={backToInterventions}
        />
        <Card>
          <CardContent className="space-y-3 pt-6">
            <Skeleton className="h-5 w-48" />
            <Skeleton className="h-4 w-72" />
            <Skeleton className="h-24 w-full" />
          </CardContent>
        </Card>
      </div>
    );
  }

  if (detailState.status === "not-found") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Müdahale Önerisi Bulunamadı"
          description="İstenen müdahale önerisine erişilemedi."
          actions={backToInterventions}
        />
        <Card>
          <CardContent className="flex flex-col items-center gap-3 py-12 text-center">
            <Activity className="size-8 text-muted-foreground" aria-hidden="true" />
            <p className="text-sm font-medium text-foreground">
              Kayıt bulunamadı
            </p>
            <p className="max-w-md text-xs text-muted-foreground">
              {detailState.message}
            </p>
            {backToInterventions}
          </CardContent>
        </Card>
      </div>
    );
  }

  if (detailState.status === "forbidden") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Erişim Reddedildi"
          description="Bu müdahale önerisini görüntüleme yetkiniz bulunmuyor."
          actions={backToInterventions}
        />
        <Card className="border-destructive/30">
          <CardContent className="flex flex-col items-center gap-3 py-12 text-center">
            <ShieldAlert className="size-8 text-destructive" aria-hidden="true" />
            <p className="text-sm font-medium text-foreground">Yetkisiz işlem</p>
            <p className="max-w-md text-xs text-muted-foreground">
              {detailState.message}
            </p>
            {backToInterventions}
          </CardContent>
        </Card>
      </div>
    );
  }

  if (detailState.status === "error") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Müdahale Önerisi"
          description="Öneri detayı alınamadı."
          actions={backToInterventions}
        />
        <Card className="border-destructive/30">
          <CardContent className="flex flex-col items-center gap-3 py-12 text-center">
            <AlertCircle className="size-8 text-destructive" aria-hidden="true" />
            <p className="text-sm font-medium text-foreground">
              Bilgiler alınamadı
            </p>
            <p className="max-w-md text-xs text-muted-foreground">
              {detailState.message}
            </p>
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => setReloadKey((k) => k + 1)}
            >
              <RefreshCw className="size-4" aria-hidden="true" />
              Tekrar Dene
            </Button>
          </CardContent>
        </Card>
      </div>
    );
  }

  const rec = detailState.recommendation;
  const account = rec.prediction.subscription.account;
  const accountLabel =
    account.accountName && account.accountName.trim() !== ""
      ? account.accountName
      : account.externalAccountId;
  const statusMeta = getRecommendationStatusMeta(rec.status);
  const isTerminal = isTerminalRecommendationStatus(rec.status);
  const isAssignable = canAssignRecommendation(rec.status);
  const allowedNextStatuses = getAllowedNextRecommendationStatuses(rec.status);
  const isDemoRun = runContext
    ? isHistoricalDemoPredictionRun(runContext)
    : false;
  const isOperationalRun = runContext
    ? !isDemoRun &&
      runContext.modelVersion.validationStatus.trim() === "validated"
    : true;
  const canMutate = canWrite && isOperationalRun && !isTerminal;

  async function applyAssignee(nextAssigneeId: string | null) {
    if (!canMutate || !isAssignable || assigneeBusy) {
      return;
    }

    setAssigneeBusy(true);
    setAssigneeError(null);
    setAssigneeSuccess(null);

    try {
      const result = await updateRecommendationAssigneeRequest(
        runId,
        recommendationId,
        nextAssigneeId
      );

      if (result.status === "unauthorized") {
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status !== "ok") {
        setAssigneeError(result.message);
        return;
      }

      setDetailState({ status: "ready", recommendation: result.data });
      setAssigneeInput(result.data.assignedToUserId ?? "");
      setAssigneeSuccess(
        nextAssigneeId
          ? "Atama başarıyla güncellendi."
          : "Atama başarıyla kaldırıldı."
      );
      setEventsReloadKey((k) => k + 1);
    } finally {
      setAssigneeBusy(false);
    }
  }

  async function handleAssigneeSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const trimmed = assigneeInput.trim();
    if (!trimmed) {
      await applyAssignee(null);
      return;
    }

    const parsed = assignedToUserIdSchema.safeParse(trimmed);
    if (!parsed.success) {
      setAssigneeError(
        parsed.error.issues[0]?.message ?? "Geçerli bir kullanıcı UUID girin."
      );
      return;
    }

    await applyAssignee(parsed.data);
  }

  async function handleStatusSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!canMutate || !targetStatus || statusBusy) {
      return;
    }

    if (statusNotes.trim().length > MAX_INTERVENTION_NOTES_LENGTH) {
      setStatusError(
        `Notlar en fazla ${MAX_INTERVENTION_NOTES_LENGTH} karakter olabilir.`
      );
      return;
    }

    setStatusBusy(true);
    setStatusError(null);
    setStatusSuccess(null);

    try {
      const result = await updateRecommendationStatusRequest(
        runId,
        recommendationId,
        targetStatus,
        statusNotes.trim() || null
      );

      if (result.status === "unauthorized") {
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status !== "ok") {
        setStatusError(result.message);
        return;
      }

      setDetailState({ status: "ready", recommendation: result.data });
      const nextOptions = getAllowedNextRecommendationStatuses(
        result.data.status
      );
      setTargetStatus(nextOptions[0] ?? "");
      setStatusNotes("");
      setStatusSuccess("Müdahale durumu güncellendi.");
      setEventsReloadKey((k) => k + 1);
    } finally {
      setStatusBusy(false);
    }
  }

  async function handleCreateEvent(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!canMutate || eventBusy) {
      return;
    }

    const parsed = createInterventionEventRequestSchema.safeParse({
      eventType,
      channel: eventChannel,
      notes: eventNotes,
    });

    if (!parsed.success) {
      setEventError(
        parsed.error.issues[0]?.message ??
          "Lütfen olay alanlarını kontrol edin."
      );
      return;
    }

    setEventBusy(true);
    setEventError(null);
    setEventSuccess(null);

    try {
      const result = await createInterventionEventRequest(
        runId,
        recommendationId,
        parsed.data
      );

      if (result.status === "unauthorized") {
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status !== "ok") {
        setEventError(result.message);
        return;
      }

      setEventNotes("");
      setEventSuccess("Müdahale olayı kaydedildi.");
      setEventsPage(1);
      setEventsReloadKey((k) => k + 1);
    } finally {
      setEventBusy(false);
    }
  }

  const eventsTotalCount =
    eventsState.status === "ready" ? eventsState.data.totalCount : 0;
  const eventsTotalPages = Math.max(
    1,
    Math.ceil(eventsTotalCount / EVENTS_PAGE_SIZE)
  );
  const eventsItems =
    eventsState.status === "ready" ? eventsState.data.items : [];

  return (
    <div className="space-y-6">
      <PageHeader
        title={`Müdahale Önerisi #${formatInteger(rec.priorityRank)}`}
        description={`${accountLabel} • ${rec.prediction.subscription.planName} (${rec.ruleCode})`}
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <StatusBadge
              label={statusMeta.label}
              tone={statusMeta.tone}
              showDot
            />
            <Link
              href={`/prediction-runs/${encodeURIComponent(runId)}/predictions/${encodeURIComponent(rec.churnPredictionId)}`}
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              Tahmin ve Sonuç
            </Link>
            {backToInterventions}
          </div>
        }
      />

      {!canWrite ? (
        <ReadOnlyAccessNotice
          variant="inline"
          message="Görüntüleyici rolüyle öneri detaylarını ve olay geçmişini inceleyebilirsiniz; atama, durum geçişi ve olay kaydı oluşturamazsınız."
        />
      ) : null}

      {isDemoRun || !isOperationalRun ? (
        <div
          role="status"
          className="flex items-start gap-3 rounded-lg border border-amber-500/40 bg-amber-500/10 px-4 py-3 text-sm text-amber-950 dark:text-amber-100"
        >
          <FlaskConical
            className="mt-0.5 size-4 shrink-0 text-amber-700 dark:text-amber-300"
            aria-hidden="true"
          />
          <p className="text-xs leading-relaxed">
            Bu öneri prototip demo veya üretim doğrulaması bulunmayan bir
            çalıştırmaya bağlıdır; backend yazma korumaları nedeniyle değişiklik
            yapılamaz.
          </p>
        </div>
      ) : null}

      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <Card>
          <CardContent className="space-y-1 pt-5">
            <p className="text-xs font-medium text-muted-foreground">
              Hesap / Müşteri
            </p>
            <Link
              href={`/accounts/${account.id}`}
              className="block truncate text-sm font-semibold text-foreground underline-offset-4 hover:underline"
            >
              {accountLabel}
            </Link>
            <p className="text-xs text-muted-foreground">
              {account.segment}
              {account.region ? ` • ${account.region}` : ""}
            </p>
          </CardContent>
        </Card>

        <Card>
          <CardContent className="space-y-1 pt-5">
            <p className="text-xs font-medium text-muted-foreground">
              Kayıp Olasılığı & MRR
            </p>
            <p className="text-sm font-semibold tabular-nums text-foreground">
              {formatProbabilityPercent(rec.prediction.churnProbability)}
            </p>
            <p className="text-xs tabular-nums text-muted-foreground">
              MRR: {formatMrrAmount(rec.prediction.subscription.mrrAmount)}
            </p>
          </CardContent>
        </Card>

        <Card>
          <CardContent className="space-y-1 pt-5">
            <p className="text-xs font-medium text-muted-foreground">
              Kural ve Kapasite
            </p>
            <p className="text-xs font-semibold text-foreground">
              {rec.recommendationTitle ?? rec.recommendationType}
            </p>
            <p className="font-mono text-[11px] text-muted-foreground">
              {rec.recommendationType} · {rec.ruleCode}
              {rec.topKCutoffPct !== null ? ` • Top-%${rec.topKCutoffPct}` : ""}
            </p>
          </CardContent>
        </Card>

        <Card>
          <CardContent className="space-y-1 pt-5">
            <p className="text-xs font-medium text-muted-foreground">
              Zaman Damgaları
            </p>
            <p className="text-xs tabular-nums text-foreground">
              Önerildi: {formatDateTimeToDisplay(rec.recommendedAt)}
            </p>
            <p className="text-xs tabular-nums text-muted-foreground">
              Güncellendi: {formatDateTimeToDisplay(rec.updatedAt)}
            </p>
          </CardContent>
        </Card>
      </div>

      {rec.recommendationReason || rec.suggestedAction ? (
        <Card>
          <CardHeader className="pb-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <CardTitle className="text-base">
                {rec.recommendationTitle ?? "Müdahale Öneri Gerekçesi"}
              </CardTitle>
              <div className="flex items-center gap-2 text-xs">
                {rec.priorityLevel ? (
                  <span className="rounded-md border border-border bg-muted/50 px-2 py-0.5 font-medium text-foreground">
                    Öncelik:{" "}
                    {rec.priorityLevel === "critical"
                      ? "Kritik"
                      : rec.priorityLevel === "high"
                        ? "Yüksek"
                        : rec.priorityLevel === "medium"
                          ? "Orta"
                          : "Standart"}
                  </span>
                ) : null}
                {rec.matchedRuleCode ? (
                  <span className="font-mono text-muted-foreground">
                    {rec.matchedRuleCode}
                  </span>
                ) : null}
              </div>
            </div>
          </CardHeader>
          <CardContent className="grid gap-4 text-sm sm:grid-cols-2">
            {rec.recommendationReason ? (
              <div className="space-y-1">
                <p className="text-xs font-medium text-muted-foreground">
                  Öneri Gerekçesi
                </p>
                <p className="leading-relaxed text-foreground">
                  {rec.recommendationReason}
                </p>
              </div>
            ) : null}
            {rec.suggestedAction ? (
              <div className="space-y-1">
                <p className="text-xs font-medium text-muted-foreground">
                  Önerilen Aksiyon
                </p>
                <p className="leading-relaxed text-foreground">
                  {rec.suggestedAction}
                </p>
              </div>
            ) : null}
          </CardContent>
        </Card>
      ) : null}

      <div className="grid gap-6 lg:grid-cols-2">
        <Card>
          <CardHeader>
            <CardTitle>Sorumlu Ataması</CardTitle>
            <CardDescription>
              {canManageMembers
                ? "Öneriyi çalışma alanındaki aktif bir üyeye atayabilir veya atamayı kaldırabilirsiniz."
                : "Öneriyi kendinize atayabilir veya atamayı kaldırabilirsiniz."}
            </CardDescription>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="rounded-md border border-border/60 bg-muted/20 px-3 py-2 text-xs">
              <span className="text-muted-foreground">Mevcut Atama: </span>
              {rec.assignedToUserId ? (
                (() => {
                  const matched = activeMembers.find(
                    (m) => m.userId === rec.assignedToUserId
                  );
                  return (
                    <span className="font-medium text-foreground">
                      {matched ? matched.email : (
                        <span className="font-mono">{rec.assignedToUserId}</span>
                      )}
                      {currentUserId === rec.assignedToUserId ? " (Siz)" : ""}
                    </span>
                  );
                })()
              ) : (
                <span className="text-foreground">Atanmamış</span>
              )}
            </div>

            {canMutate && isAssignable ? (
              <form onSubmit={handleAssigneeSubmit} className="space-y-3">
                {canManageMembers ? (
                  <div className="space-y-1.5">
                    <label
                      htmlFor="rec-assignee-select"
                      className="block text-xs font-medium text-foreground"
                    >
                      Atanacak Üye
                    </label>
                    <select
                      id="rec-assignee-select"
                      value={assigneeInput}
                      onChange={(event) => {
                        setAssigneeInput(event.target.value);
                        setAssigneeError(null);
                        setAssigneeSuccess(null);
                      }}
                      disabled={assigneeBusy}
                      className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-2xs"
                    >
                      <option value="">Atanmamış</option>
                      {activeMembers.map((member) => (
                        <option key={member.userId} value={member.userId}>
                          {member.email} ({getTenantRoleMeta(member.role).label})
                        </option>
                      ))}
                    </select>
                  </div>
                ) : null}

                {assigneeError ? (
                  <p role="alert" className="text-xs font-medium text-destructive">
                    {assigneeError}
                  </p>
                ) : null}

                {assigneeSuccess ? (
                  <p
                    role="status"
                    className="flex items-center gap-1.5 text-xs font-medium text-emerald-700 dark:text-emerald-300"
                  >
                    <CheckCircle2 className="size-3.5" aria-hidden="true" />
                    {assigneeSuccess}
                  </p>
                ) : null}

                <div className="flex flex-wrap items-center gap-2">
                  <Button type="submit" size="sm" disabled={assigneeBusy}>
                    <UserCheck className="size-3.5" aria-hidden="true" />
                    Atamayı Kaydet
                  </Button>
                  {currentUserId ? (
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      disabled={
                        assigneeBusy || rec.assignedToUserId === currentUserId
                      }
                      onClick={() => applyAssignee(currentUserId)}
                    >
                      Bana Ata
                    </Button>
                  ) : null}
                  <Button
                    type="button"
                    variant="ghost"
                    size="sm"
                    disabled={assigneeBusy || rec.assignedToUserId === null}
                    onClick={() => applyAssignee(null)}
                  >
                    <UserMinus className="size-3.5" aria-hidden="true" />
                    Atamayı Kaldır
                  </Button>
                </div>
              </form>
            ) : (
              <p className="text-xs text-muted-foreground">
                {isTerminal
                  ? "Tamamlanmış veya reddedilmiş önerilerde atama değiştirilemez."
                  : "Atama değişikliği için yazma yetkisi ve operasyonel çalıştırma gerekir."}
              </p>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>Durum Geçişi</CardTitle>
            <CardDescription>
              Yalnızca geçerli yaşam döngüsü geçişlerine izin verilir (Beklemede →
              İşlemde/Reddedildi, İşlemde → Tamamlandı/Reddedildi).
            </CardDescription>
          </CardHeader>
          <CardContent className="space-y-4">
            {canMutate && allowedNextStatuses.length > 0 ? (
              <form onSubmit={handleStatusSubmit} className="space-y-3">
                <div className="space-y-1.5">
                  <label
                    htmlFor="rec-next-status"
                    className="block text-xs font-medium text-foreground"
                  >
                    Hedef Durum
                  </label>
                  <select
                    id="rec-next-status"
                    value={targetStatus}
                    onChange={(event) => {
                      setTargetStatus(
                        event.target.value as InterventionRecommendationStatus
                      );
                      setStatusError(null);
                      setStatusSuccess(null);
                    }}
                    disabled={statusBusy}
                    className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-2xs transition-colors focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
                  >
                    {allowedNextStatuses.map((nextStatus) => (
                      <option key={nextStatus} value={nextStatus}>
                        {getRecommendationStatusMeta(nextStatus).label}
                      </option>
                    ))}
                  </select>
                </div>

                <div className="space-y-1.5">
                  <label
                    htmlFor="rec-status-notes"
                    className="block text-xs font-medium text-foreground"
                  >
                    Geçiş Notu (İsteğe bağlı)
                  </label>
                  <Input
                    id="rec-status-notes"
                    type="text"
                    value={statusNotes}
                    onChange={(event) => {
                      setStatusNotes(event.target.value);
                      setStatusError(null);
                    }}
                    placeholder="Örn. Müşteri başarısı ekibi incelemeye aldı"
                    disabled={statusBusy}
                    className="h-9"
                  />
                </div>

                {statusError ? (
                  <p role="alert" className="text-xs font-medium text-destructive">
                    {statusError}
                  </p>
                ) : null}

                {statusSuccess ? (
                  <p
                    role="status"
                    className="flex items-center gap-1.5 text-xs font-medium text-emerald-700 dark:text-emerald-300"
                  >
                    <CheckCircle2 className="size-3.5" aria-hidden="true" />
                    {statusSuccess}
                  </p>
                ) : null}

                <Button type="submit" size="sm" disabled={statusBusy}>
                  Durumu Güncelle
                </Button>
              </form>
            ) : (
              <p className="text-xs text-muted-foreground">
                {isTerminal
                  ? "Bu öneri son (terminal) durumda olduğu için başka bir durum geçişi yapılamaz."
                  : "Durum güncellemesi için yazma yetkisi ve operasyonel çalıştırma gerekir."}
              </p>
            )}
          </CardContent>
        </Card>
      </div>

      <Card>
        <CardHeader className="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
          <div className="space-y-1">
            <CardTitle>Müdahale Olay Geçmişi</CardTitle>
            <CardDescription>
              Öneriyle ilişkili sistem ve kullanıcı aksiyonlarının kronolojik
              kaydı.
            </CardDescription>
          </div>
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={eventsState.status === "loading"}
            onClick={() => setEventsReloadKey((k) => k + 1)}
          >
            <RefreshCw className="size-4" aria-hidden="true" />
            Yenile
          </Button>
        </CardHeader>
        <CardContent className="space-y-6">
          {canMutate ? (
            <form
              onSubmit={handleCreateEvent}
              className="space-y-3 rounded-lg border border-border/70 bg-muted/20 p-4"
            >
              <p className="text-xs font-semibold text-foreground">
                Yeni Müdahale Olayı Ekle
              </p>
              <div className="grid grid-cols-1 gap-3 md:grid-cols-12 md:items-end">
                <div className="space-y-1.5 md:col-span-4">
                  <label
                    htmlFor="event-type-select"
                    className="block text-xs font-medium text-foreground"
                  >
                    Olay Türü
                  </label>
                  <select
                    id="event-type-select"
                    value={eventType}
                    onChange={(event) => {
                      setEventType(
                        event.target.value as InterventionUserEventType
                      );
                      setEventError(null);
                      setEventSuccess(null);
                    }}
                    disabled={eventBusy}
                    className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-2xs"
                  >
                    {INTERVENTION_USER_EVENT_TYPE_OPTIONS.map((opt) => (
                      <option key={opt.value} value={opt.value}>
                        {opt.label}
                      </option>
                    ))}
                  </select>
                </div>

                <div className="space-y-1.5 md:col-span-3">
                  <label
                    htmlFor="event-channel-select"
                    className="block text-xs font-medium text-foreground"
                  >
                    Kanal
                  </label>
                  <select
                    id="event-channel-select"
                    value={eventChannel}
                    onChange={(event) => {
                      setEventChannel(
                        event.target.value as InterventionUserEventChannel
                      );
                      setEventError(null);
                      setEventSuccess(null);
                    }}
                    disabled={eventBusy}
                    className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-2xs"
                  >
                    {INTERVENTION_USER_EVENT_CHANNEL_OPTIONS.map((opt) => (
                      <option key={opt.value} value={opt.value}>
                        {opt.label}
                      </option>
                    ))}
                  </select>
                </div>

                <div className="space-y-1.5 md:col-span-5">
                  <label
                    htmlFor="event-notes-input"
                    className="block text-xs font-medium text-foreground"
                  >
                    Not (İsteğe bağlı)
                  </label>
                  <Input
                    id="event-notes-input"
                    type="text"
                    value={eventNotes}
                    onChange={(event) => {
                      setEventNotes(event.target.value);
                      setEventError(null);
                    }}
                    placeholder="Görüşme veya teklif özeti..."
                    disabled={eventBusy}
                    className="h-9 bg-background"
                  />
                </div>
              </div>

              {eventError ? (
                <p role="alert" className="text-xs font-medium text-destructive">
                  {eventError}
                </p>
              ) : null}

              {eventSuccess ? (
                <p
                  role="status"
                  className="flex items-center gap-1.5 text-xs font-medium text-emerald-700 dark:text-emerald-300"
                >
                  <CheckCircle2 className="size-3.5" aria-hidden="true" />
                  {eventSuccess}
                </p>
              ) : null}

              <Button type="submit" size="sm" disabled={eventBusy}>
                <MessageSquarePlus className="size-3.5" aria-hidden="true" />
                {eventBusy ? "Kaydediliyor..." : "Olayı Kaydet"}
              </Button>
            </form>
          ) : null}

          {eventsState.status === "loading" ? (
            <div className="space-y-3">
              {Array.from({ length: 3 }).map((_, idx) => (
                <Skeleton key={idx} className="h-14 w-full" />
              ))}
            </div>
          ) : eventsState.status === "error" ? (
            <div className="flex items-center justify-between rounded-lg border border-destructive/30 bg-destructive/5 px-4 py-3 text-xs text-destructive">
              <span>{eventsState.message}</span>
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={() => setEventsReloadKey((k) => k + 1)}
              >
                Tekrar Dene
              </Button>
            </div>
          ) : eventsItems.length === 0 ? (
            <p className="py-6 text-center text-xs text-muted-foreground">
              Bu müdahale önerisi için henüz olay kaydı bulunmuyor.
            </p>
          ) : (
            <div className="space-y-3">
              <ul className="divide-y divide-border/60 rounded-lg border border-border/60">
                {eventsItems.map((ev) => {
                  const evMeta = getInterventionEventTypeMeta(ev.eventType);
                  return (
                    <li
                      key={ev.id}
                      className="flex flex-col gap-1.5 px-4 py-3 sm:flex-row sm:items-center sm:justify-between"
                    >
                      <div className="space-y-1">
                        <div className="flex flex-wrap items-center gap-2">
                          <StatusBadge
                            label={evMeta.label}
                            tone={evMeta.tone}
                          />
                          <span className="text-xs text-muted-foreground">
                            Kanal: {formatInterventionChannel(ev.channel)}
                          </span>
                        </div>
                        {ev.notes ? (
                          <p className="text-xs text-foreground">{ev.notes}</p>
                        ) : null}
                      </div>
                      <span className="inline-flex items-center gap-1.5 text-xs tabular-nums text-muted-foreground">
                        <Clock className="size-3.5" aria-hidden="true" />
                        {formatDateTimeToDisplay(ev.occurredAt)}
                      </span>
                    </li>
                  );
                })}
              </ul>

              <div className="flex items-center justify-between pt-2 text-xs text-muted-foreground">
                <span>
                  Toplam {formatInteger(eventsTotalCount)} olay • Sayfa{" "}
                  {eventsPage} / {eventsTotalPages}
                </span>
                <div className="flex items-center gap-2">
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    disabled={eventsPage <= 1}
                    onClick={() => setEventsPage((p) => Math.max(1, p - 1))}
                  >
                    <ChevronLeft className="size-4" aria-hidden="true" />
                    Önceki
                  </Button>
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    disabled={eventsPage >= eventsTotalPages}
                    onClick={() => setEventsPage((p) => p + 1)}
                  >
                    Sonraki
                    <ChevronRight className="size-4" aria-hidden="true" />
                  </Button>
                </div>
              </div>
            </div>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
