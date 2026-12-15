export interface SkippedRecordInfo {
  entityType: string;
  externalId: string;
  reason: string;
}

export interface TenantDataImportReport {
  tenantId: string;
  applied: boolean;
  totalPlanRows: number;
  totalAccountRows: number;
  importableAccounts: number;
  existingAccounts: number;
  accountsToCreate: number;
  accountsCreated: number;
  totalSubscriptionRows: number;
  importableSubscriptions: number;
  existingSubscriptions: number;
  subscriptionsToCreate: number;
  subscriptionsCreated: number;
  skippedRecords: SkippedRecordInfo[];
}
