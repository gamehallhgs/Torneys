import { ApiError, apiFetch, apiUpload } from './api'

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
  | 'settings_change' | 'venue_restore' | 'tournament_publish' | 'tournament_suspend_request' | 'tournament_cancel_request' | 'tournament_dates_request'

/** O que se pede para mudar nas definições; o que não vier não muda. */
export interface SettingsChanges {
  lockedFields?: string[] | null
  correctionWindowManagerHours?: number | null
  defaultCommissionPercent?: number | null
  maxTournamentsPerClub?: number | null
}
export interface PlatformSettings {
  lockedFields: string[]
  correctionWindowManagerHours: number
  defaultCommissionPercent: number
  maxTournamentsPerClub?: number
  allLockableFields: string[]
  limits: {
    correctionWindowHours: { min: number; max: number }
    commissionPercent: { min: number; max: number }
    maxTournamentsPerClub?: { min: number; max: number }
  }
  pendingRequestId: string | null
}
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
  settings?: SettingsChanges | null
  targetVenueId?: string | null
  startsOn?: string | null
  endsOn?: string | null
}
export interface CreateRequestInput {
  kind: RequestKind
  targetEmail?: string
  targetId?: string
  reason: string
  newEmail?: string
  registrationClosesAt?: string
  settings?: SettingsChanges
  /** Só no pedido de mudança de datas (YYYY-MM-DD). */
  startsOn?: string
  endsOn?: string
}

export interface AuditEntry {
  id: number
  at: string
  actorRole: string
  actorEmail: string | null
  actorName: string | null
  clubName: string | null
  action: string
  targetType: string
  targetId: string | null
  reason: string | null
  before: unknown
  after: unknown
}

/** Filtros da auditoria; `from`/`to` são datas ISO completas (o `to` é exclusivo). */
export interface AuditFilters {
  action?: string
  actor?: string
  targetType?: string
  targetId?: string
  clubId?: string
  from?: string
  to?: string
}

export function auditQuery(f: AuditFilters, beforeId?: number): string {
  const p = new URLSearchParams()
  for (const [k, v] of Object.entries(f)) if (v) p.set(k, v)
  if (beforeId !== undefined) p.set('beforeId', String(beforeId))
  const q = p.toString()
  return q ? `?${q}` : ''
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
  clubId: string
  district: string | null
  municipality: string | null
  status: string
  suspended: boolean
  suspendedAt: string | null
  suspensionReason: string | null
  startsOn: string
  endsOn: string
  registrationOpensAt: string | null
  registrationClosesAt: string
  teamsRegistered: number
  /** Já houve o 1.º pagamento: antes disso só se cancela; depois só se suspende e reembolsa. */
  hasPayments: boolean
  /** O clube está suspenso: o torneio não se retoma (reembolsar continua possível). */
  clubSuspended: boolean
}

const B = '/api/v1/staff'

export interface Venue {
  id: string
  clubId: string
  name: string
  address: string
  district: string
  municipality: string
  latitude: number | null
  longitude: number | null
  archived: boolean
  createdAt: string
  /** 13a-4: arquivado por um administrador (o gestor só o recupera por pedido). */
  archivedByAdmin?: boolean
  archiveReason?: string | null
  restoreRequest?: RestoreRequest | null
}
export interface RestoreRequest {
  id: string
  status: RequestStatus
  reason: string
  createdAt: string
  expiresAt: string
  decisionNote: string | null
}
export interface VenueInput {
  name: string
  address: string
  district: string
  municipality: string
  latitude?: number | null
  longitude?: number | null
}
/** Rascunho de torneio (13b). */
export interface TournamentDraft {
  id: string
  clubId: string
  clubName: string
  name: string
  description: string | null
  sport: string
  format: string
  hasThirdPlace: boolean
  tiebreakers: string[]
  gender: string
  minAge: number
  maxAge: number | null
  minTeams: number
  maxTeams: number | null
  minPlayersPerTeam: number
  maxPlayersPerTeam: number
  entryFeeCents: number
  startsOn: string
  endsOn: string
  registrationOpensAt: string | null
  registrationClosesAt: string
  venueId: string | null
  extraVenueIds?: string[]
  venueName: string | null
  locationName: string
  locationAddress: string | null
  district: string | null
  municipality: string | null
  rules: string[]
  commissionPercent: number | null
  status: string
  hasCover: boolean
  coverKey: string | null
  publishPending: boolean
  needsApproval: boolean
}

/** Torneio publicado para o formulário de edição (13c-2): `lockedFields` = campos já bloqueados pelo 1.º pagamento. */
export interface PublishedDetail {
  tournament: TournamentDraft
  hasPayments: boolean
  lockedFields: string[]
  canEdit: boolean
}
export interface UpdatePublishedResult {
  tournament: TournamentDraft
  changed: string[]
  notified: boolean
}

/** Torneio já publicado (13c-1). */
export interface PublishedTournament {
  id: string
  clubId: string
  clubName: string
  name: string
  sport: string
  format: string
  status: string
  suspended: boolean
  startsOn: string
  endsOn: string
  registrationOpensAt: string | null
  registrationClosesAt: string
  minTeams: number
  maxTeams: number | null
  entryFeeCents: number
  hasCover: boolean
  coverKey: string | null
  hasPayments: boolean
  /** 13d-1: quando ficou à espera da decisão do gestor (prazo passou sem o mínimo de equipas). */
  awaitingDecisionAt?: string | null
  /** Quando o torneio é cancelado automaticamente se o gestor não decidir. */
  decisionDeadline?: string | null
  teamsTotal: number
  teamsConfirmed: number
  freeSlots: number | null
}
export interface PublishedTeam {
  id: string
  name: string
  colorHex: string
  isDemo: boolean
  leaderName: string | null
  players: number
  paid: number
  state: 'forming' | 'queued' | 'reserved' | 'confirmed'
  /** 15a: equipa que saiu do torneio continua na lista, com o motivo do gestor. */
  withdrawn?: boolean
  withdrawnReason?: string | null
}
export type ContestStatus = 'pending' | 'proposed' | 'accepted' | 'rejected'
/** 15c: contestação da exclusão de uma equipa, vista pelo admin. */
export interface TeamContest {
  id: string; status: ContestStatus; createdAt: string; message: string
  team: { id: string; name: string }; tournament: { id: string; name: string }
  club: string | null; leader: string | null
  exclusion: { reason: string | null; rule: string | null; at: string | null }
  refundCents: number
  proposal: { decision: 'accept' | 'reject'; note: string | null; by: string | null; at: string | null } | null
  canConfirm: boolean; canPropose: boolean
  decision: { note: string | null; at: string; accepted: boolean } | null
}
/** 15a: um jogador de uma equipa (sem email, telefone nem data de nascimento completa). */
export interface TeamMember {
  name: string; age: number | null; gender: string | null; isLeader: boolean; paid: boolean; joinedAt: string | null
}
export interface TeamMembersResult {
  team: { id: string; name: string; withdrawn: boolean; withdrawnReason: string | null }
  members: TeamMember[]
}
export interface PublishResult {
  published: boolean
  requested: boolean
}
export interface DraftInput {
  name: string
  description: string | null
  sport: string
  format: string
  hasThirdPlace: boolean
  tiebreakers: string[]
  gender: string
  minAge: number | null
  maxAge: number | null
  minTeams: number | null
  maxTeams: number | null
  minPlayersPerTeam: number | null
  maxPlayersPerTeam: number | null
  entryFeeCents: number | null
  startsOn: string
  endsOn: string
  registrationOpensAt: string | null
  registrationClosesAt: string | null
  venueId: string
  extraVenueIds?: string[]
  rules: string[]
}
export const SPORT_LABEL: Record<string, string> = { football7: 'Futebol 7', football9: 'Futebol 9', football11: 'Futebol 11', futsal: 'Futsal' }
/** Mínimo de jogadores por equipa de cada modalidade (= titulares); o servidor valida o mesmo. */
export const MIN_PLAYERS: Record<string, number> = { football7: 7, football9: 9, football11: 11, futsal: 5 }
export const FORMAT_LABEL: Record<string, string> = {
  single_elimination: 'Eliminatória simples', groups_knockout: 'Grupos + eliminatória', league: 'Liga', league_knockout: 'Liga + eliminatórias',
}
export const GENDER_LABEL: Record<string, string> = {
  mixed: 'Misto', male: 'Masculino', female: 'Feminino', non_binary: 'Não binário', other: 'Outro',
}
/** Catálogo de critérios de desempate (14i-2), pela ordem fixa por defeito (a da 14d). «Fora de casa» só conta com o campo neutro desligado. */
export const TIEBREAKER_LABEL: Record<string, string> = {
  points: 'Pontos', goal_difference: 'Diferença de golos', goals_for: 'Golos marcados', away_goals_for: 'Golos marcados fora de casa',
  wins: 'Vitórias', away_wins: 'Vitórias fora de casa', opponents: 'Desempenho dos adversários enfrentados', fair_play: 'Fair play',
}
export const DEFAULT_TIEBREAKERS: string[] = Object.keys(TIEBREAKER_LABEL)
/** ISO (UTC) → valor de <input type="datetime-local"> na hora local. */
export function toLocalInput(iso: string | null): string {
  if (!iso) return ''
  const d = new Date(iso)
  const p = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`
}
export function fromLocalInput(v: string): string | null {
  return v ? new Date(v).toISOString() : null
}

export interface GeoDistrict { name: string; municipalities: string[] }

export const geo = {
  districts: () => apiFetch<GeoDistrict[]>(`${B}/geo/districts`),
  parishes: (district: string, municipality: string) =>
    apiFetch<{ items: string[] }>(`${B}/geo/parishes?district=${encodeURIComponent(district)}&municipality=${encodeURIComponent(municipality)}`),
}

export interface DateConfirmation {
  id: string
  teamName: string
  status: 'pending' | 'confirmed' | 'declined' | 'expired'
  deadlineAt: string
  newStartsOn: string
  newEndsOn: string
  decidedAt: string | null
}

export const DATE_CONFIRMATION_LABEL: Record<DateConfirmation['status'], string> = {
  pending: 'Por responder',
  confirmed: 'Continua',
  declined: 'Saiu (não quis continuar)',
  expired: 'Saiu (sem resposta)',
}

export interface KnockoutSlot { kind: 'team' | 'winner' | 'loser'; team: string | null; match: number | null }
export interface KnockoutMatch { number: number; thirdPlace: boolean; tie: number; leg: number; home: KnockoutSlot; away: KnockoutSlot }
export interface KnockoutRound { number: number; label: string; matches: KnockoutMatch[] }
export interface KnockoutPreview { seed: number; size: number; twoLegs: boolean; teams: number; byes: string[]; matchCount: number; rounds: KnockoutRound[] }
export interface KnockoutPreviewInput {
  teamCount?: number
  teams?: string[]
  byeMode: 'registration' | 'random' | 'manual'
  byeTeams?: string[]
  pairing: 'registration' | 'random'
  thirdPlace: boolean
  twoLegs?: boolean
  hosting?: 'manual' | 'draw'
  swapTies?: number[]
  seed?: number
}

export const BYE_MODE_LABEL: Record<KnockoutPreviewInput['byeMode'], string> = {
  registration: 'Por ordem de inscrição',
  random: 'Ao acaso',
  manual: 'À mão',
}

export interface LeagueMatch { number: number; home: string; away: string }
export interface LeagueRound { number: number; leg: number; rest: string | null; resting?: string[]; matches: LeagueMatch[] }
export interface LeaguePreview {
  seed: number; teams: number; legs: number; gameLimit?: number | null; validLimits?: number[]; order: string[]; roundsPerLeg: number
  matchCount: number; rounds: LeagueRound[]
}
export interface LeaguePreviewInput { teamCount?: number; teams?: string[]; legs: 1 | 2; order: 'registration' | 'random'; seed?: number; gameLimit?: number }

/** Jogos por equipa possíveis para N equipas: p ≤ N−1 e N×p par (p = N−1 é a liga completa). */
export function validGameLimits(teams: number): number[] {
  if (!Number.isInteger(teams) || teams < 2) return []
  return Array.from({ length: teams - 1 }, (_, i) => i + 1).filter((p) => (teams * p) % 2 === 0)
}

export interface GroupRound { number: number; leg: number; resting?: string[]; matches: LeagueMatch[] }
export interface GroupPreviewGroup { name: string; teams: string[]; matchCount: number; rounds: GroupRound[] }
export interface GroupsPreview {
  seed: number; teams: string[]; legs: number; groupCount: number; validGroupCounts: number[]; matchCount: number; groups: GroupPreviewGroup[]
}
export interface GroupsPreviewInput {
  teamCount?: number; teams?: string[]; groupCount?: number; legs?: 1 | 2; distribution?: 'draw' | 'manual'; seed?: number; groups?: string[][]
}

export interface AdvancePreview {
  seed: number; groupSizes: number[]; validPerGroup: number[]; validExtraBest: number[]; qualified: number; perGroup: number; extraBest: number
  seeds: string[]; sameGroupFirstRound: number; size: number; twoLegs: boolean; byes: string[]; matchCount: number; rounds: KnockoutRound[]
}
export interface AdvancePreviewInput {
  teams: string[]; groupCount: number; perGroup: number; extraBest: number; byeMode: 'winners' | 'random' | 'manual'
  byeTeams?: string[]; thirdPlace: boolean; seed: number
}

export interface LeagueAdvancePreview {
  seed: number; validTopK: number[]; qualified: number; seeds: string[]; size: number; twoLegs: boolean; byes: string[]
  matchCount: number; rounds: KnockoutRound[]
}
export interface LeagueAdvanceInput {
  teamCount?: number; teams?: string[]; topK: number; byeMode: 'best' | 'random' | 'manual'; byeTeams?: string[]; thirdPlace: boolean; seed?: number
}
export const LEAGUE_BYE_LABEL: Record<LeagueAdvanceInput['byeMode'], string> = {
  best: 'Os melhores classificados',
  random: 'Ao acaso',
  manual: 'À mão',
}

export interface StandingsGame {
  home: string; away: string; homeGoals: number; awayGoals: number; homeYellow?: number; homeRed?: number; awayYellow?: number; awayRed?: number
}
export interface StandingsRow {
  position: number; rank: number; tied: boolean; team: string; played: number; won: number; drawn: number; lost: number
  goalsFor: number; goalsAgainst: number; goalDifference: number; points: number; awayGoalsFor: number; awayWins: number
  opponentPoints: number; opponentGoalDifference: number; opponentGoalsFor: number; fairPlay: number; qualified: boolean
}
export interface StandingsPreview { neutral: boolean; criteria: string[]; needsManualDecision: boolean; boundaryTied: boolean; rows: StandingsRow[] }
export interface StandingsInput { teams: string[]; games: StandingsGame[]; neutral: boolean; qualifyCount?: number }

export interface Score { a: number; b: number }
export interface TieInput { teamA: string; teamB: string; legs: Score[]; extraTimeEnabled: boolean; extraTime?: Score; penalties?: Score }
export interface TieOutcome { winner: string | null; decidedBy: 'aggregate' | 'extra_time' | 'penalties' | null; needs: 'extra_time' | 'penalties' | null; aggregateA: number; aggregateB: number }

/** «Casa 2-1 Fora» ou «Casa 2-1 Fora ; 1,0,0,1» (amarelos e vermelhos da casa, amarelos e vermelhos de fora). */
export function parseGameLine(line: string): StandingsGame | null {
  const m = /^(.+?)\s+(\d+)\s*[-–x]\s*(\d+)\s+(.+?)(?:\s*;\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+))?$/.exec(line.trim())
  if (!m) return null
  const game: StandingsGame = { home: m[1].trim(), away: m[4].trim(), homeGoals: Number(m[2]), awayGoals: Number(m[3]) }
  if (m[5] !== undefined) {
    game.homeYellow = Number(m[5])
    game.homeRed = Number(m[6])
    game.awayYellow = Number(m[7])
    game.awayRed = Number(m[8])
  }
  return game
}

/** «2-1» → {a: 2, b: 1}. */
export function parseScore(text: string): Score | null {
  const m = /^\s*(\d+)\s*[-–x]\s*(\d+)\s*$/.exec(text)
  return m ? { a: Number(m[1]), b: Number(m[2]) } : null
}

export interface ProposalItem {
  key: string; title: string; summary: string; totalGames: number; minGamesPerTeam: number; byes: number; score: number; warnings: string[]
  config: { groupCount: number | null; perGroup: number | null; extraBest: number | null; topK: number | null; legs: number; gameLimit: number | null; twoLegsKnockout: boolean }
}
export interface ProposalsPreview {
  teamCount: number; capacity: number | null; slotMinutes: number | null; gamesPerFieldPerDay: number[]; proposals: ProposalItem[]
  extraTimeMinutes?: number; notes?: string[]
}
export interface DayWindow { start: string; end: string }
export interface ProposalsInput {
  teamCount: number; format: 'knockout' | 'league' | 'groups' | 'league_knockout'
  modality?: 'f7' | 'f9' | 'f11' | 'futsal'; fields?: number; marginMinutes?: number; days?: DayWindow[]
  partMinutes?: number; breakMinutes?: number; extraTimeMinutes?: number
}
export const MODALITY_LABEL: Record<NonNullable<ProposalsInput['modality']>, string> = { f7: 'Futebol 7', f9: 'Futebol 9', f11: 'Futebol 11', futsal: 'Futsal' }
export const PROPOSAL_FORMAT_LABEL: Record<ProposalsInput['format'], string> = {
  knockout: 'Eliminatória',
  league: 'Liga',
  groups: 'Grupos + eliminatória',
  league_knockout: 'Liga + eliminatória',
}

export const ADVANCE_BYE_LABEL: Record<AdvancePreviewInput['byeMode'], string> = {
  winners: 'Os melhores 1.º classificados dos grupos',
  random: 'Ao acaso',
  manual: 'À mão',
}

/** Números de grupos possíveis para N equipas: pelo menos 2 equipas por grupo, no máximo 26 grupos. */
export function validGroupCounts(teams: number): number[] {
  if (!Number.isInteger(teams) || teams < 2) return []
  return Array.from({ length: Math.min(26, Math.floor(teams / 2)) }, (_, i) => i + 1)
}

/** Tamanhos dos grupos: diferem no máximo em 1, os primeiros grupos ficam com mais uma equipa. */
export function groupSizes(teams: number, groups: number): number[] {
  if (groups < 1) return []
  return Array.from({ length: groups }, (_, i) => Math.floor(teams / groups) + (i < teams % groups ? 1 : 0))
}

/** Em ida e volta os lados referem confrontos (dois jogos), senão jogos. */
export function slotLabel(s: KnockoutSlot, twoLegs = false): string {
  if (s.kind === 'team') return s.team ?? '?'
  const what = twoLegs ? 'confronto' : 'jogo'
  return s.kind === 'winner' ? `Vencedor do ${what} ${s.match}` : `Derrotado do ${what} ${s.match}`
}

export const LEG_LABEL: Record<number, string> = { 1: 'ida', 2: 'volta' }

/** 14f-2: gerar, ver, apagar e publicar os jogos de um torneio (só o gestor gera; o admin só vê). */
export interface GenerationSpec {
  format: ProposalsInput['format']
  groupCount?: number
  manualGroups?: string[][]
  legs?: number
  gameLimit?: number
  perGroup?: number
  extraBest?: number
  topK?: number
  thirdPlace?: boolean
  twoLegsKnockout?: boolean
  byeMode?: 'registration' | 'random' | 'manual'
  byeTeams?: string[]
  hosting?: 'manual' | 'draw'
  pairing?: 'registration' | 'random'
  seed?: number
}
/** 14h: durações do jogo, intervalo e prolongamento (iguais para todos os jogos do torneio). */
export interface Durations { partMinutes: number; breakMinutes: number; extraTimeEnabled: boolean; extraPartMinutes: number; extraPauseMinutes: number }
export interface DurationLimits {
  partMinutes: { min: number; max: number }; breakMinutes: { min: number; max: number }
  extraPartMinutes: { min: number; max: number }; extraPauseMinutes: { min: number; max: number }; marginMinutes: { min: number; max: number }
}
export interface DurationDefaults { marginMinutes: number; sports: Record<string, Durations>; limits: DurationLimits }
export interface DurationsUpdate {
  partMinutes?: number; breakMinutes?: number; extraTimeEnabled?: boolean; extraPartMinutes?: number; extraPauseMinutes?: number; neutralField?: boolean
}

/** Tempo que o prolongamento pode ainda ocupar num jogo (2 períodos + pausa); 0 se estiver desligado. */
export function extraTimeTotal(d: Durations): number {
  return d.extraTimeEnabled ? 2 * d.extraPartMinutes + d.extraPauseMinutes : 0
}

export interface GenerationTeam { id: string; name: string }
export interface GenerationStatus {
  tournament: { id: string; name: string; status: string; suspended: boolean; minTeams: number; neutralField: boolean; format: ProposalsInput['format'] }
  canEdit: boolean
  eligible: boolean
  blockedCode: string | null
  blockedMessage: string | null
  teams: GenerationTeam[]
  durations: Durations
  durationsLocked: boolean
  hasKnockout: boolean
  defaults: Durations
  limits: DurationLimits
  generated: boolean
  gameCount: number
  hasResults: boolean
  generatedAt: string | null
  publishedAt: string | null
  published: boolean
  config: (GenerationSpec & { seed: number }) | null
}
export interface GameTeamRef { id: string; name: string | null }
export interface GeneratedGameItem {
  id?: string; matchNumber: number; stage: string; groupName: string | null; roundNumber: number; roundLabel: string | null
  home: GameTeamRef | null; away: GameTeamRef | null; homeSource: string | null; awaySource: string | null
  leg: number; tieNumber: number | null; scheduledAt?: string | null; fieldName?: string | null; status?: string
  homeGoals?: number | null; awayGoals?: number | null
  /** 14i: jogo anulado, decidido administrativamente (1–0) e equipas que já saíram. */
  annulled?: boolean; decidedAdministratively?: boolean; adminReason?: string | null
  homeWithdrawn?: boolean; awayWithdrawn?: boolean
}

/** 14i: equipa confirmada, com o estado de saída. */
export interface TournamentTeam {
  id: string; name: string; withdrawn: boolean; withdrawnKind: 'voluntary' | 'manager' | 'excluded' | null
  withdrawnReason: string | null; withdrawnAt: string | null
  /** 15b: regra violada (exclusão) e segundos que ainda faltam para o gestor poder desfazer. */
  excludedRule?: string | null; undoSecondsLeft?: number | null
  /** 15c: contestação do líder (o gestor só vê, quem decide são 2 admins). */
  contest?: { status: ContestStatus; message: string; decisionNote: string | null } | null
}
export interface WithdrawalChange { gameId: string; matchNumber: number; kind: 'annul' | 'admin_win' | 'admin_skip'; winnerTeamId: string | null; winnerName: string }
export interface WithdrawalFill { gameId: string; matchNumber: number; side: 'home' | 'away'; teamId: string; teamName: string }
export interface WithdrawalPlanDto { changes: WithdrawalChange[]; fills: WithdrawalFill[]; notes: string[] }
export interface WithdrawalResult { preview: boolean; team: { id: string; name: string }; plan: WithdrawalPlanDto; refundNotice: string | null }

/** Texto de uma alteração que a saída de uma equipa provoca. */
export function changeText(c: WithdrawalChange): string {
  if (c.kind === 'annul') return `Jogo ${c.matchNumber}: fica anulado`
  if (c.kind === 'admin_win') return `Jogo ${c.matchNumber}: vitória administrativa (1–0) para ${c.winnerName}`
  return `Jogo ${c.matchNumber}: não se joga; ${c.winnerName} passa o confronto`
}
export interface GamesPreviewResult { seed: number; gameCount: number; items: GeneratedGameItem[] }

/** Quem aparece de cada lado: a equipa, ou de onde vem («1.º Grupo A», «Vencedor do jogo 5»). */
export function gameSide(team: GameTeamRef | null, source: string | null): string {
  return team?.name ?? source ?? 'A definir'
}

/** Menor potência de 2 ≥ n (nº de lugares do quadro). */
export function bracketSize(n: number): number {
  let size = 1
  while (size < n) size *= 2
  return size
}

/** Lugares simbólicos que apuram para a eliminatória (para escolher à mão quem passa direto). */
export function advanceLabels(format: ProposalsInput['format'], groupCount: number, perGroup: number, extraBest: number, topK: number): string[] {
  if (format === 'league_knockout') return Array.from({ length: Math.max(0, topK) }, (_, i) => `${i + 1}.º classificado`)
  if (format !== 'groups') return []
  const labels: string[] = []
  for (let p = 1; p <= perGroup; p++) {
    for (let g = 0; g < groupCount; g++) labels.push(`${p}.º Grupo ${String.fromCharCode(65 + g)}`)
  }
  for (let i = 1; i <= extraBest; i++) labels.push(`${i}.º melhor ${perGroup + 1}.º`)
  return labels
}

export interface StandingRow {
  position: number
  teamId: string
  name: string
  played: number
  won: number
  drawn: number
  lost: number
  goalsFor: number
  goalsAgainst: number
  goalDifference: number
  points: number
  tied: boolean
  tieGroup?: number | null
  decided?: boolean
}
export interface BestRow {
  position: number
  groupName: string
  teamId: string
  name: string
  played: number
  won: number
  drawn: number
  lost: number
  goalsFor: number
  goalsAgainst: number
  goalDifference: number
  points: number
  qualifies: boolean
  tied: boolean
  tieGroup: number | null
  decided: boolean
}
export interface TieDecisionItem {
  id: string
  scope: 'table' | 'best'
  group: string | null
  teamIds: string[]
  teamNames: string[]
  reason: string
  decidedAt: string
  active: boolean
}
export interface StaffStandings {
  tiebreakers: string[]
  neutralField: boolean
  canEdit?: boolean
  groups: { name: string | null; rows: StandingRow[]; complete?: boolean }[]
  best?: { groupPosition: number; slots: number; complete: boolean; rows: BestRow[] } | null
  decisions?: TieDecisionItem[]
}

export const admin = {
  generationStatus: (id: string) => apiFetch<GenerationStatus>(`${B}/club-tournaments/${id}/generation`),
  formatDefaults: () => apiFetch<DurationDefaults>(`${B}/formats/defaults`),
  updateDurations: (id: string, body: DurationsUpdate) =>
    apiFetch<{ durations: Durations; neutralField: boolean }>(`${B}/club-tournaments/${id}/durations`, { method: 'PATCH', body }),
  decideTie: (id: string, body: { scope: 'table' | 'best'; group?: string | null; teamIds: string[]; reason: string }) =>
    apiFetch<{ decided: boolean }>(`${B}/club-tournaments/${id}/standings/decisions`, { body }),
  clearTieDecision: (id: string, decisionId: string) =>
    apiFetch<{ removed: boolean }>(`${B}/club-tournaments/${id}/standings/decisions/${decisionId}`, { method: 'DELETE' }),
  staffStandings: (id: string) => apiFetch<StaffStandings>(`${B}/club-tournaments/${id}/standings`),
  tournamentTeams: (id: string) => apiFetch<{ canEdit: boolean; undoSeconds?: number; items: TournamentTeam[] }>(`${B}/club-tournaments/${id}/roster`),
  withdrawTeam: (id: string, teamId: string, body: { kind: 'voluntary' | 'manager' | 'excluded'; reason: string; preview: boolean; rule?: string }) =>
    apiFetch<WithdrawalResult>(`${B}/club-tournaments/${id}/teams/${teamId}/withdraw`, { body }),
  undoExclusion: (id: string, teamId: string) =>
    apiFetch<{ teamId: string; undone: boolean; gamesRestored: number }>(`${B}/club-tournaments/${id}/teams/${teamId}/exclusion/undo`, { body: {} }),
  annulGame: (id: string, gameId: string, reason: string) =>
    apiFetch<{ gameId: string; status: string }>(`${B}/club-tournaments/${id}/games/${gameId}/annul`, { body: { reason } }),
  restoreGame: (id: string, gameId: string) =>
    apiFetch<{ gameId: string; status: string }>(`${B}/club-tournaments/${id}/games/${gameId}/restore`, { body: {} }),
  decideGame: (id: string, gameId: string, winnerTeamId: string, reason: string) =>
    apiFetch<{ gameId: string; plan: WithdrawalPlanDto }>(`${B}/club-tournaments/${id}/games/${gameId}/administrative`, { body: { winnerTeamId, reason } }),
  setGameTeam: (id: string, gameId: string, side: 'home' | 'away', teamId: string) =>
    apiFetch<{ gameId: string; side: string; teamId: string }>(`${B}/club-tournaments/${id}/games/${gameId}/teams`, { method: 'PUT', body: { side, teamId } }),
  generatedGames: (id: string) => apiFetch<{ published: boolean; items: GeneratedGameItem[] }>(`${B}/club-tournaments/${id}/games`),
  previewGames: (id: string, spec: GenerationSpec) => apiFetch<GamesPreviewResult>(`${B}/club-tournaments/${id}/generation/preview`, { body: { spec } }),
  generateGames: (id: string, spec: GenerationSpec, replace: boolean) =>
    apiFetch<{ seed: number; gameCount: number; replaced: boolean }>(`${B}/club-tournaments/${id}/generation`, { body: { spec, replace } }),
  deleteGames: (id: string) => apiFetch<void>(`${B}/club-tournaments/${id}/generation`, { method: 'DELETE' }),
  publishGames: (id: string) => apiFetch<{ published: boolean; publishedAt: string }>(`${B}/club-tournaments/${id}/generation/publish`, { body: {} }),
  previewProposals: (input: ProposalsInput) => apiFetch<ProposalsPreview>(`${B}/formats/proposals/preview`, { body: input }),
  previewStandings: (input: StandingsInput) => apiFetch<StandingsPreview>(`${B}/formats/standings/preview`, { body: input }),
  previewTie: (input: TieInput) => apiFetch<TieOutcome>(`${B}/formats/tie/preview`, { body: input }),
  previewLeagueAdvance: (input: LeagueAdvanceInput) => apiFetch<LeagueAdvancePreview>(`${B}/formats/league/advance/preview`, { body: input }),
  previewAdvance: (input: AdvancePreviewInput) => apiFetch<AdvancePreview>(`${B}/formats/groups/advance/preview`, { body: input }),
  previewGroups: (input: GroupsPreviewInput) => apiFetch<GroupsPreview>(`${B}/formats/groups/preview`, { body: input }),
  previewLeague: (input: LeaguePreviewInput) => apiFetch<LeaguePreview>(`${B}/formats/league/preview`, { body: input }),
  previewKnockout: (input: KnockoutPreviewInput) => apiFetch<KnockoutPreview>(`${B}/formats/knockout/preview`, { body: input }),
  clubs: () => apiFetch<{ items: ClubSummary[] }>(`${B}/clubs`),
  createClub: (input: CreateClubInput) => apiFetch<CreatedClub>(`${B}/clubs`, { body: input }),
  resendInvitation: (clubId: string, managerEmail?: string) =>
    apiFetch<ResentInvitation>(`${B}/clubs/${clubId}/resend-invitation`, { body: managerEmail ? { managerEmail } : {} }),
  audit: (f: AuditFilters, beforeId?: number) =>
    apiFetch<{ items: AuditEntry[]; nextBefore: number | null }>(`${B}/audit${auditQuery(f, beforeId)}`),
  auditActions: () => apiFetch<{ items: string[] }>(`${B}/audit/actions`),
  /** Descarrega o CSV com os mesmos filtros (a exportação também fica na auditoria). */
  auditCsv: async (f: AuditFilters): Promise<Blob> => {
    const res = await fetch(`${B}/audit/export${auditQuery(f)}`, { credentials: 'same-origin' })
    if (!res.ok) throw new ApiError(res.status, null, 'Não foi possível exportar a auditoria.')
    return res.blob()
  },
  teamContests: (status: 'open' | 'accepted' | 'rejected' | 'all') =>
    apiFetch<{ items: TeamContest[] }>(`${B}/team-contests${status === 'all' ? '' : `?status=${status}`}`),
  proposeContest: (id: string, decision: 'accept' | 'reject', note: string) =>
    apiFetch<{ id: string; status: string }>(`${B}/team-contests/${id}/propose`, { body: { decision, note } }),
  confirmContest: (id: string) => apiFetch<{ id: string; status: string; refundCents: number }>(`${B}/team-contests/${id}/confirm`, { body: {} }),
  opposeContest: (id: string, note: string) => apiFetch<{ id: string; status: string }>(`${B}/team-contests/${id}/oppose`, { body: { note } }),
  refunds: () => apiFetch<{ items: RefundDue[]; pendingCents: number }>(`${B}/refunds`),
  clubVenues: (clubId: string, includeArchived: boolean) =>
    apiFetch<{ items: Venue[] }>(`${B}/venues?clubId=${clubId}${includeArchived ? '&includeArchived=true' : ''}`),
  adminCreateVenue: (clubId: string, input: VenueInput, reason: string) =>
    apiFetch<Venue>(`${B}/clubs/${clubId}/venues`, { body: { ...input, reason } }),
  adminUpdateVenue: (clubId: string, id: string, input: VenueInput, reason: string) =>
    apiFetch<Venue>(`${B}/clubs/${clubId}/venues/${id}`, { method: 'PUT', body: { ...input, reason } }),
  adminArchiveVenue: (clubId: string, id: string, reason: string) =>
    apiFetch<Venue>(`${B}/clubs/${clubId}/venues/${id}/archive`, { body: { reason } }),
  adminRestoreVenue: (clubId: string, id: string, reason: string) =>
    apiFetch<Venue>(`${B}/clubs/${clubId}/venues/${id}/restore`, { body: { reason } }),
  venues: (includeArchived: boolean) =>
    apiFetch<{ items: Venue[] }>(`${B}/venues${includeArchived ? '?includeArchived=true' : ''}`),
  createVenue: (input: VenueInput) => apiFetch<Venue>(`${B}/venues`, { body: input }),
  updateVenue: (id: string, input: VenueInput) => apiFetch<Venue>(`${B}/venues/${id}`, { method: 'PUT', body: input }),
  archiveVenue: (id: string) => apiFetch<Venue>(`${B}/venues/${id}/archive`, { body: {} }),
  drafts: (clubId?: string) => apiFetch<{ items: TournamentDraft[] }>(`${B}/tournament-drafts${clubId ? `?clubId=${clubId}` : ''}`),
  createDraft: (input: DraftInput) => apiFetch<TournamentDraft>(`${B}/tournament-drafts`, { body: input }),
  updateDraft: (id: string, input: DraftInput) => apiFetch<TournamentDraft>(`${B}/tournament-drafts/${id}`, { method: 'PUT', body: input }),
  setDraftCover: (id: string, file: File) => apiUpload<TournamentDraft>(`${B}/tournament-drafts/${id}/cover`, file),
  setPublishedCover: (id: string, file: File) =>
    apiUpload<{ hasCover: boolean; coverKey: string | null }>(`${B}/club-tournaments/${id}/cover`, file),
  removePublishedCover: (id: string) =>
    apiFetch<{ hasCover: boolean; coverKey: string | null }>(`${B}/club-tournaments/${id}/cover`, { method: 'DELETE' }),
  removeDraftCover: (id: string) => apiFetch<TournamentDraft>(`${B}/tournament-drafts/${id}/cover`, { method: 'DELETE' }),
  publishDraft: (id: string) => apiFetch<PublishResult>(`${B}/tournament-drafts/${id}/publish`, { body: {} }),
  publishedTournaments: (clubId?: string) =>
    apiFetch<{ items: PublishedTournament[] }>(`${B}/club-tournaments${clubId ? `?clubId=${clubId}` : ''}`),
  publishedTournament: (id: string) => apiFetch<PublishedDetail>(`${B}/club-tournaments/${id}`),
  updatePublished: (id: string, input: DraftInput) =>
    apiFetch<UpdatePublishedResult>(`${B}/club-tournaments/${id}`, { method: 'PUT', body: input }),
  /** Cancelar antes do 1.º pagamento (como apagar): avisa quem tinha equipa. */
  /** O admin cancela antes do 1.º pagamento (sem pedido): avisa quem tinha equipa. */
  cancelTournament: (id: string, reason: string) =>
    apiFetch<{ cancelled: boolean }>(`${B}/tournaments/${id}/cancel`, { body: { reason } }),
  dateConfirmations: (id: string) => apiFetch<{ items: DateConfirmation[] }>(`${B}/club-tournaments/${id}/date-confirmations`),
  setConfirmationDeadline: (id: string, hours: number) =>
    apiFetch<{ updated: number }>(`${B}/club-tournaments/${id}/date-confirmations/deadline`, { body: { hours } }),
  extendRegistration: (id: string, registrationClosesAt: string) =>
    apiFetch<{ extended: boolean; registrationClosesAt: string }>(`${B}/club-tournaments/${id}/extend-registration`, { body: { registrationClosesAt } }),
  cancelPublished: (id: string, reason: string) =>
    apiFetch<{ cancelled: boolean }>(`${B}/club-tournaments/${id}/cancel`, { body: { reason } }),
  teamMembers: (id: string, teamId: string) => apiFetch<TeamMembersResult>(`${B}/club-tournaments/${id}/teams/${teamId}/members`),
  publishedTeams: (id: string) => apiFetch<{ tournament: PublishedTournament; teams: PublishedTeam[] }>(`${B}/club-tournaments/${id}/teams`),
  deleteDraft: (id: string) => apiFetch<void>(`${B}/tournament-drafts/${id}`, { method: 'DELETE' }),
  restoreVenue: (id: string) => apiFetch<Venue>(`${B}/venues/${id}/restore`, { body: {} }),
  requestVenueRestore: (id: string, reason: string) => apiFetch<StaffRequest>(`${B}/venues/${id}/restore-request`, { body: { reason } }),
  settings: () => apiFetch<PlatformSettings>(`${B}/settings`),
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
  tournament_cancel: 'Reembolsar um torneio',
  settings_change: 'Alterar as definições da plataforma',
  venue_restore: 'Recuperar um local arquivado',
  tournament_publish: 'Publicar o primeiro torneio de um clube',
  tournament_suspend_request: 'Suspender temporariamente um torneio (pedido do gestor)',
  tournament_cancel_request: 'Cancelar com reembolso um torneio (pedido do gestor)',
  tournament_dates_request: 'Mudar as datas de um torneio (pedido do gestor)',
}

export const TEAM_STATE_LABEL: Record<string, string> = {
  forming: 'Em formação',
  queued: 'Fechada, na fila',
  reserved: 'Vaga reservada (a pagar)',
  confirmed: 'Confirmada',
}

export const LOCKABLE_LABEL: Record<string, string> = {
  sport: 'Modalidade',
  age_group: 'Escalão de idade',
  gender: 'Género',
  price: 'Preço',
  format: 'Formato',
  players_per_team: 'Jogadores por equipa',
  location: 'Localidade (distrito/concelho)',
  rules: 'Regras escritas',
  commission: 'Comissão',
  min_teams: 'Mínimo de equipas',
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

/**
 * Etiqueta do estado de um torneio: «Suspenso» sobrepõe-se; publicado mas com a abertura das inscrições no futuro
 * é «Inscrições em breve» (e não «Inscrições abertas»).
 */
export function tournamentStatusLabel(
  t: { status: string; suspended?: boolean; registrationOpensAt?: string | null; awaitingDecisionAt?: string | null },
  now: number = Date.now(),
): string {
  if (t.suspended) return 'Suspenso'
  if (t.awaitingDecisionAt) return 'À espera de decisão do gestor'
  if (t.status === 'registration_open' && t.registrationOpensAt && new Date(t.registrationOpensAt).getTime() > now) {
    return 'Inscrições em breve'
  }
  return TOURNAMENT_STATUS_LABEL[t.status] ?? t.status
}

export function formatDate(iso: string): string {
  return new Date(iso).toLocaleString('pt-PT', { dateStyle: 'short', timeStyle: 'short' })
}

/** Sem acentos e sem maiúsculas, para pesquisar por texto. */
export const plain = (s: string) => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase()

export interface PlaceFilterValue { district: string; municipality: string }

export interface TournamentFilters extends PlaceFilterValue {
  /** Estados ligados (vários ao mesmo tempo; nenhum = todos). «suspended» apanha os suspensos, seja qual for o estado real. */
  states: string[]
  text: string
}
export const NO_TOURNAMENT_FILTERS: TournamentFilters = { states: [], text: '', district: '', municipality: '' }

export function matchesTournament(t: AdminTournament, f: TournamentFilters): boolean {
  if (f.states.length > 0 && !(f.states.includes(t.status) || (t.suspended && f.states.includes('suspended')))) return false
  if (f.district && t.district !== f.district) return false
  if (f.municipality && t.municipality !== f.municipality) return false
  const q = plain(f.text.trim())
  return q === '' || plain(t.name).includes(q) || plain(t.organizerName).includes(q)
}

/** Filtros dos torneios publicados do gestor: estado, texto e datas de realização (o torneio cruza o intervalo «de/até»). */
export interface PublishedFilters {
  states: string[]
  text: string
  /** AAAA-MM-DD; vazio = sem limite. */
  from: string
  to: string
}
export const NO_PUBLISHED_FILTERS: PublishedFilters = { states: [], text: '', from: '', to: '' }

export function matchesPublished(t: PublishedTournament, f: PublishedFilters): boolean {
  if (f.states.length > 0 && !(f.states.includes(t.status) || (t.suspended && f.states.includes('suspended')))) return false
  if (f.from && t.endsOn < f.from) return false
  if (f.to && t.startsOn > f.to) return false
  const q = plain(f.text.trim())
  return q === '' || plain(t.name).includes(q)
}

/** Cancelados e terminados aparecem esmaecidos nas listas. */
export const isInactiveTournament = (t: { status: string }) => t.status === 'cancelled' || t.status === 'finished'

export interface ClubFilters extends PlaceFilterValue {
  /** «active» / «suspended» (vários ao mesmo tempo; nenhum = todos). */
  statuses: string[]
  /** «manager» (tem gestor), «invited» (convite por aceitar), «none» (sem gestor nem convite). */
  managers: string[]
  text: string
}
export const NO_CLUB_FILTERS: ClubFilters = { statuses: [], managers: [], text: '', district: '', municipality: '' }

export function matchesClub(c: ClubSummary, f: ClubFilters): boolean {
  if (f.statuses.length > 0 && !f.statuses.includes(c.status)) return false
  if (f.managers.length > 0) {
    const kinds = [c.manager !== null && 'manager', c.invitation !== null && 'invited', c.manager === null && c.invitation === null && 'none']
    if (!f.managers.some((m) => kinds.includes(m))) return false
  }
  if (f.district && c.district !== f.district) return false
  if (f.municipality && c.municipality !== f.municipality) return false
  const q = plain(f.text.trim())
  return q === '' || plain(c.name).includes(q)
}
