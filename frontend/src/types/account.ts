export interface AccountDto {
  id: string;
  tenantId: string;
  externalAccountId: string;
  accountName: string | null;
  segment: string;
  acquisitionChannel: string;
  region: string | null;
  accountCreatedDate: string;
  metadata: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface PagedAccountsResponse {
  items: AccountDto[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export interface ListAccountsParams {
  page?: number;
  pageSize?: number;
  segment?: string;
  acquisitionChannel?: string;
}

export interface AccountWritePayload {
  externalAccountId: string;
  accountName: string | null;
  segment: string;
  acquisitionChannel: string;
  region: string | null;
  accountCreatedDate: string;
  metadata: string | null;
}

export type CreateAccountPayload = AccountWritePayload;
export type UpdateAccountPayload = AccountWritePayload;
