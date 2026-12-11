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
