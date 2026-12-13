export type TenantRole = "owner" | "admin" | "analyst" | "viewer";

export interface TenantSummaryResponse {
  tenantId: string;
  name: string;
  slug: string;
  role: TenantRole;
}

export interface CreateTenantResponse {
  tenantId: string;
  name: string;
  slug: string;
  role: TenantRole;
  createdAt: string;
}

export interface TenantContextResponse {
  tenantId: string;
  role: TenantRole;
}

export interface TenantsListResponse {
  tenants: TenantSummaryResponse[];
}

export interface CreateTenantApiResponse {
  tenant: CreateTenantResponse;
}

export interface SelectTenantApiResponse {
  context: TenantContextResponse;
}

export type TenantMemberStatus = "active" | "invited" | "disabled";

export type AssignableTenantRole = "admin" | "analyst" | "viewer";

export interface TenantMemberDto {
  userId: string;
  email: string;
  userName: string;
  role: TenantRole;
  status: TenantMemberStatus;
  joinedAt: string;
  updatedAt: string;
}

export interface TenantMembersListResponse {
  members: TenantMemberDto[];
}

export interface AddTenantMemberInput {
  email: string;
  role: AssignableTenantRole;
}

export interface UpdateTenantMemberRoleInput {
  role: AssignableTenantRole;
}
