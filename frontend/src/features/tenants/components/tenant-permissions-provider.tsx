"use client";

import * as React from "react";
import type { TenantRole } from "@/types/tenant";

const TENANT_WRITE_ROLES = new Set<string>(["owner", "admin", "analyst"]);
const TENANT_MANAGE_MEMBERS_ROLES = new Set<string>(["owner", "admin"]);

export function canWriteForTenantRole(role: string): boolean {
  return TENANT_WRITE_ROLES.has(role);
}

export function canManageMembersForTenantRole(role: string): boolean {
  return TENANT_MANAGE_MEMBERS_ROLES.has(role);
}

export interface TenantPermissions {
  role: TenantRole;
  canWrite: boolean;
  canManageMembers: boolean;
  currentUserId: string | null;
}

const TenantPermissionsContext = React.createContext<TenantPermissions | null>(
  null
);

export interface TenantPermissionsProviderProps {
  role: TenantRole;
  userId?: string;
  children: React.ReactNode;
}

export function TenantPermissionsProvider({
  role,
  userId,
  children,
}: TenantPermissionsProviderProps) {
  const value = React.useMemo<TenantPermissions>(
    () => ({
      role,
      canWrite: canWriteForTenantRole(role),
      canManageMembers: canManageMembersForTenantRole(role),
      currentUserId: userId ?? null,
    }),
    [role, userId]
  );

  return (
    <TenantPermissionsContext.Provider value={value}>
      {children}
    </TenantPermissionsContext.Provider>
  );
}

export function useTenantPermissions(): TenantPermissions {
  const context = React.useContext(TenantPermissionsContext);
  if (context === null) {
    throw new Error(
      "useTenantPermissions yalnızca TenantPermissionsProvider içinde kullanılabilir."
    );
  }

  return context;
}
