"use client";

import * as React from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  AlertCircle,
  CheckCircle2,
  RefreshCw,
  ShieldAlert,
  UserPlus,
  Users,
  UserX,
} from "lucide-react";
import {
  AlertDialog,
  AlertDialogClose,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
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
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { PageHeader } from "@/components/shared/page-header";
import { StatusBadge } from "@/components/shared/status-badge";
import {
  formatDateTimeToDisplay,
  isAbortError,
} from "@/features/prediction-runs/lib/prediction-run-api";
import { useTenantPermissions } from "@/features/tenants/components/tenant-permissions-provider";
import {
  addTenantMemberRequest,
  canActorManageTargetMember,
  fetchTenantMembersRequest,
  getAssignableRoleOptionsForActor,
  getTenantMemberStatusMeta,
  getTenantRoleMeta,
  removeTenantMemberRequest,
  updateTenantMemberRoleRequest,
} from "@/features/tenants/lib/tenant-members-api";
import { cn } from "@/lib/utils";
import { addTenantMemberSchema } from "@/lib/validation/tenant-schemas";
import type { AssignableTenantRole, TenantMemberDto } from "@/types/tenant";

type MembersState =
  | { status: "loading" }
  | { status: "ready"; members: TenantMemberDto[] }
  | { status: "forbidden"; message: string }
  | { status: "error"; message: string };

export function TenantMembersWorkspace() {
  const router = useRouter();
  const { role: actorRole, canManageMembers, currentUserId } =
    useTenantPermissions();

  const assignableOptions = React.useMemo(
    () => getAssignableRoleOptionsForActor(actorRole),
    [actorRole]
  );

  const [reloadKey, setReloadKey] = React.useState(0);
  const [membersState, setMembersState] = React.useState<MembersState>(() =>
    canManageMembers
      ? { status: "loading" }
      : {
          status: "forbidden",
          message:
            "Çalışma alanı üyelerini yalnızca Sahip ve Yönetici rolleri görüntüleyebilir ve yönetebilir.",
        }
  );

  // Add member form state
  const [emailInput, setEmailInput] = React.useState("");
  const [selectedRole, setSelectedRole] =
    React.useState<AssignableTenantRole>("viewer");
  const [isAdding, setIsAdding] = React.useState(false);
  const [addError, setAddError] = React.useState<string | null>(null);
  const [actionSuccess, setActionSuccess] = React.useState<string | null>(null);
  const [actionError, setActionError] = React.useState<string | null>(null);

  // Row mutation state
  const [updatingUserId, setUpdatingUserId] = React.useState<string | null>(
    null
  );
  const [memberToRemove, setMemberToRemove] =
    React.useState<TenantMemberDto | null>(null);
  const [isRemoving, setIsRemoving] = React.useState(false);

  React.useEffect(() => {
    if (!canManageMembers) {
      return;
    }

    const controller = new AbortController();

    fetchTenantMembersRequest(controller.signal)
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
          setMembersState({ status: "forbidden", message: result.message });
          return;
        }

        if (result.status === "error") {
          setMembersState({ status: "error", message: result.message });
          return;
        }

        setMembersState({ status: "ready", members: result.members });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }

        setMembersState({
          status: "error",
          message: "Üye listesi yüklenirken beklenmeyen bir hata oluştu.",
        });
      });

    return () => controller.abort();
  }, [canManageMembers, reloadKey, router]);

  async function handleAddMember(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!canManageMembers || isAdding) {
      return;
    }

    const parsed = addTenantMemberSchema.safeParse({
      email: emailInput,
      role: selectedRole,
    });

    if (!parsed.success) {
      setAddError(
        parsed.error.issues[0]?.message ?? "Lütfen e-posta ve rol seçin."
      );
      return;
    }

    setIsAdding(true);
    setAddError(null);
    setActionError(null);
    setActionSuccess(null);

    try {
      const result = await addTenantMemberRequest(parsed.data);

      if (result.status === "unauthorized") {
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status !== "ok") {
        setAddError(result.message);
        return;
      }

      setEmailInput("");
      setActionSuccess(
        `${result.member.email} çalışma alanına ${getTenantRoleMeta(result.member.role).label} olarak eklendi.`
      );
      setReloadKey((k) => k + 1);
    } finally {
      setIsAdding(false);
    }
  }

  async function handleRoleChange(
    member: TenantMemberDto,
    nextRole: AssignableTenantRole
  ) {
    if (
      !canManageMembers ||
      updatingUserId !== null ||
      member.role === nextRole
    ) {
      return;
    }

    setUpdatingUserId(member.userId);
    setActionError(null);
    setActionSuccess(null);

    try {
      const result = await updateTenantMemberRoleRequest(
        member.userId,
        nextRole
      );

      if (result.status === "unauthorized") {
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status !== "ok") {
        setActionError(result.message);
        return;
      }

      setActionSuccess(
        `${result.member.email} rolü ${getTenantRoleMeta(result.member.role).label} olarak güncellendi.`
      );
      setReloadKey((k) => k + 1);
    } finally {
      setUpdatingUserId(null);
    }
  }

  async function handleConfirmRemove() {
    if (!memberToRemove || isRemoving) {
      return;
    }

    setIsRemoving(true);
    setActionError(null);
    setActionSuccess(null);

    try {
      const result = await removeTenantMemberRequest(memberToRemove.userId);

      if (result.status === "unauthorized") {
        router.replace("/login");
        router.refresh();
        return;
      }

      if (result.status !== "ok") {
        setActionError(result.message);
        setMemberToRemove(null);
        return;
      }

      setActionSuccess(`${result.member.email} üyeliği devre dışı bırakıldı.`);
      setMemberToRemove(null);
      setReloadKey((k) => k + 1);
    } finally {
      setIsRemoving(false);
    }
  }

  if (membersState.status === "forbidden") {
    return (
      <div className="space-y-6">
        <PageHeader
          title="Çalışma Alanı Üyeleri"
          description="Üye listesi ve rol yönetimi yalnızca Sahip ve Yönetici rollerine açıktır."
          actions={
            <Link
              href="/tenants"
              className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
            >
              Çalışma Alanları
            </Link>
          }
        />
        <Card className="border-destructive/30">
          <CardContent className="flex flex-col items-center gap-3 py-12 text-center">
            <div className="flex size-11 items-center justify-center rounded-full bg-destructive/10 text-destructive">
              <ShieldAlert className="size-5" aria-hidden="true" />
            </div>
            <p className="text-sm font-medium text-foreground">
              Yetkisiz erişim
            </p>
            <p className="max-w-md text-xs text-muted-foreground">
              {membersState.message}
            </p>
          </CardContent>
        </Card>
      </div>
    );
  }

  return (
    <div className="space-y-6">
      <PageHeader
        title="Çalışma Alanı Üyeleri"
        description="Aktif çalışma alanındaki kullanıcıları görüntüleyin, kayıtlı kullanıcıları e-posta ile ekleyin ve yetkili rolleri yönetin."
        actions={
          <Link
            href="/tenants"
            className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
          >
            Çalışma Alanlarını Yönet
          </Link>
        }
      />

      <Card>
        <CardHeader>
          <CardTitle>Kayıtlı Kullanıcı Ekle</CardTitle>
          <CardDescription>
            Sistemde kayıtlı bir kullanıcıyı e-posta adresiyle aktif çalışma
            alanına ekleyin.{" "}
            {actorRole === "owner"
              ? "Sahip olarak Yönetici (Admin), Analist veya Görüntüleyici rolü atayabilirsiniz."
              : "Yönetici olarak yalnızca Analist veya Görüntüleyici rolü atayabilirsiniz."}
          </CardDescription>
        </CardHeader>
        <CardContent>
          <form
            onSubmit={handleAddMember}
            className="grid grid-cols-1 gap-3 md:grid-cols-12 md:items-end"
          >
            <div className="space-y-1.5 md:col-span-6">
              <label
                htmlFor="member-add-email"
                className="block text-xs font-medium text-foreground"
              >
                Kullanıcı E-posta Adresi
              </label>
              <Input
                id="member-add-email"
                type="email"
                value={emailInput}
                onChange={(event) => {
                  setEmailInput(event.target.value);
                  setAddError(null);
                  setActionSuccess(null);
                }}
                placeholder="kullanici@sirket.com"
                disabled={isAdding}
                className="h-9"
              />
            </div>

            <div className="space-y-1.5 md:col-span-4">
              <label
                htmlFor="member-add-role"
                className="block text-xs font-medium text-foreground"
              >
                Rol
              </label>
              <select
                id="member-add-role"
                value={selectedRole}
                onChange={(event) => {
                  setSelectedRole(event.target.value as AssignableTenantRole);
                  setAddError(null);
                }}
                disabled={isAdding}
                className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-2xs"
              >
                {assignableOptions.map((opt) => (
                  <option key={opt.value} value={opt.value}>
                    {opt.label}
                  </option>
                ))}
              </select>
            </div>

            <div className="md:col-span-2">
              <Button
                type="submit"
                size="sm"
                disabled={isAdding}
                className="h-9 w-full"
              >
                <UserPlus className="size-4" aria-hidden="true" />
                {isAdding ? "Ekleniyor..." : "Üye Ekle"}
              </Button>
            </div>
          </form>

          {addError ? (
            <p role="alert" className="mt-3 text-xs font-medium text-destructive">
              {addError}
            </p>
          ) : null}
        </CardContent>
      </Card>

      {actionSuccess ? (
        <div
          role="status"
          className="flex items-center gap-2 rounded-lg border border-emerald-500/30 bg-emerald-500/10 px-4 py-3 text-xs font-medium text-emerald-950 dark:text-emerald-100"
        >
          <CheckCircle2 className="size-4 shrink-0" aria-hidden="true" />
          <span>{actionSuccess}</span>
        </div>
      ) : null}

      {actionError ? (
        <div
          role="alert"
          className="flex items-center gap-2 rounded-lg border border-destructive/30 bg-destructive/5 px-4 py-3 text-xs font-medium text-destructive"
        >
          <AlertCircle className="size-4 shrink-0" aria-hidden="true" />
          <span>{actionError}</span>
        </div>
      ) : null}

      <Card>
        <CardHeader className="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
          <div className="space-y-1">
            <CardTitle>Üye Dizini</CardTitle>
            <CardDescription>
              Sahip (Owner) üyelikleri bu ekrandan değiştirilemez veya
              kaldırılamaz.
            </CardDescription>
          </div>
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={membersState.status === "loading"}
            onClick={() => {
              setMembersState({ status: "loading" });
              setReloadKey((k) => k + 1);
            }}
          >
            <RefreshCw className="size-4" aria-hidden="true" />
            Yenile
          </Button>
        </CardHeader>
        <CardContent>
          {membersState.status === "loading" ? (
            <div className="space-y-3">
              {Array.from({ length: 4 }).map((_, idx) => (
                <Skeleton key={idx} className="h-10 w-full" />
              ))}
            </div>
          ) : membersState.status === "error" ? (
            <div className="flex flex-col items-center gap-3 py-10 text-center">
              <AlertCircle
                className="size-7 text-destructive"
                aria-hidden="true"
              />
              <p className="text-sm font-medium text-foreground">
                Üye listesi alınamadı
              </p>
              <p className="max-w-md text-xs text-muted-foreground">
                {membersState.message}
              </p>
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={() => {
                  setMembersState({ status: "loading" });
                  setReloadKey((k) => k + 1);
                }}
              >
                <RefreshCw className="size-4" aria-hidden="true" />
                Tekrar Dene
              </Button>
            </div>
          ) : membersState.members.length === 0 ? (
            <div className="flex flex-col items-center gap-2 py-10 text-center">
              <Users className="size-7 text-muted-foreground" aria-hidden="true" />
              <p className="text-sm font-medium text-foreground">
                Kayıtlı üye bulunamadı
              </p>
            </div>
          ) : (
            <Table>
              <TableHeader>
                <TableRow className="bg-muted/35 hover:bg-muted/35">
                  <TableHead>Kullanıcı</TableHead>
                  <TableHead>Rol</TableHead>
                  <TableHead>Durum</TableHead>
                  <TableHead>Katılım Tarihi</TableHead>
                  <TableHead className="text-right">İşlemler</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {membersState.members.map((member) => {
                  const roleMeta = getTenantRoleMeta(member.role);
                  const statusMeta = getTenantMemberStatusMeta(member.status);
                  const canManageTarget = canActorManageTargetMember(
                    actorRole,
                    member
                  );
                  const isSelf =
                    Boolean(currentUserId) && member.userId === currentUserId;
                  const isRowBusy = updatingUserId === member.userId;

                  return (
                    <TableRow key={member.userId}>
                      <TableCell>
                        <div className="space-y-0.5">
                          <p className="text-sm font-medium text-foreground">
                            {member.userName || member.email}
                            {isSelf ? (
                              <span className="ml-1.5 text-xs text-muted-foreground">
                                (Siz)
                              </span>
                            ) : null}
                          </p>
                          <p className="text-xs text-muted-foreground">
                            {member.email}
                          </p>
                        </div>
                      </TableCell>
                      <TableCell>
                        {canManageTarget ? (
                          <select
                            aria-label={`${member.email} rolü`}
                            value={member.role}
                            disabled={isRowBusy}
                            onChange={(event) =>
                              handleRoleChange(
                                member,
                                event.target.value as AssignableTenantRole
                              )
                            }
                            className="h-8 rounded-md border border-input bg-background px-2.5 text-xs shadow-2xs"
                          >
                            {assignableOptions.map((opt) => (
                              <option key={opt.value} value={opt.value}>
                                {opt.label}
                              </option>
                            ))}
                          </select>
                        ) : (
                          <StatusBadge
                            label={roleMeta.label}
                            tone={roleMeta.tone}
                          />
                        )}
                      </TableCell>
                      <TableCell>
                        <StatusBadge
                          label={statusMeta.label}
                          tone={statusMeta.tone}
                          showDot
                        />
                      </TableCell>
                      <TableCell className="whitespace-nowrap text-xs tabular-nums text-muted-foreground">
                        {formatDateTimeToDisplay(member.joinedAt)}
                      </TableCell>
                      <TableCell className="whitespace-nowrap text-right">
                        {canManageTarget ? (
                          <Button
                            type="button"
                            variant="ghost"
                            size="sm"
                            disabled={isRowBusy}
                            onClick={() => setMemberToRemove(member)}
                            className="text-destructive hover:text-destructive"
                          >
                            <UserX className="size-3.5" aria-hidden="true" />
                            Kaldır
                          </Button>
                        ) : (
                          <span className="text-xs text-muted-foreground">
                            —
                          </span>
                        )}
                      </TableCell>
                    </TableRow>
                  );
                })}
              </TableBody>
            </Table>
          )}
        </CardContent>
      </Card>

      <AlertDialog
        open={memberToRemove !== null}
        onOpenChange={(open) => {
          if (!open && !isRemoving) {
            setMemberToRemove(null);
          }
        }}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Üyeliği devre dışı bırak</AlertDialogTitle>
            <AlertDialogDescription>
              <span className="font-medium text-foreground">
                {memberToRemove?.email}
              </span>{" "}
              kullanıcısının bu çalışma alanındaki erişimi devre dışı
              bırakılacak. Devam etmek istiyor musunuz?
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogClose
              disabled={isRemoving}
              render={<Button type="button" variant="outline" size="sm" />}
            >
              Vazgeç
            </AlertDialogClose>
            <Button
              type="button"
              variant="destructive"
              size="sm"
              disabled={isRemoving}
              onClick={handleConfirmRemove}
            >
              {isRemoving ? "Kaldırılıyor..." : "Evet, Kaldır"}
            </Button>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  );
}
