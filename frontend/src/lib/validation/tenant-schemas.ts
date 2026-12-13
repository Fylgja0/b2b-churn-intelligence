import { z } from "zod";
import type {
  CreateTenantApiResponse,
  CreateTenantResponse,
  SelectTenantApiResponse,
  TenantContextResponse,
  TenantRole,
  TenantsListResponse,
  TenantSummaryResponse,
} from "@/types/tenant";

const NIL_UUID = "00000000-0000-0000-0000-000000000000";
const TENANT_SLUG_REGEX = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;

export const TENANT_ROLES = [
  "owner",
  "admin",
  "analyst",
  "viewer",
] as const satisfies readonly TenantRole[];

export const tenantRoleSchema: z.ZodType<TenantRole> = z.enum(TENANT_ROLES);

export const tenantIdSchema = z
  .string({ error: "Çalışma alanı kimliği zorunludur." })
  .pipe(z.uuid("Geçerli bir çalışma alanı kimliği (UUID) girin."))
  .refine((value) => value.toLowerCase() !== NIL_UUID, {
    message: "Çalışma alanı kimliği boş UUID olamaz.",
  });

export const createTenantSchema = z.object({
  name: z
    .string({ error: "Çalışma alanı adı zorunludur." })
    .trim()
    .min(1, "Çalışma alanı adı boş olamaz."),
  slug: z
    .string({ error: "Slug zorunludur." })
    .min(2, "Slug en az 2 karakter olmalıdır.")
    .max(64, "Slug en fazla 64 karakter olabilir.")
    .regex(
      TENANT_SLUG_REGEX,
      "Slug yalnızca küçük İngilizce harf, rakam ve ardışık olmayan tek tire içerebilir; tire ile başlayamaz veya bitemez."
    ),
});

export const selectTenantSchema = z.object({
  tenantId: tenantIdSchema,
});

export type CreateTenantInput = z.infer<typeof createTenantSchema>;
export type SelectTenantInput = z.infer<typeof selectTenantSchema>;

export const tenantSummaryResponseSchema: z.ZodType<TenantSummaryResponse> =
  z.object({
    tenantId: tenantIdSchema,
    name: z.string().min(1),
    slug: z.string().min(2).max(64).regex(TENANT_SLUG_REGEX),
    role: tenantRoleSchema,
  });

export const tenantSummaryListResponseSchema: z.ZodType<
  TenantSummaryResponse[]
> = z.array(tenantSummaryResponseSchema);

export const createTenantResponseSchema: z.ZodType<CreateTenantResponse> =
  z.object({
    tenantId: tenantIdSchema,
    name: z.string().min(1),
    slug: z.string().min(2).max(64).regex(TENANT_SLUG_REGEX),
    role: tenantRoleSchema,
    createdAt: z.string().min(1),
  });

export const tenantContextResponseSchema: z.ZodType<TenantContextResponse> =
  z.object({
    tenantId: tenantIdSchema,
    role: tenantRoleSchema,
  });

export const tenantsListApiResponseSchema: z.ZodType<TenantsListResponse> =
  z.object({
    tenants: tenantSummaryListResponseSchema,
  });

export const createTenantApiResponseSchema: z.ZodType<CreateTenantApiResponse> =
  z.object({
    tenant: createTenantResponseSchema,
  });

export const selectTenantApiResponseSchema: z.ZodType<SelectTenantApiResponse> =
  z.object({
    context: tenantContextResponseSchema,
  });

export const TENANT_MEMBER_STATUSES = [
  "active",
  "invited",
  "disabled",
] as const;

export const ASSIGNABLE_TENANT_ROLES = [
  "admin",
  "analyst",
  "viewer",
] as const;

export const assignableTenantRoleSchema = z.enum(ASSIGNABLE_TENANT_ROLES, {
  error: "Rol admin, analyst veya viewer olmalıdır.",
});

export const tenantMemberUserIdSchema = z
  .string({ error: "Kullanıcı kimliği zorunludur." })
  .pipe(z.uuid("Geçerli bir kullanıcı kimliği (UUID) girin."))
  .refine((value) => value.toLowerCase() !== NIL_UUID, {
    message: "Kullanıcı kimliği boş UUID olamaz.",
  });

export const tenantMemberDtoSchema = z.object({
  userId: tenantMemberUserIdSchema,
  email: z.string(),
  userName: z.string(),
  role: tenantRoleSchema,
  status: z.enum(TENANT_MEMBER_STATUSES),
  joinedAt: z.iso.datetime({ offset: true }),
  updatedAt: z.iso.datetime({ offset: true }),
});

export const tenantMembersListResponseSchema = z.array(tenantMemberDtoSchema);

export const addTenantMemberSchema = z.object({
  email: z
    .string({ error: "E-posta adresi zorunludur." })
    .trim()
    .min(1, "E-posta adresi boş olamaz.")
    .pipe(z.email("Geçerli bir e-posta adresi girin.")),
  role: assignableTenantRoleSchema,
});

export const updateTenantMemberRoleSchema = z.object({
  role: assignableTenantRoleSchema,
});
