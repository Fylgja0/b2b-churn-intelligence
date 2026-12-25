export interface AuthUserResponse {
  id: string;
  email: string;
  userName: string;
  createdAt: string;
}

export interface SessionMetadata {
  accessTokenExpiresAt: string;
  idleExpiresAt: string;
  absoluteExpiresAt: string;
}

export interface BackendAuthResponse {
  accessToken: string;
  tokenType: string;
  expiresAt: string;
  user: AuthUserResponse;
  refreshToken: string;
  sessionId: string;
  idleExpiresAt: string;
  absoluteExpiresAt: string;
}

export interface SessionActivityResponse {
  lastActivityAt: string;
  idleExpiresAt: string;
  absoluteExpiresAt: string;
}

export interface SessionResponse {
  user: AuthUserResponse;
  session?: SessionMetadata;
}

export interface AuthConfigResponse {
  publicRegistrationEnabled: boolean;
  passwordResetEnabled: boolean;
}

export interface AuthMessageResponse {
  message: string;
}

export interface ApiErrorResponse {
  status: number;
  title: string;
  detail?: string;
  errors?: Record<string, string[]>;
}
