import { apiFetch } from './api'

export interface ClubManager { id: string; displayName: string; email: string }
export interface ClubInvitation { email: string; expiresAt: string; expired: boolean; forTransfer: boolean }
export interface ClubSummary {
  id: string
  name: string
  status: string
  contactEmail: string | null
  district: string | null
  municipality: string | null
  parish: string | null
  createdAt: string
  manager: ClubManager | null
  invitation: ClubInvitation | null
}
export interface CreateClubInput {
  name: string
  contactEmail: string
  district: string
  municipality: string
  parish: string
  managerEmail: string
}
export interface CreatedClub { club: ClubSummary; emailSent: boolean }
export interface ResentInvitation { invitation: ClubInvitation; emailSent: boolean }

export type RequestStatus = 'pending' | 'executed' | 'rejected' | 'cancelled' | 'expired'
export type RequestKind =
  | 'mfa_reset' | 'admin_disable' | 'manager_transfer'
  | 'club_suspend' | 'club_reactivate' | 'tournament_suspend' | 'tournament_resume' | 'tournament_cancel'
export interface StaffRequest {
  id: string
  kind: string
  status: RequestStatus
  requestedBy: string
  requestedByName: string
  targetStaffId: string | null
  targetName: string | null
  targetEmail: string | null
  reason: string
  createdAt: string
  expiresAt: string
  decidedBy: string | null
  decisionNote: string | null
  executedAt: string | null
  closedAt: string | null
  failureCode: string | null
  newEmail: string | null
  targetClubId: string | null
  targetTournamentId: string | null
  registrationClosesAt: string | null
}
export interface CreateRequestInput {
  kind: RequestKind
  targetEmail?: string
  targetId?: string
  reason: string
  newEmail?: string
  registrationClosesAt?: string
}

export interface RefundDue {
  id: string
  tournamentId: string
  tournamentName: string
  teamName: string
  amountCents: number
  reason: string
  status: 'pending' | 'done'
  createdAt: string
}

export function formatEuros(cents: number): string {
  return (cents / 100).toLocaleString('pt-PT', { style: 'currency', currency: 'EUR' })
}

export interface AdminTournament {
  id: string
  name: string
  organizerName: string
  status: string
  suspended: boolean
  suspendedAt: string | null
  suspensionReason: string | null
  startsOn: string
  endsOn: string
  registrationClosesAt: string
  teamsRegistered: number
}

const B = '/api/v1/staff'

export const admin = {
  clubs: () => apiFetch<{ items: ClubSummary[] }>(`${B}/clubs`),
  createClub: (input: CreateClubInput) => apiFetch<CreatedClub>(`${B}/clubs`, { body: input }),
  resendInvitation: (clubId: string, managerEmail?: string) =>
    apiFetch<ResentInvitation>(`${B}/clubs/${clubId}/resend-invitation`, { body: managerEmail ? { managerEmail } : {} }),
  refunds: () => apiFetch<{ items: RefundDue[]; pendingCents: number }>(`${B}/refunds`),
  tournaments: () => apiFetch<{ items: AdminTournament[] }>(`${B}/tournaments`),
  requests: (status: RequestStatus) => apiFetch<{ items: StaffRequest[] }>(`${B}/requests?status=${status}`),
  createRequest: (input: CreateRequestInput) => apiFetch<StaffRequest>(`${B}/requests`, { body: input }),
  approve: (id: string) => apiFetch<StaffRequest>(`${B}/requests/${id}/approve`, { body: {} }),
  reject: (id: string, note: string) => apiFetch<StaffRequest>(`${B}/requests/${id}/reject`, { body: { note } }),
  cancel: (id: string) => apiFetch<StaffRequest>(`${B}/requests/${id}/cancel`, { body: {} }),
}

export const KIND_LABEL: Record<string, string> = {
  mfa_reset: 'Repor o MFA de uma conta',
  admin_disable: 'Desativar um administrador',
  manager_transfer: 'Transferir a conta de um gestor',
  club_suspend: 'Suspender um clube',
  club_reactivate: 'Reativar um clube',
  tournament_suspend: 'Suspender um torneio',
  tournament_resume: 'Retomar um torneio',
  tournament_cancel: 'Cancelar um torneio',
}

/** Pedidos que se abrem a partir do email da conta (os de clubes e torneios abrem-se nas suas páginas). */
export const ACCOUNT_KINDS: RequestKind[] = ['mfa_reset', 'admin_disable', 'manager_transfer']

export const STATUS_LABEL: Record<RequestStatus, string> = {
  pending: 'Por decidir',
  executed: 'Executados',
  rejected: 'Rejeitados',
  cancelled: 'Cancelados',
  expired: 'Expirados',
}

export const STATUS_ORDER: RequestStatus[] = ['pending', 'executed', 'rejected', 'cancelled', 'expired']

export const TOURNAMENT_STATUS_LABEL: Record<string, string> = {
  registration_open: 'Inscrições abertas',
  registration_closed: 'Inscrições fechadas',
  ongoing: 'A decorrer',
  finished: 'Terminado',
  cancelled: 'Cancelado',
}

export function formatDate(iso: string): string {
  return new Date(iso).toLocaleString('pt-PT', { dateStyle: 'short', timeStyle: 'short' })
}
