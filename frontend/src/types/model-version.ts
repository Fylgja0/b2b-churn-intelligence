export interface ModelVersionDto {
  id: string;
  version: string;
  modelName: string;
  configurationKey: string;
  targetName: string;
  calibrationMethod: string;
  scenario: string;
  observationDate: string;
  datasetCutoffDate: string;
  validationStatus: string;
  isActive: boolean;
  createdAt: string;
}

export interface PagedModelVersionsResponse {
  items: ModelVersionDto[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export interface ListModelVersionsParams {
  page?: number;
  pageSize?: number;
  modelName?: string;
  configurationKey?: string;
  isActive?: boolean;
}
