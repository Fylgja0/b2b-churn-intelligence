export interface AuthUserResponse {
  id: string;
  email: string;
  userName: string;
  createdAt: string;
}

export interface BackendAuthResponse {
  accessToken: string;
  tokenType: string;
  expiresAt: string;
  user: AuthUserResponse;
}

export interface SessionResponse {
  user: AuthUserResponse;
}

export interface ApiErrorResponse {
  status: number;
  title: string;
  detail?: string;
  errors?: Record<string, string[]>;
}
