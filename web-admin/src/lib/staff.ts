import { apiFetch } from './api'

export interface StaffClub { id: string; name: string; status: string }
export interface StaffAccount { id: string; email: string; displayName: string; role: string; club: StaffClub | null }
export interface StaffSession {
  state: string // 'pending_mfa' | 'active'
  csrfToken: string
  account: StaffAccount
  expiresAt: string
  idleTimeoutMinutes: number
}
export interface MfaStatus {
  state: string
  totpEnrolled: boolean
  totpPending: boolean
  enrollmentRequired: boolean
  allowedMethods: string[]
  recoveryCodesLeft: number
  reauthValidUntil: string | null
  passkeyEnrolled: boolean
  passkeyCount: number
}
export interface TotpEnroll { secret: string; otpAuthUri: string }
export interface TotpConfirm { state: string; recoveryCodes: string[] | null; setupComplete: boolean }
export interface InvitationInfo { email: string; role: string; clubName: string | null }
export interface ReauthResult { validUntil: string }
export interface PasskeyFinish { state: string; recoveryCodes: string[] | null; setupComplete: boolean }

const B = '/api/v1/staff'

export const staff = {
  session: () => apiFetch<StaffSession>(`${B}/session`),
  login: (email: string, password: string) => apiFetch<StaffSession>(`${B}/login`, { body: { email, password } }),
  logout: () => apiFetch<void>(`${B}/logout`, { method: 'POST', body: {} }),
  inspectInvitation: (token: string) => apiFetch<InvitationInfo>(`${B}/invitations/inspect`, { body: { token } }),
  acceptInvitation: (token: string, displayName: string, password: string) =>
    apiFetch<void>(`${B}/invitations/accept`, { body: { token, displayName, password } }),
  mfaStatus: () => apiFetch<MfaStatus>(`${B}/mfa/status`),
  totpEnroll: () => apiFetch<TotpEnroll>(`${B}/mfa/totp/enroll`, { method: 'POST', body: {} }),
  totpConfirm: (code: string) => apiFetch<TotpConfirm>(`${B}/mfa/totp/confirm`, { body: { code } }),
  sendEmailCode: () => apiFetch<void>(`${B}/mfa/email/send`, { method: 'POST', body: {} }),
  verify: (method: string, code: string) => apiFetch<StaffSession>(`${B}/mfa/verify`, { body: { method, code } }),
  reauth: (method: string, code: string) => apiFetch<ReauthResult>(`${B}/mfa/reauth`, { body: { method, code } }),
  regenerateRecoveryCodes: () =>
    apiFetch<{ recoveryCodes: string[] }>(`${B}/mfa/recovery-codes/regenerate`, { method: 'POST', body: {} }),
  passkeyRegisterOptions: () => apiFetch<Record<string, unknown>>(`${B}/mfa/passkey/register/options`, { method: 'POST', body: {} }),
  passkeyRegisterFinish: (label: string, credential: unknown) =>
    apiFetch<PasskeyFinish>(`${B}/mfa/passkey/register/finish`, { body: { label, credential } }),
  passkeyOptions: () => apiFetch<Record<string, unknown>>(`${B}/mfa/passkey/options`, { method: 'POST', body: {} }),
  passkeyVerify: (credential: unknown) => apiFetch<StaffSession | ReauthResult>(`${B}/mfa/passkey/verify`, { body: { credential } }),
}

export const ROLE_LABEL: Record<string, string> = {
  admin: 'Administrador',
  manager: 'Gestor de clube',
  referee: 'Árbitro',
}

export const METHOD_LABEL: Record<string, string> = {
  totp: 'Aplicação de autenticação',
  email: 'Código por email',
  passkey: 'Passkey',
  recovery: 'Código de recuperação',
}
