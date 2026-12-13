"use client";

import * as React from "react";
import { useRouter } from "next/navigation";
import {
  AlertCircle,
  ArrowRight,
  Building2,
  CheckCircle2,
  Loader2,
  Plus,
  RefreshCw,
} from "lucide-react";
import { Button } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import { StatusBadge } from "@/components/shared/status-badge";
import {
  createTenantRequest,
  fetchTenantsRequest,
  selectTenantRequest,
  type CreateTenantFieldErrors,
} from "@/features/tenants/lib/tenant-api";
import { formatZodFieldErrors } from "@/lib/validation/auth-schemas";
import { createTenantSchema } from "@/lib/validation/tenant-schemas";
import type { TenantRole, TenantSummaryResponse } from "@/types/tenant";

const TENANT_ROLE_LABELS: Record<TenantRole, string> = {
  owner: "Sahip",
  admin: "Yönetici",
  analyst: "Analist",
  viewer: "Görüntüleyici",
};

function mergeAndSortTenants(
  existing: TenantSummaryResponse[],
  incoming: TenantSummaryResponse
): TenantSummaryResponse[] {
  const filtered = existing.filter(
    (item) => item.tenantId.toLowerCase() !== incoming.tenantId.toLowerCase()
  );
  return [...filtered, incoming].sort((a, b) =>
    a.name.localeCompare(b.name, "tr")
  );
}

export function TenantWorkspace() {
  const router = useRouter();
  const nameInputRef = React.useRef<HTMLInputElement | null>(null);
  const createInFlightRef = React.useRef(false);
  const selectInFlightRef = React.useRef(false);

  const [tenants, setTenants] = React.useState<TenantSummaryResponse[]>([]);
  const [listStatus, setListStatus] = React.useState<
    "loading" | "ready" | "error"
  >("loading");
  const [listError, setListError] = React.useState<string | null>(null);

  const [selectingTenantId, setSelectingTenantId] = React.useState<
    string | null
  >(null);
  const [selectionError, setSelectionError] = React.useState<string | null>(
    null
  );
  const [createSuccessNotice, setCreateSuccessNotice] = React.useState<
    string | null
  >(null);

  const [name, setName] = React.useState("");
  const [slug, setSlug] = React.useState("");
  const [fieldErrors, setFieldErrors] = React.useState<CreateTenantFieldErrors>(
    {}
  );
  const [createError, setCreateError] = React.useState<string | null>(null);
  const [isCreating, setIsCreating] = React.useState(false);
  const [isAutoSelecting, setIsAutoSelecting] = React.useState(false);
  const [reloadKey, setReloadKey] = React.useState(0);

  const resetPendingTenantActions = React.useCallback(() => {
    createInFlightRef.current = false;
    selectInFlightRef.current = false;
    setIsCreating(false);
    setIsAutoSelecting(false);
    setSelectingTenantId(null);
  }, []);

  React.useEffect(() => {
    const controller = new AbortController();

    fetchTenantsRequest(controller.signal)
      .then((result) => {
        if (controller.signal.aborted) {
          return;
        }

        if (result.status === "unauthorized") {
          resetPendingTenantActions();
          router.replace("/login");
          router.refresh();
          return;
        }

        if (result.status === "error") {
          setListError(result.message);
          setListStatus("error");
          return;
        }

        setTenants(result.tenants);
        setListStatus("ready");
      })
      .catch((error: unknown) => {
        if (error instanceof DOMException && error.name === "AbortError") {
          return;
        }
        setListError("Çalışma alanları yüklenirken beklenmeyen bir hata oluştu.");
        setListStatus("error");
      });

    return () => controller.abort();
  }, [reloadKey, resetPendingTenantActions, router]);

  function handleRetryLoad() {
    if (
      createInFlightRef.current ||
      selectInFlightRef.current ||
      listStatus === "loading"
    ) {
      return;
    }

    setListStatus("loading");
    setListError(null);
    setReloadKey((prev) => prev + 1);
  }

  const isBusy =
    isCreating || selectingTenantId !== null || listStatus === "loading";

  async function handleSelectTenant(tenantId: string) {
    if (selectInFlightRef.current || createInFlightRef.current) {
      return;
    }

    selectInFlightRef.current = true;
    setSelectingTenantId(tenantId);
    setSelectionError(null);

    try {
      const result = await selectTenantRequest(tenantId);

      if (result.status === "unauthorized") {
        resetPendingTenantActions();
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status === "error") {
        setSelectionError(result.message);
        resetPendingTenantActions();
        return;
      }

      resetPendingTenantActions();
      router.replace("/dashboard");
      router.refresh();
    } catch {
      setSelectionError(
        "Çalışma alanı seçilirken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin."
      );
      resetPendingTenantActions();
    }
  }

  async function handleCreateSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (
      createInFlightRef.current ||
      selectInFlightRef.current ||
      listStatus === "loading"
    ) {
      return;
    }

    setCreateError(null);
    setSelectionError(null);
    setCreateSuccessNotice(null);

    const parsed = createTenantSchema.safeParse({ name, slug });
    if (!parsed.success) {
      const formatted = formatZodFieldErrors(parsed.error);
      setFieldErrors({
        name: formatted.name?.[0],
        slug: formatted.slug?.[0],
      });
      return;
    }

    setFieldErrors({});
    createInFlightRef.current = true;
    setIsCreating(true);

    try {
      const createResult = await createTenantRequest(parsed.data);

      if (createResult.status === "unauthorized") {
        resetPendingTenantActions();
        router.replace("/login");
        router.refresh();
        return;
      }

      if (createResult.status === "error") {
        setCreateError(createResult.message);
        setFieldErrors(createResult.fieldErrors);
        resetPendingTenantActions();
        return;
      }

      const createdSummary: TenantSummaryResponse = {
        tenantId: createResult.tenant.tenantId,
        name: createResult.tenant.name,
        slug: createResult.tenant.slug,
        role: createResult.tenant.role,
      };

      setTenants((prev) => mergeAndSortTenants(prev, createdSummary));
      setListStatus("ready");
      setListError(null);
      setName("");
      setSlug("");
      setIsCreating(false);
      setIsAutoSelecting(true);
      setSelectingTenantId(createdSummary.tenantId);

      const selectResult = await selectTenantRequest(createdSummary.tenantId);

      if (selectResult.status === "unauthorized") {
        resetPendingTenantActions();
        router.replace("/login");
        router.refresh();
        return;
      }

      if (selectResult.status === "error") {
        setCreateSuccessNotice(
          `"${createdSummary.name}" çalışma alanı oluşturuldu ve listenize eklendi.`
        );
        setSelectionError(
          `Otomatik seçim tamamlanamadı: ${selectResult.message} Listeden "Çalışma Alanını Aç" ile devam edebilirsiniz.`
        );
        resetPendingTenantActions();
        return;
      }

      resetPendingTenantActions();
      router.replace("/dashboard");
      router.refresh();
    } catch {
      setCreateError(
        "Çalışma alanı oluşturulurken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin."
      );
      resetPendingTenantActions();
    }
  }

  return (
    <div className="w-full space-y-6">
      <div className="space-y-1">
        <h1 className="text-2xl font-semibold tracking-tight text-foreground">
          Çalışma Alanı Seçimi
        </h1>
        <p className="text-sm leading-relaxed text-muted-foreground">
          Devam etmek için üyesi olduğunuz bir çalışma alanını açın veya yeni
          bir çalışma alanı oluşturun.
        </p>
      </div>

      {createSuccessNotice ? (
        <div
          role="status"
          aria-live="polite"
          className="flex items-start gap-2.5 rounded-lg border border-emerald-200 bg-emerald-50 px-3.5 py-3 text-sm text-emerald-900"
        >
          <CheckCircle2
            className="mt-0.5 size-4 shrink-0 text-emerald-700"
            aria-hidden="true"
          />
          <p className="leading-snug">{createSuccessNotice}</p>
        </div>
      ) : null}

      {selectionError ? (
        <div
          role="alert"
          aria-live="assertive"
          className="flex items-start gap-2.5 rounded-lg border border-destructive/30 bg-destructive/10 px-3.5 py-3 text-sm text-destructive"
        >
          <AlertCircle className="mt-0.5 size-4 shrink-0" aria-hidden="true" />
          <p className="leading-snug">{selectionError}</p>
        </div>
      ) : null}

      <div className="grid grid-cols-1 gap-6 lg:grid-cols-12">
        <Card className="shadow-2xs lg:col-span-7">
          <CardHeader className="border-b border-border/60">
            <div className="flex items-center justify-between gap-2">
              <div>
                <CardTitle className="text-base font-semibold">
                  Çalışma Alanlarınız
                </CardTitle>
                <CardDescription>
                  Aktif üyeliğiniz bulunan B2B çalışma alanları.
                </CardDescription>
              </div>
              {listStatus === "ready" ? (
                <StatusBadge
                  label={`${tenants.length} kayıt`}
                  tone="neutral"
                />
              ) : null}
            </div>
          </CardHeader>

          <CardContent className="pt-4">
            {listStatus === "loading" ? (
              <div
                aria-busy="true"
                aria-label="Çalışma alanları yükleniyor"
                className="space-y-3"
              >
                <Skeleton className="h-20 w-full rounded-lg" />
                <Skeleton className="h-20 w-full rounded-lg" />
              </div>
            ) : listStatus === "error" ? (
              <div className="flex flex-col items-center justify-center rounded-lg border border-border/70 bg-muted/30 px-5 py-8 text-center">
                <div className="flex size-10 items-center justify-center rounded-lg bg-destructive/10 text-destructive">
                  <AlertCircle className="size-5" aria-hidden="true" />
                </div>
                <p
                  role="alert"
                  className="mt-3 max-w-sm text-sm font-medium text-foreground"
                >
                  {listError ?? "Çalışma alanları yüklenemedi."}
                </p>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  disabled={isBusy}
                  onClick={handleRetryLoad}
                  className="mt-4"
                >
                  <RefreshCw className="size-3.5" aria-hidden="true" />
                  <span>Tekrar Dene</span>
                </Button>
              </div>
            ) : tenants.length === 0 ? (
              <div className="flex flex-col items-center justify-center rounded-lg border border-dashed border-border bg-muted/20 px-5 py-10 text-center">
                <div className="flex size-11 items-center justify-center rounded-xl bg-muted text-muted-foreground ring-1 ring-border">
                  <Building2 className="size-5" aria-hidden="true" />
                </div>
                <h2 className="mt-3 text-sm font-semibold text-foreground">
                  Henüz bir çalışma alanınız yok
                </h2>
                <p className="mt-1 max-w-sm text-xs leading-relaxed text-muted-foreground">
                  Başlamak için sağdaki formdan yeni bir çalışma alanı oluşturun.
                  Oluşturduktan sonra doğrudan kontrol paneline geçebilirsiniz.
                </p>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={() => nameInputRef.current?.focus()}
                  className="mt-4"
                >
                  <Plus className="size-3.5" aria-hidden="true" />
                  <span>Yeni Çalışma Alanı Oluştur</span>
                </Button>
              </div>
            ) : (
              <ul className="space-y-3">
                {tenants.map((tenant) => {
                  const isSelectingThis =
                    selectingTenantId === tenant.tenantId;

                  return (
                    <li
                      key={tenant.tenantId}
                      className="flex flex-col gap-3 rounded-lg border border-border/80 bg-background p-4 transition-colors hover:border-border sm:flex-row sm:items-center sm:justify-between"
                    >
                      <div className="min-w-0 flex-1 space-y-1">
                        <div className="flex flex-wrap items-center gap-2">
                          <h2 className="min-w-0 truncate text-sm font-semibold text-foreground">
                            {tenant.name}
                          </h2>
                          <StatusBadge
                            label={TENANT_ROLE_LABELS[tenant.role]}
                            tone="info"
                          />
                        </div>
                        <p className="truncate font-mono text-xs text-muted-foreground">
                          {tenant.slug}
                        </p>
                      </div>

                      <Button
                        type="button"
                        size="sm"
                        disabled={isBusy}
                        onClick={() => void handleSelectTenant(tenant.tenantId)}
                        className="w-full shrink-0 sm:w-auto"
                      >
                        {isSelectingThis ? (
                          <>
                            <Loader2
                              className="size-3.5 animate-spin"
                              aria-hidden="true"
                            />
                            <span>Açılıyor...</span>
                          </>
                        ) : (
                          <>
                            <span>Çalışma Alanını Aç</span>
                            <ArrowRight
                              className="size-3.5"
                              aria-hidden="true"
                            />
                          </>
                        )}
                      </Button>
                    </li>
                  );
                })}
              </ul>
            )}
          </CardContent>
        </Card>

        <Card className="h-fit shadow-2xs lg:col-span-5">
          <CardHeader className="border-b border-border/60">
            <CardTitle className="text-base font-semibold">
              Yeni Çalışma Alanı Oluştur
            </CardTitle>
            <CardDescription>
              Organizasyonunuz için yeni bir çalışma alanı tanımlayın.
            </CardDescription>
          </CardHeader>

          <CardContent className="pt-4">
            <form onSubmit={handleCreateSubmit} noValidate className="space-y-4">
              {createError ? (
                <div
                  role="alert"
                  aria-live="assertive"
                  className="flex items-start gap-2.5 rounded-lg border border-destructive/30 bg-destructive/10 px-3 py-2.5 text-sm text-destructive"
                >
                  <AlertCircle
                    className="mt-0.5 size-4 shrink-0"
                    aria-hidden="true"
                  />
                  <p className="leading-snug">{createError}</p>
                </div>
              ) : null}

              <div className="space-y-1.5">
                <label
                  htmlFor="tenant-name"
                  className="block text-sm font-medium text-foreground"
                >
                  Çalışma alanı adı
                </label>
                <Input
                  ref={nameInputRef}
                  id="tenant-name"
                  name="name"
                  type="text"
                  value={name}
                  onChange={(event) => {
                    setName(event.target.value);
                    if (fieldErrors.name) {
                      setFieldErrors((prev) => ({ ...prev, name: undefined }));
                    }
                  }}
                  placeholder="Örn. Anadolu Teknoloji A.Ş."
                  disabled={isBusy}
                  aria-invalid={Boolean(fieldErrors.name)}
                  aria-describedby={
                    fieldErrors.name ? "tenant-name-error" : undefined
                  }
                  className="h-9 bg-background"
                />
                {fieldErrors.name ? (
                  <p
                    id="tenant-name-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.name}
                  </p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <label
                  htmlFor="tenant-slug"
                  className="block text-sm font-medium text-foreground"
                >
                  Çalışma alanı adresi
                </label>
                <Input
                  id="tenant-slug"
                  name="slug"
                  type="text"
                  value={slug}
                  onChange={(event) => {
                    setSlug(event.target.value);
                    if (fieldErrors.slug) {
                      setFieldErrors((prev) => ({ ...prev, slug: undefined }));
                    }
                  }}
                  placeholder="anadolu-teknoloji"
                  autoCapitalize="none"
                  autoCorrect="off"
                  spellCheck={false}
                  disabled={isBusy}
                  aria-invalid={Boolean(fieldErrors.slug)}
                  aria-describedby={
                    fieldErrors.slug
                      ? "tenant-slug-helper tenant-slug-error"
                      : "tenant-slug-helper"
                  }
                  className="h-9 bg-background font-mono text-sm"
                />
                <p
                  id="tenant-slug-helper"
                  className="text-xs text-muted-foreground"
                >
                  2–64 karakter; yalnızca küçük İngilizce harf, rakam ve tek
                  tire kullanın. Başında, sonunda veya ardışık tire olmamalıdır.
                </p>
                {fieldErrors.slug ? (
                  <p
                    id="tenant-slug-error"
                    className="text-xs font-medium text-destructive"
                  >
                    {fieldErrors.slug}
                  </p>
                ) : null}
              </div>

              <Button
                type="submit"
                size="lg"
                disabled={isBusy}
                className="w-full"
              >
                {isCreating ? (
                  <>
                    <Loader2
                      className="size-4 animate-spin"
                      aria-hidden="true"
                    />
                    <span>Oluşturuluyor...</span>
                  </>
                ) : isAutoSelecting ? (
                  <>
                    <Loader2
                      className="size-4 animate-spin"
                      aria-hidden="true"
                    />
                    <span>Çalışma alanı açılıyor...</span>
                  </>
                ) : (
                  <>
                    <Plus className="size-4" aria-hidden="true" />
                    <span>Çalışma Alanı Oluştur</span>
                  </>
                )}
              </Button>
            </form>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
