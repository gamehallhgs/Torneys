import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, test, vi } from 'vitest'
import { setCsrfToken } from './lib/api'
import {
  matchesClub, matchesTournament, NO_CLUB_FILTERS, NO_TOURNAMENT_FILTERS, tournamentStatusLabel, type AdminTournament, type ClubSummary, type StaffRequest,
} from './lib/admin'
import { mockApi, ok, problem, renderApp, sessionOf } from './test-utils'

afterEach(() => {
  vi.unstubAllGlobals()
  setCsrfToken(null)
})

const B = '/api/v1/staff'
const adminSession = () => ok(sessionOf('active'))

const club = (over: Partial<ClubSummary> = {}): ClubSummary => ({
  id: 'c1', name: 'Clube dos Testes', status: 'active', contactEmail: null, district: null, municipality: null, parish: null,
  createdAt: '2026-11-01T10:00:00Z', manager: { id: 'm1', displayName: 'Gestora', email: 'g@teste.pt' }, invitation: null, ...over,
})

const tournament = (over: Partial<AdminTournament> = {}): AdminTournament => ({
  id: 't1', name: 'Taça de Inverno', organizerName: 'Clube A', clubId: 'c1', district: null, municipality: null, status: 'registration_open', suspended: false,
  suspendedAt: null, suspensionReason: null, startsOn: '2026-12-10', endsOn: '2026-12-12',
  registrationOpensAt: null, registrationClosesAt: '2026-12-01T10:00:00Z', teamsRegistered: 3, hasPayments: true, clubSuspended: false, ...over,
})

test('clubes: suspender um clube abre um pedido com o motivo', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/clubs`]: () => ok({ items: [club()] }),
    [`POST ${B}/requests`]: () => ok({}),
  })
  const user = userEvent.setup()
  renderApp('/clubes')
  await user.click(await screen.findByRole('button', { name: 'Suspender clube' }))
  await user.type(screen.getByLabelText('Motivo'), 'Falta de pagamento')
  await user.click(screen.getByRole('button', { name: 'Pedir' }))
  expect(await screen.findByText(/Pedido aberto para «Clube dos Testes»/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/requests`)[0].body).toEqual({ kind: 'club_suspend', targetId: 'c1', reason: 'Falta de pagamento' })
})

test('clubes: um clube suspenso mostra «Reativar clube»', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/clubs`]: () => ok({ items: [club({ status: 'suspended' })] }),
    [`POST ${B}/requests`]: () => ok({}),
  })
  const user = userEvent.setup()
  renderApp('/clubes')
  expect(await screen.findByText('Suspenso')).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Reativar clube' }))
  await user.type(screen.getByLabelText('Motivo'), 'Regularizou')
  await user.click(screen.getByRole('button', { name: 'Pedir' }))
  await screen.findByText(/Pedido aberto/)
  expect(api.of(`POST ${B}/requests`)[0].body).toMatchObject({ kind: 'club_reactivate', targetId: 'c1' })
})

test('torneios: lista, suspender e retomar com novo prazo', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournaments`]: () =>
      ok({ items: [tournament(), tournament({ id: 't2', name: 'Taça de Verão', suspended: true, suspensionReason: 'Pavilhão fechado', suspendedAt: '2026-11-20T10:00:00Z' }), tournament({ id: 't3', name: 'Acabado', status: 'finished' })] }),
    [`POST ${B}/requests`]: () => ok({}),
  })
  const user = userEvent.setup()
  renderApp('/torneios')
  expect(await screen.findByText('Taça de Inverno')).toBeInTheDocument()
  expect(screen.getByText(/Pavilhão fechado/)).toBeInTheDocument()
  // um torneio terminado não tem botão
  expect(screen.getAllByRole('button', { name: /torneio/ })).toHaveLength(6) // suspender/retomar + cancelar + reembolsar, nos dois ativos

  await user.click(screen.getByRole('button', { name: 'Suspender torneio' }))
  await user.type(screen.getByLabelText('Motivo'), 'Pavilhão indisponível')
  await user.click(screen.getByRole('button', { name: 'Pedir' }))
  await screen.findByText(/Pedido aberto para «Taça de Inverno»/)
  expect(api.of(`POST ${B}/requests`)[0].body).toEqual({ kind: 'tournament_suspend', targetId: 't1', reason: 'Pavilhão indisponível' })

  await user.click(screen.getByRole('button', { name: 'Retomar torneio' }))
  await user.type(screen.getByLabelText('Motivo'), 'Resolvido')
  await user.type(screen.getByLabelText('Novo fim das inscrições (se já passou)'), '2030-01-15T12:00')
  await user.click(screen.getByRole('button', { name: 'Pedir' }))
  await screen.findByText(/Pedido aberto para «Taça de Verão»/)
  const body = api.of(`POST ${B}/requests`)[1].body as { kind: string; targetId: string; registrationClosesAt: string }
  expect(body.kind).toBe('tournament_resume')
  expect(body.targetId).toBe('t2')
  expect(new Date(body.registrationClosesAt).getFullYear()).toBe(2030)
})

test('pedidos: mostra o torneio alvo e o novo fim das inscrições', async () => {
  const r: StaffRequest = {
    id: 'r9', kind: 'tournament_resume', status: 'pending', requestedBy: 'other', requestedByName: 'Bruno',
    targetStaffId: null, targetName: 'Taça de Verão', targetEmail: null, reason: 'Resolvido',
    createdAt: '2026-11-21T10:00:00Z', expiresAt: '2026-11-22T10:00:00Z', decidedBy: null, decisionNote: null,
    executedAt: null, closedAt: null, failureCode: null, newEmail: null,
    targetClubId: null, targetTournamentId: 't2', registrationClosesAt: '2030-01-15T12:00:00Z',
  }
  mockApi({ [`GET ${B}/session`]: adminSession, [`GET ${B}/requests?status=pending`]: () => ok({ items: [r] }) })
  renderApp('/pedidos')
  expect(await screen.findByText('Retomar um torneio')).toBeInTheDocument()
  const card = screen.getByText('Retomar um torneio').closest('div')!
  expect(within(card).getByText(/Torneio:/)).toHaveTextContent('Taça de Verão')
  expect(within(card).getByText(/Novo fim das inscrições:/)).toBeInTheDocument()
})

test('torneios: reembolsar (só suspensos) abre um pedido tournament_cancel', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournaments`]: () => ok({ items: [tournament({ suspended: true, suspendedAt: '2026-11-20T10:00:00Z', suspensionReason: 'Obras' })] }),
    [`POST ${B}/requests`]: () => ok({}),
  })
  const user = userEvent.setup()
  renderApp('/torneios')
  await user.click(await screen.findByRole('button', { name: 'Reembolsar torneio' }))
  await user.type(screen.getByLabelText('Motivo'), 'Pavilhão destruído')
  await user.click(screen.getByRole('button', { name: 'Pedir' }))
  await screen.findByText(/Pedido aberto para «Taça de Inverno»/)
  expect(api.of(`POST ${B}/requests`)[0].body).toEqual({ kind: 'tournament_cancel', targetId: 't1', reason: 'Pavilhão destruído' })
})

test('torneios: reembolsar está desativado num torneio que não está suspenso', async () => {
  mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournaments`]: () => ok({ items: [tournament()] }),
  })
  renderApp('/torneios')
  expect(await screen.findByRole('button', { name: 'Reembolsar torneio' })).toBeDisabled()
  // Já houve pagamentos: já não se cancela (suspende-se e reembolsa-se).
  expect(screen.getByRole('button', { name: 'Cancelar torneio' })).toBeDisabled()
  expect(screen.getByRole('button', { name: 'Suspender torneio' })).toBeEnabled()
})

test('torneios: com o clube suspenso não se retoma o torneio, mas reembolsar continua possível', async () => {
  mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournaments`]: () => ok({ items: [tournament({ suspended: true, suspendedAt: '2026-11-20T10:00:00Z', suspensionReason: 'Clube suspenso: x', clubSuspended: true })] }),
  })
  renderApp('/torneios')
  expect(await screen.findByRole('button', { name: 'Retomar torneio' })).toBeDisabled()
  expect(screen.getByRole('button', { name: 'Reembolsar torneio' })).toBeEnabled()
})

test('torneios: cancelados e terminados aparecem esmaecidos', async () => {
  mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournaments`]: () => ok({ items: [tournament(), tournament({ id: 't2', name: 'Acabado', status: 'finished' }), tournament({ id: 't3', name: 'Anulado', status: 'cancelled' })] }),
  })
  renderApp('/torneios')
  await screen.findByText('Taça de Inverno')
  const card = (name: string) => screen.getByRole('heading', { name }).closest('div[class*="rounded"]') as HTMLElement
  expect(card('Taça de Inverno').className).not.toContain('opacity-60')
  expect(card('Acabado').className).toContain('opacity-60')
  expect(card('Anulado').className).toContain('opacity-60')
})

test('torneios: antes do 1.º pagamento só se cancela (logo, com motivo); suspender e reembolsar ficam desativados', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournaments`]: () => ok({ items: [tournament({ hasPayments: false })] }),
    [`POST ${B}/tournaments/t1/cancel`]: () => ok({ cancelled: true }),
  })
  const user = userEvent.setup()
  renderApp('/torneios')
  expect(await screen.findByRole('button', { name: 'Suspender torneio' })).toBeDisabled()
  expect(screen.getByRole('button', { name: 'Reembolsar torneio' })).toBeDisabled()
  await user.click(screen.getByRole('button', { name: 'Cancelar torneio' }))
  const confirm = screen.getByRole('button', { name: 'Confirmar cancelamento' })
  expect(confirm).toBeDisabled()
  await user.type(screen.getByLabelText('Motivo do cancelamento'), 'Criado por engano')
  await user.click(confirm)
  expect(await screen.findByText(/Torneio cancelado\. Quem tinha equipa foi avisado/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/tournaments/t1/cancel`)[0].body).toEqual({ reason: 'Criado por engano' })
})

test('pedidos: o formulário novo só oferece pedidos sobre contas (com email)', async () => {
  mockApi({ [`GET ${B}/session`]: adminSession, [`GET ${B}/requests?status=pending`]: () => ok({ items: [] }) })
  const user = userEvent.setup()
  renderApp('/pedidos')
  await user.click(await screen.findByRole('button', { name: 'Novo pedido' }))
  const select = await screen.findByLabelText('O que queres fazer?')
  const options = within(select).getAllByRole('option').map((o) => o.textContent)
  expect(options).toEqual(['Repor o MFA de uma conta', 'Desativar um administrador', 'Transferir a conta de um gestor'])
})

test('reembolsos: lista o que há por fazer e o total', async () => {
  mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/refunds`]: () =>
      ok({
        pendingCents: 1000,
        items: [{ id: 'f1', tournamentId: 't1', tournamentName: 'Taça de Inverno', teamName: 'Os Tubarões', amountCents: 1000, reason: 'Pavilhão destruído', status: 'pending', createdAt: '2026-11-22T10:00:00Z' }],
      }),
  })
  renderApp('/reembolsos')
  expect(await screen.findByText('Os Tubarões')).toBeInTheDocument()
  expect(screen.getByText(/Motivo: Pavilhão destruído/)).toBeInTheDocument()
  expect(screen.getAllByText(/10,00/).length).toBeGreaterThan(0)
})

const auditEntry = (over = {}) => ({
  id: 7, at: '2026-11-22T10:00:00Z', actorRole: 'admin', actorEmail: 'ana@gamehall.pt', actorName: 'Ana', clubName: null,
  action: 'tournament.cancelled', targetType: 'tournament', targetId: 't1', reason: 'Pavilhão destruído',
  before: { status: 'ongoing' }, after: { refundsDue: 2 }, ...over,
})

test('auditoria: lista com antes/depois, filtros cumulativos e «carregar mais»', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/audit/actions`]: () => ok({ items: ['club.suspended', 'tournament.cancelled'] }),
    [`GET ${B}/audit`]: () => ok({ items: [auditEntry()], nextBefore: 7 }),
    [`GET ${B}/audit?action=tournament.cancelled&actor=ana`]: () => ok({ items: [auditEntry({ id: 5 })], nextBefore: null }),
  })
  const user = userEvent.setup()
  renderApp('/auditoria')
  expect(await screen.findByText('Motivo: Pavilhão destruído')).toBeInTheDocument()
  expect(screen.getByText(/ana@gamehall.pt \(admin\)/)).toBeInTheDocument()
  expect(screen.getByText('Antes')).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Carregar mais' })).toBeInTheDocument()

  await user.selectOptions(screen.getByLabelText('Ação'), 'tournament.cancelled')
  await user.type(screen.getByLabelText('Quem (parte do email)'), 'ana')
  await user.click(screen.getByRole('button', { name: 'Pesquisar' }))
  await vi.waitFor(() => expect(api.of(`GET ${B}/audit?action=tournament.cancelled&actor=ana`)).toHaveLength(1))
  await vi.waitFor(() => expect(screen.queryByRole('button', { name: 'Carregar mais' })).not.toBeInTheDocument())
})

test('auditoria: o atalho dos torneios abre a página já filtrada pelo alvo', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournaments`]: () => ok({ items: [tournament()] }),
    [`GET ${B}/audit/actions`]: () => ok({ items: [] }),
    [`GET ${B}/audit?targetType=tournament&targetId=t1`]: () => ok({ items: [], nextBefore: null }),
  })
  const user = userEvent.setup()
  renderApp('/torneios')
  await user.click(await screen.findByRole('link', { name: 'Ver auditoria' }))
  expect(await screen.findByText('Nada encontrado com estes filtros.')).toBeInTheDocument()
  expect(api.of(`GET ${B}/audit?targetType=tournament&targetId=t1`)).toHaveLength(1)
})

test('auditoria: exportar descarrega o CSV com os filtros', async () => {
  const fetchMock = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/audit/actions`]: () => ok({ items: [] }),
    [`GET ${B}/audit`]: () => ok({ items: [], nextBefore: null }),
    [`GET ${B}/audit/export`]: () => new Response('id\n', { status: 200, headers: { 'Content-Type': 'text/csv' } }),
  })
  URL.createObjectURL = vi.fn(() => 'blob:x')
  URL.revokeObjectURL = vi.fn()
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined)
  const user = userEvent.setup()
  renderApp('/auditoria')
  await user.click(await screen.findByRole('button', { name: 'Exportar CSV' }))
  await vi.waitFor(() => expect(fetchMock.of(`GET ${B}/audit/export`)).toHaveLength(1))
  expect(URL.createObjectURL).toHaveBeenCalled()
})

const settingsCfg = (over = {}) => ({
  lockedFields: ['price', 'format'],
  correctionWindowManagerHours: 48,
  defaultCommissionPercent: 15,
  maxTournamentsPerClub: 3,
  allLockableFields: ['price', 'format', 'rules'],
  limits: { correctionWindowHours: { min: 1, max: 168 }, commissionPercent: { min: 10, max: 20 } },
  pendingRequestId: null,
  ...over,
})

test('definições: mostra os valores e só pede o que mudou', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/settings`]: () => ok(settingsCfg()),
    [`POST ${B}/requests`]: () => ok({}),
  })
  const user = userEvent.setup()
  renderApp('/definicoes')
  const hours = await screen.findByLabelText('Janela de correção do gestor (horas)')
  expect(hours).toHaveValue(48)
  expect(screen.getByLabelText('Comissão por defeito (%)')).toHaveValue(15)
  expect(screen.getByLabelText('Preço')).toBeChecked()
  expect(screen.getByLabelText('Regras escritas')).not.toBeChecked()
  expect(screen.getByRole('button', { name: 'Pedir alteração' })).toBeDisabled()

  await user.clear(screen.getByLabelText('Comissão por defeito (%)'))
  await user.type(screen.getByLabelText('Comissão por defeito (%)'), '12')
  await user.click(screen.getByLabelText('Regras escritas'))
  await user.type(screen.getByLabelText('Motivo'), 'Revisão anual')
  await user.click(screen.getByRole('button', { name: 'Pedir alteração' }))

  expect(await screen.findByText(/Pedido aberto\. Outro administrador/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/requests`)[0].body).toEqual({
    kind: 'settings_change',
    reason: 'Revisão anual',
    settings: { lockedFields: ['price', 'format', 'rules'], defaultCommissionPercent: 12 },
  })
})

test('definições: com um pedido por decidir o botão fica desativado', async () => {
  mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/settings`]: () => ok(settingsCfg({ pendingRequestId: 'r1' })),
  })
  renderApp('/definicoes')
  expect(await screen.findByText(/Já existe um pedido de definições por decidir/)).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Pedir alteração' })).toBeDisabled()
})

test('pedidos: um pedido de definições mostra as alterações pedidas', async () => {
  const r: StaffRequest = {
    id: 'r1', kind: 'settings_change', status: 'pending', requestedBy: 'outro', requestedByName: 'Outro Admin',
    targetStaffId: null, targetName: null, targetEmail: null, reason: 'Revisão', createdAt: '2026-11-23T10:00:00Z',
    expiresAt: '2026-11-24T10:00:00Z', decidedBy: null, decisionNote: null, executedAt: null, closedAt: null, failureCode: null,
    newEmail: null, targetClubId: null, targetTournamentId: null, registrationClosesAt: null,
    settings: { defaultCommissionPercent: 12, lockedFields: [] },
  }
  mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/requests?status=pending`]: () => ok({ items: [r] }),
  })
  renderApp('/pedidos')
  expect(await screen.findByText('Alterar as definições da plataforma')).toBeInTheDocument()
  expect(screen.getByText('12 %')).toBeInTheDocument()
  expect(screen.getByText('nenhum')).toBeInTheDocument()
})

// ---------- 13a-2: locais de jogo do gestor ----------

const managerSession = (clubStatus = 'active') => () =>
  ok({
    ...sessionOf('active'),
    account: { id: 'm1', email: 'gestor@clube.pt', displayName: 'Gestor', role: 'manager', club: { id: 'c1', name: 'Clube Teste', status: clubStatus } },
  })

const geoList = [
  { name: 'Porto', municipalities: ['Porto', 'Matosinhos'] },
  { name: 'Braga', municipalities: ['Braga'] },
]
const venue = (over = {}) => ({
  id: 'v1', clubId: 'c1', name: 'Pavilhão Norte', address: 'Rua do Desporto 12', district: 'Porto', municipality: 'Porto',
  latitude: null, longitude: null, archived: false, createdAt: '2026-11-24T10:00:00Z', ...over,
})

test('locais: o gestor vê o menu Locais, cria um local e o concelho depende do distrito', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/geo/districts`]: () => ok(geoList),
    [`GET ${B}/venues`]: () => ok({ items: [] }),
    [`POST ${B}/venues`]: () => new Response(JSON.stringify(venue()), { status: 201 }),
  })
  const user = userEvent.setup()
  renderApp('/locais')
  expect(await screen.findByText('Ainda não há locais.')).toBeInTheDocument()
  expect(screen.getByRole('link', { name: 'Locais' })).toBeInTheDocument()
  expect(screen.queryByRole('link', { name: 'Clubes' })).not.toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Novo local' }))
  expect(screen.getByLabelText('Concelho')).toBeDisabled()
  await user.type(screen.getByLabelText('Nome'), 'Pavilhão Norte')
  await user.type(screen.getByLabelText('Morada'), 'Rua do Desporto 12')
  await user.selectOptions(screen.getByLabelText('Distrito'), 'Porto')
  await user.selectOptions(screen.getByLabelText('Concelho'), 'Matosinhos')
  await user.click(screen.getByRole('button', { name: 'Guardar' }))

  await waitFor(() => expect(api.of(`POST ${B}/venues`)).toHaveLength(1))
  expect(api.of(`POST ${B}/venues`)[0].body).toEqual({
    name: 'Pavilhão Norte', address: 'Rua do Desporto 12', district: 'Porto', municipality: 'Matosinhos', latitude: null, longitude: null,
  })
})

test('locais: arquivar um local e mostrar os erros por campo', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/geo/districts`]: () => ok(geoList),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`POST ${B}/venues/v1/archive`]: () => ok(venue({ archived: true })),
    [`PUT ${B}/venues/v1`]: () => problem(400, 'validation_error', 'Dados inválidos', { name: ['O nome tem de ter entre 2 e 120 caracteres.'] }),
  })
  const user = userEvent.setup()
  renderApp('/locais')
  expect(await screen.findByText('Pavilhão Norte')).toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Editar' }))
  await user.clear(screen.getByLabelText('Nome'))
  await user.type(screen.getByLabelText('Nome'), 'x')
  await user.click(screen.getByRole('button', { name: 'Guardar' }))
  expect(await screen.findByText('O nome tem de ter entre 2 e 120 caracteres.')).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Cancelar' }))

  await user.click(screen.getByRole('button', { name: 'Arquivar' }))
  await waitFor(() => expect(api.of(`POST ${B}/venues/v1/archive`)).toHaveLength(1))
})

test('locais: um local em uso por um torneio publicado não se arquiva e o motivo aparece', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/geo/districts`]: () => ok(geoList),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`POST ${B}/venues/v1/archive`]: () => problem(409, 'venue_in_use', 'Este local está a ser usado pelo torneio «Taça de Inverno». Não se arquiva enquanto o torneio estiver publicado: se o local ficar indisponível, pede a suspensão temporária do torneio.'),
  })
  const user = userEvent.setup()
  renderApp('/locais')
  await user.click(await screen.findByRole('button', { name: 'Arquivar' }))
  expect(await screen.findByText(/usado pelo torneio «Taça de Inverno»/)).toBeInTheDocument()
})

test('locais: com o clube suspenso o ecrã é só de leitura', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession('suspended'),
    [`GET ${B}/geo/districts`]: () => ok(geoList),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
  })
  renderApp('/locais')
  expect(await screen.findByText(/O clube está suspenso: só podes consultar/)).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Novo local' })).toBeDisabled()
  expect(await screen.findByRole('button', { name: 'Editar' })).toBeDisabled()
  expect(screen.getByRole('button', { name: 'Arquivar' })).toBeDisabled()
})

test('locais: um admin que abre /locais volta ao início', async () => {
  mockApi({ [`GET ${B}/session`]: adminSession })
  renderApp('/locais')
  expect(await screen.findByText(/Olá, Ana/)).toBeInTheDocument()
})

// ---------- 13a-3: filtros e locais pelo admin ----------

test('filtros: estados em conjunto (OU), local e texto (E); «suspensos» apanha os suspensos de qualquer estado', () => {
  const open = tournament({ id: 'a', name: 'Taça Norte', status: 'registration_open', district: 'Porto', municipality: 'Matosinhos' })
  const ongoingSuspended = tournament({ id: 'b', name: 'Liga Centro', status: 'ongoing', suspended: true, district: 'Coimbra', municipality: 'Coimbra' })
  const finished = tournament({ id: 'c', name: 'Açores Cup', status: 'finished', district: null, municipality: null, organizerName: 'Clube Á' })
  const all = [open, ongoingSuspended, finished]
  const ids = (f: Partial<typeof NO_TOURNAMENT_FILTERS>) => all.filter((t) => matchesTournament(t, { ...NO_TOURNAMENT_FILTERS, ...f })).map((t) => t.id)

  expect(ids({})).toEqual(['a', 'b', 'c'])
  expect(ids({ states: ['registration_open', 'finished'] })).toEqual(['a', 'c'])
  expect(ids({ states: ['suspended'] })).toEqual(['b'])
  expect(ids({ states: ['ongoing'] })).toEqual(['b'])
  expect(ids({ district: 'Porto' })).toEqual(['a'])
  expect(ids({ district: 'Porto', municipality: 'Coimbra' })).toEqual([])
  expect(ids({ states: ['registration_open', 'ongoing'], district: 'Coimbra' })).toEqual(['b'])
  expect(ids({ text: 'acores' })).toEqual(['c'])
  expect(ids({ text: 'clube a' })).toEqual(['a', 'b', 'c']) // sem acentos nem maiúsculas: «Clube Á» também
})

test('filtros dos clubes: estado, gestor, local e texto', () => {
  const withManager = club({ id: '1', name: 'Alfa' })
  const invited = club({ id: '2', name: 'Beta', manager: null, invitation: { email: 'x@y.pt', expiresAt: '2030-01-01T00:00:00Z', expired: false, forTransfer: false } })
  const bare = club({ id: '3', name: 'Gama', manager: null, status: 'suspended', district: 'Porto', municipality: 'Porto' })
  const all = [withManager, invited, bare]
  const ids = (f: Partial<typeof NO_CLUB_FILTERS>) => all.filter((c) => matchesClub(c, { ...NO_CLUB_FILTERS, ...f })).map((c) => c.id)

  expect(ids({})).toEqual(['1', '2', '3'])
  expect(ids({ statuses: ['suspended'] })).toEqual(['3'])
  expect(ids({ managers: ['manager'] })).toEqual(['1'])
  expect(ids({ managers: ['invited', 'none'] })).toEqual(['2', '3'])
  expect(ids({ district: 'Porto', statuses: ['suspended'] })).toEqual(['3'])
  expect(ids({ text: 'bet' })).toEqual(['2'])
})

test('torneios: os filtros escondem os que não encaixam, mostram «X de Y» e limpam', async () => {
  mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/geo/districts`]: () => ok([{ name: 'Porto', municipalities: ['Porto', 'Matosinhos'] }, { name: 'Braga', municipalities: ['Braga'] }]),
    [`GET ${B}/tournaments`]: () =>
      ok({
        items: [
          tournament({ id: 'a', name: 'Taça Norte', status: 'registration_open', district: 'Porto', municipality: 'Matosinhos' }),
          tournament({ id: 'b', name: 'Liga Braga', status: 'ongoing', district: 'Braga', municipality: 'Braga' }),
          tournament({ id: 'c', name: 'Copa Antiga', status: 'finished' }),
        ],
      }),
  })
  const user = userEvent.setup()
  renderApp('/torneios')
  expect(await screen.findByText('Taça Norte')).toBeInTheDocument()
  expect(screen.getByText('3 de 3')).toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Inscrições abertas' }))
  await user.click(screen.getByRole('button', { name: 'A decorrer' }))
  expect(screen.getByText('2 de 3')).toBeInTheDocument()
  expect(screen.queryByText('Copa Antiga')).not.toBeInTheDocument()

  expect(await screen.findByLabelText('Distrito')).toBeInTheDocument()
  await user.selectOptions(screen.getByLabelText('Distrito'), 'Braga')
  expect(screen.getByText('1 de 3')).toBeInTheDocument()
  expect(screen.getByText('Liga Braga')).toBeInTheDocument()
  expect(screen.queryByText('Taça Norte')).not.toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Limpar filtros' }))
  expect(screen.getByText('3 de 3')).toBeInTheDocument()
  expect(screen.getByText('Copa Antiga')).toBeInTheDocument()
})

test('clubes: filtra por estado e mostra o atalho para os locais', async () => {
  mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/geo/districts`]: () => ok([]),
    [`GET ${B}/clubs`]: () => ok({ items: [club({ id: 'c1', name: 'Clube Ativo' }), club({ id: 'c2', name: 'Clube Parado', status: 'suspended' })] }),
  })
  const user = userEvent.setup()
  renderApp('/clubes')
  expect(await screen.findByText('Clube Ativo')).toBeInTheDocument()
  expect(screen.getAllByRole('link', { name: 'Locais' })[0]).toHaveAttribute('href', '/clubes/c1/locais')

  await user.click(screen.getByRole('button', { name: 'Suspensos' }))
  expect(screen.getByText('1 de 2')).toBeInTheDocument()
  expect(screen.queryByText('Clube Ativo')).not.toBeInTheDocument()
  expect(screen.getByText('Clube Parado')).toBeInTheDocument()
})

test('locais (admin): o motivo é obrigatório e vai no pedido de criação', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/geo/districts`]: () => ok(geoList),
    [`GET ${B}/clubs`]: () => ok({ items: [club({ id: 'c9', name: 'Clube Nove' })] }),
    [`GET ${B}/venues?clubId=c9`]: () => ok({ items: [] }),
    [`POST ${B}/clubs/c9/venues`]: () => new Response(JSON.stringify(venue({ clubId: 'c9' })), { status: 201 }),
  })
  const user = userEvent.setup()
  renderApp('/clubes/c9/locais')
  expect(await screen.findByText('Locais de jogo · Clube Nove')).toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Novo local' }))
  await user.type(screen.getByLabelText('Nome'), 'Campo Nove')
  await user.type(screen.getByLabelText('Morada'), 'Rua Nova 9')
  await user.selectOptions(screen.getByLabelText('Distrito'), 'Porto')
  await user.selectOptions(screen.getByLabelText('Concelho'), 'Porto')
  expect(screen.getByRole('button', { name: 'Guardar' })).toBeDisabled()

  await user.type(screen.getByLabelText(/Motivo/), 'Pedido por email do clube')
  await user.click(screen.getByRole('button', { name: 'Guardar' }))
  await waitFor(() => expect(api.of(`POST ${B}/clubs/c9/venues`)).toHaveLength(1))
  expect(api.of(`POST ${B}/clubs/c9/venues`)[0].body).toEqual({
    name: 'Campo Nove', address: 'Rua Nova 9', district: 'Porto', municipality: 'Porto', latitude: null, longitude: null,
    reason: 'Pedido por email do clube',
  })
})

// ---------- 13a-4: local arquivado pelo admin ----------

test('locais: arquivado pelo admin, o gestor vê o motivo e pede a recuperação em vez de recuperar', async () => {
  const archived = venue({ archived: true, archivedByAdmin: true, archiveReason: 'Morada falsa', restoreRequest: null })
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/geo/districts`]: () => ok(geoList),
    [`GET ${B}/venues`]: () => ok({ items: [archived] }),
    [`POST ${B}/venues/v1/restore-request`]: () => new Response(JSON.stringify({ id: 'r1' }), { status: 201 }),
  })
  const user = userEvent.setup()
  renderApp('/locais')
  expect(await screen.findByText('(arquivado pelo administrador)')).toBeInTheDocument()
  expect(screen.getByText(/Morada falsa/)).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Recuperar' })).not.toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Pedir recuperação' }))
  const form = screen.getByRole('form', { name: 'Pedir recuperação' })
  await user.type(within(form).getByLabelText('Porque queres recuperar este local?'), 'A morada está correta')
  await user.click(within(form).getByRole('button', { name: 'Enviar pedido' }))
  await waitFor(() => expect(api.of(`POST ${B}/venues/v1/restore-request`)).toHaveLength(1))
  expect(api.of(`POST ${B}/venues/v1/restore-request`)[0].body).toEqual({ reason: 'A morada está correta' })
  expect(await screen.findByText(/Pedido enviado/)).toBeInTheDocument()
})

test('locais: com um pedido pendente o botão fica desativado; rejeitado mostra a nota', async () => {
  const req = { id: 'r1', status: 'pending', reason: 'x', createdAt: '2026-11-24T10:00:00Z', expiresAt: '2026-11-25T10:00:00Z', decisionNote: null }
  let current = venue({ archived: true, archivedByAdmin: true, archiveReason: 'Morada falsa', restoreRequest: req })
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/geo/districts`]: () => ok(geoList),
    [`GET ${B}/venues`]: () => ok({ items: [current] }),
  })
  const { unmount } = renderApp('/locais')
  expect(await screen.findByText(/à espera de um administrador/)).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Pedir recuperação' })).toBeDisabled()
  unmount()

  current = venue({ archived: true, archivedByAdmin: true, archiveReason: 'Morada falsa', restoreRequest: { ...req, status: 'rejected', decisionNote: 'Falta comprovativo' } })
  renderApp('/locais')
  expect(await screen.findByText(/Falta comprovativo/)).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Pedir recuperação' })).toBeEnabled()
})

test('pedidos: o admin vê o pedido de recuperação de um local e aprova sem confirmar a identidade', async () => {
  const r: StaffRequest = {
    id: 'r5', kind: 'venue_restore', status: 'pending', requestedBy: 'gestor', requestedByName: 'Gestor Norte',
    targetStaffId: null, targetName: 'Pavilhão Norte', targetEmail: null, reason: 'A morada está correta',
    createdAt: '2026-11-24T10:00:00Z', expiresAt: '2026-11-25T10:00:00Z', decidedBy: null, decisionNote: null,
    executedAt: null, closedAt: null, failureCode: null, newEmail: null, targetClubId: null, targetTournamentId: null,
    registrationClosesAt: null, targetVenueId: 'v1',
  }
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/requests?status=pending`]: () => ok({ items: [r] }),
    [`POST ${B}/requests/r5/approve`]: () => ok({ ...r, status: 'executed' }),
  })
  const user = userEvent.setup()
  renderApp('/pedidos')
  expect(await screen.findByText('Recuperar um local arquivado')).toBeInTheDocument()
  expect(screen.getByText(/Local:/)).toHaveTextContent('Pavilhão Norte')
  await user.click(screen.getByRole('button', { name: 'Aprovar' }))
  await waitFor(() => expect(api.of(`POST ${B}/requests/r5/approve`)).toHaveLength(1))
})

// ---------- 13b: rascunhos de torneio ----------

const draft = (over = {}) => ({
  id: 'd1', clubId: 'c1', clubName: 'Clube Teste', name: 'Taça de Inverno', description: null, sport: 'football7', format: 'groups_knockout',
  hasThirdPlace: false, tiebreakers: ['points'], gender: 'mixed', minAge: 16, maxAge: null, minTeams: 4, maxTeams: 8, minPlayersPerTeam: 7,
  maxPlayersPerTeam: 12, entryFeeCents: 6000, startsOn: '2027-02-06', endsOn: '2027-02-07', registrationOpensAt: null,
  registrationClosesAt: '2027-01-30T22:00:00Z', venueId: 'v1', venueName: 'Pavilhão Norte', locationName: 'Pavilhão Norte',
  locationAddress: 'Rua do Desporto 12', district: 'Porto', municipality: 'Porto', rules: ['Chegar cedo.'], commissionPercent: 15, hasCover: false, coverKey: null, publishPending: false, needsApproval: false,
  status: 'draft', ...over,
})

test('rascunhos: o gestor cria um rascunho com regras numeradas e o local escolhido', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`POST ${B}/tournament-drafts`]: () => new Response(JSON.stringify(draft()), { status: 201 }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  const novo = await screen.findByRole('button', { name: 'Novo rascunho' })
  await waitFor(() => expect(novo).toBeEnabled())
  await user.click(novo)

  const form = screen.getByRole('form', { name: 'Rascunho' })
  await user.type(within(form).getByLabelText('Nome'), 'Taça de Inverno')
  fireEvent.change(within(form).getByLabelText('Início do torneio'), { target: { value: '2027-02-06' } })
  fireEvent.change(within(form).getByLabelText('Fim do torneio'), { target: { value: '2027-02-07' } })
  fireEvent.change(within(form).getByLabelText('Fecho das inscrições'), { target: { value: '2027-01-30T22:00' } })
  await user.selectOptions(within(form).getByLabelText('Local'), 'v1')
  await user.clear(within(form).getByLabelText('Preço por equipa (€)'))
  await user.type(within(form).getByLabelText('Preço por equipa (€)'), '60,50')

  await user.click(within(form).getByRole('button', { name: 'Adicionar regra' }))
  await user.click(within(form).getByRole('button', { name: 'Adicionar regra' }))
  await user.type(within(form).getByLabelText('Regra 1'), 'Chegar cedo.')
  await user.type(within(form).getByLabelText('Regra 2'), 'Caneleiras.')
  await user.click(within(form).getByRole('button', { name: 'Subir regra 2' }))
  await user.click(within(form).getByRole('button', { name: 'Guardar rascunho' }))

  await waitFor(() => expect(api.of(`POST ${B}/tournament-drafts`)).toHaveLength(1))
  const body = api.of(`POST ${B}/tournament-drafts`)[0].body as Record<string, unknown>
  expect(body).toMatchObject({
    name: 'Taça de Inverno', venueId: 'v1', entryFeeCents: 6050, startsOn: '2027-02-06', sport: 'football7',
    rules: ['Caneleiras.', 'Chegar cedo.'],
  })
  expect(typeof body.registrationClosesAt).toBe('string')
})

test('rascunhos: erros por campo do servidor aparecem junto ao campo; apagar pede confirmação', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [draft()] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`PUT ${B}/tournament-drafts/d1`]: () => problem(400, 'validation_failed', 'Dados inválidos.', { endsOn: ['Indica a data de fim (não anterior ao início).'] }),
    [`DELETE ${B}/tournament-drafts/d1`]: () => new Response(null, { status: 204 }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await user.click(await screen.findByRole('button', { name: 'Editar' }))
  await user.click(screen.getByRole('button', { name: 'Guardar rascunho' }))
  expect(await screen.findByText('Indica a data de fim (não anterior ao início).')).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Cancelar' }))

  await user.click(screen.getByRole('button', { name: 'Apagar' }))
  expect(api.of(`DELETE ${B}/tournament-drafts/d1`)).toHaveLength(0)
  await user.click(screen.getByRole('button', { name: 'Confirmar' }))
  await waitFor(() => expect(api.of(`DELETE ${B}/tournament-drafts/d1`)).toHaveLength(1))
})

test('rascunhos: o admin só consulta (sem criar, editar nem apagar) e vê o clube', async () => {
  mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [draft()] }),
  })
  renderApp('/rascunhos')
  expect(await screen.findByText('Taça de Inverno')).toBeInTheDocument()
  expect(screen.getByText(/Clube: Clube Teste/)).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Novo rascunho' })).not.toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Editar' })).not.toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Apagar' })).not.toBeInTheDocument()
})

test('rascunhos: na liga não há 3.º lugar; os desempates são uma lista ordenada e selecionada', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [draft({ hasThirdPlace: true, tiebreakers: ['points', 'goal_difference'] })] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`PUT ${B}/tournament-drafts/d1`]: () => ok(draft()),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await user.click(await screen.findByRole('button', { name: 'Editar' }))
  const form = screen.getByRole('form', { name: 'Rascunho' })

  // Formato Liga: o jogo do 3.º lugar desaparece (desativado e desmarcado).
  const third = within(form).getByLabelText(/Jogo do 3.º e 4.º lugar/)
  expect(third).toBeChecked()
  await user.selectOptions(within(form).getByLabelText('Formato'), 'league')
  expect(within(form).getByLabelText(/Jogo do 3.º e 4.º lugar/)).toBeDisabled()
  expect(within(form).getByLabelText(/Jogo do 3.º e 4.º lugar/)).not.toBeChecked()
  expect(within(form).getByRole('option', { name: 'Liga + eliminatórias' })).toBeInTheDocument()
  expect(within(form).queryByRole('option', { name: 'Eliminatória dupla' })).not.toBeInTheDocument()

  // Desempates: adicionar, subir e remover; o que vai ao servidor segue a ordem mostrada.
  await user.click(within(form).getByRole('button', { name: 'Adicionar critério Vitórias' }))
  await user.click(within(form).getByRole('button', { name: 'Subir critério Vitórias' }))
  await user.click(within(form).getByRole('button', { name: 'Subir critério Vitórias' }))
  await user.click(within(form).getByRole('button', { name: 'Remover critério Diferença de golos' }))
  expect(within(form).getByRole('button', { name: 'Adicionar critério Diferença de golos' })).toBeInTheDocument()
  expect(within(form).getByLabelText('Mínimo de jogadores por equipa')).toBeInTheDocument()
  expect(within(form).getByLabelText('Máximo de jogadores por equipa')).toBeInTheDocument()
  await user.click(within(form).getByRole('button', { name: 'Guardar rascunho' }))
  await waitFor(() => expect(api.of(`PUT ${B}/tournament-drafts/d1`)).toHaveLength(1))
  expect(api.of(`PUT ${B}/tournament-drafts/d1`)[0].body).toMatchObject({ format: 'league', hasThirdPlace: false, tiebreakers: ['wins', 'points'] })
})

test('rascunhos: a ordem dos critérios vem fixa e só se altera depois de carregar em «Personalizar»', async () => {
  const fixed = ['points', 'goal_difference', 'goals_for', 'away_goals_for', 'wins', 'away_wins', 'opponents', 'fair_play']
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [draft({ tiebreakers: fixed })] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`PUT ${B}/tournament-drafts/d1`]: () => ok(draft()),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await user.click(await screen.findByRole('button', { name: 'Editar' }))
  const form = screen.getByRole('form', { name: 'Rascunho' })

  expect(within(form).getByRole('list', { name: 'Ordem fixa dos critérios' })).toBeInTheDocument()
  expect(within(form).getByText('Desempenho dos adversários enfrentados')).toBeInTheDocument()
  expect(within(form).queryByRole('button', { name: 'Descer critério Diferença de golos' })).not.toBeInTheDocument()

  await user.click(within(form).getByRole('button', { name: 'Personalizar a ordem dos critérios' }))
  await user.click(within(form).getByRole('button', { name: 'Descer critério Diferença de golos' }))
  await user.click(within(form).getByRole('button', { name: 'Remover critério Fair play' }))
  expect(within(form).getByRole('button', { name: 'Adicionar critério Fair play' })).toBeInTheDocument()

  await user.click(within(form).getByRole('button', { name: 'Repor a ordem fixa' }))
  expect(within(form).getByRole('list', { name: 'Ordem fixa dos critérios' })).toBeInTheDocument()
  await user.click(within(form).getByRole('button', { name: 'Guardar rascunho' }))
  await waitFor(() => expect(api.of(`PUT ${B}/tournament-drafts/d1`)).toHaveLength(1))
  expect(api.of(`PUT ${B}/tournament-drafts/d1`)[0].body).toMatchObject({ tiebreakers: fixed })
})

test('rascunhos: o limite de torneios do clube aparece como erro claro', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`POST ${B}/tournament-drafts`]: () => problem(409, 'tournament_limit_reached', 'O clube já tem 3 torneios em simultâneo (limite: 3).'),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  const novo = await screen.findByRole('button', { name: 'Novo rascunho' })
  await waitFor(() => expect(novo).toBeEnabled())
  await user.click(novo)
  await user.click(screen.getByRole('button', { name: 'Guardar rascunho' }))
  expect(await screen.findByText(/limite: 3/)).toBeInTheDocument()
})

test('rascunhos: o mínimo de jogadores acompanha a modalidade (futebol 11 não aceita equipas de 7)', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [draft()] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await user.click(await screen.findByRole('button', { name: 'Editar' }))
  const form = screen.getByRole('form', { name: 'Rascunho' })
  const min = within(form).getByLabelText('Mínimo de jogadores por equipa')
  expect(min).toHaveValue('7')
  expect(within(form).getByText('Mínimo em Futebol 7: 7')).toBeInTheDocument()
  await user.selectOptions(within(form).getByLabelText('Modalidade'), 'football11')
  expect(min).toHaveValue('11')
  expect(within(form).getByText('Mínimo em Futebol 11: 11')).toBeInTheDocument()
  // Futsal pede só 5, mas não baixa o que o gestor já tinha escolhido.
  await user.selectOptions(within(form).getByLabelText('Modalidade'), 'futsal')
  expect(min).toHaveValue('11')
  expect(within(form).getByText('Mínimo em Futsal: 5')).toBeInTheDocument()
})

test('estado do torneio: «Inscrições em breve» só até as inscrições abrirem', () => {
  const now = new Date('2026-12-01T12:00:00Z').getTime()
  expect(tournamentStatusLabel({ status: 'registration_open', registrationOpensAt: '2026-12-05T09:00:00Z' }, now)).toBe('Inscrições em breve')
  expect(tournamentStatusLabel({ status: 'registration_open', registrationOpensAt: '2026-11-30T09:00:00Z' }, now)).toBe('Inscrições abertas')
  expect(tournamentStatusLabel({ status: 'registration_open', registrationOpensAt: null }, now)).toBe('Inscrições abertas')
  expect(tournamentStatusLabel({ status: 'registration_open', suspended: true, registrationOpensAt: '2026-12-05T09:00:00Z' }, now)).toBe('Suspenso')
  expect(tournamentStatusLabel({ status: 'ongoing' }, now)).toBe('A decorrer')
})

test('clubes: «Ver auditoria» abre a auditoria filtrada pelo clube', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/clubs`]: () => ok({ items: [club()] }),
    [`GET ${B}/audit/actions`]: () => ok({ items: [] }),
    [`GET ${B}/audit?clubId=c1`]: () => ok({ items: [], nextBefore: null }),
  })
  const user = userEvent.setup()
  renderApp('/clubes')
  await user.click(await screen.findByRole('link', { name: 'Ver auditoria' }))
  expect(await screen.findByText('Nada encontrado com estes filtros.')).toBeInTheDocument()
  expect(api.of(`GET ${B}/audit?clubId=c1`)).toHaveLength(1)
  expect(screen.getByRole('button', { name: 'Ver todos os clubes' })).toBeInTheDocument()
})

test('novo clube: distrito, concelho e freguesia saem de listas (a freguesia é texto se o concelho ainda não tem lista)', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/clubs`]: () => ok({ items: [] }),
    [`GET ${B}/geo/districts`]: () => ok([{ name: 'Braga', municipalities: ['Braga', 'Guimarães'] }, { name: 'Porto', municipalities: ['Porto'] }]),
    [`GET ${B}/geo/parishes?district=Braga&municipality=Guimar%C3%A3es`]: () => ok({ items: ['Azurém', 'Creixomil'] }),
    [`GET ${B}/geo/parishes?district=Braga&municipality=Braga`]: () => ok({ items: [] }),
    [`POST ${B}/clubs`]: () => ok({ club: club({ name: 'Outro Clube' }), emailSent: true }),
  })
  const user = userEvent.setup()
  renderApp('/clubes')
  await user.click(await screen.findByRole('button', { name: 'Novo clube' }))
  expect(screen.getByLabelText('Concelho')).toBeDisabled()
  await user.selectOptions(await screen.findByLabelText('Distrito'), 'Braga')
  await user.selectOptions(screen.getByLabelText('Concelho'), 'Braga')
  expect(await screen.findByRole('textbox', { name: 'Freguesia' })).toBeInTheDocument()
  await user.selectOptions(screen.getByLabelText('Concelho'), 'Guimarães')
  await user.selectOptions(await screen.findByRole('combobox', { name: 'Freguesia' }), 'Azurém')
  await user.type(screen.getByLabelText('Nome do clube'), 'Outro Clube')
  await user.type(screen.getByLabelText('Email de contacto do clube'), 'c@clube.pt')
  await user.type(screen.getByLabelText('Email do gestor a convidar'), 'novo@teste.pt')
  await user.click(screen.getByRole('button', { name: 'Criar clube e convidar gestor' }))
  expect(await screen.findByText(/Clube «Outro Clube» criado/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/clubs`)[0].body).toMatchObject({ district: 'Braga', municipality: 'Guimarães', parish: 'Azurém' })
})

test('rascunhos: o gestor envia e remove a imagem de capa (recusa tipos e tamanhos errados antes de enviar)', async () => {
  let current = draft()
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [current] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`PUT ${B}/tournament-drafts/d1/cover`]: () => {
      current = draft({ hasCover: true, coverKey: 'k1' })
      return ok(current)
    },
    [`DELETE ${B}/tournament-drafts/d1/cover`]: () => {
      current = draft()
      return ok(current)
    },
  })
  const user = userEvent.setup({ applyAccept: false })
  renderApp('/rascunhos')
  const input = (await screen.findByLabelText('Imagem de capa (opcional)')) as HTMLInputElement

  await user.upload(input, new File(['x'], 'doc.pdf', { type: 'application/pdf' }))
  expect(await screen.findByText('Escolhe uma imagem JPG, PNG ou WebP.')).toBeInTheDocument()
  expect(api.of(`PUT ${B}/tournament-drafts/d1/cover`)).toHaveLength(0)

  await user.upload(input, new File(['x'], 'capa.png', { type: 'image/png' }))
  const img = await screen.findByAltText('Capa de Taça de Inverno')
  expect(img).toHaveAttribute('src', expect.stringContaining('/tournament-drafts/d1/cover?size=thumb&v=k1'))
  expect(api.of(`PUT ${B}/tournament-drafts/d1/cover`)).toHaveLength(1)

  await user.click(screen.getByRole('button', { name: 'Remover imagem' }))
  await vi.waitFor(() => expect(screen.queryByAltText('Capa de Taça de Inverno')).not.toBeInTheDocument())
  expect(api.of(`DELETE ${B}/tournament-drafts/d1/cover`)).toHaveLength(1)
})

function published(over: Record<string, unknown> = {}) {
  return {
    id: 'p1', clubId: 'c1', clubName: 'Clube Norte', name: 'Taça Publicada', sport: 'football7', format: 'league', status: 'registration_open',
    suspended: false, startsOn: '2027-01-10', endsOn: '2027-01-20', registrationOpensAt: '2026-12-01T10:00:00Z',
    registrationClosesAt: '2027-01-05T10:00:00Z', minTeams: 4, maxTeams: 8, entryFeeCents: 3000, hasCover: false, coverKey: null,
    hasPayments: false, teamsTotal: 3, teamsConfirmed: 2, freeSlots: 6, ...over,
  }
}

test('rascunhos: publicar um torneio de um clube que já publicou é direto', async () => {
  let items = [draft()]
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [] }),
    [`POST ${B}/tournament-drafts/d1/publish`]: () => {
      items = []
      return ok({ published: true, requested: false })
    },
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await user.click(await screen.findByRole('button', { name: 'Publicar' }))
  expect(await screen.findByText(/Torneio publicado/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/tournament-drafts/d1/publish`)).toHaveLength(1)
})

test('rascunhos: o primeiro torneio do clube vai para aprovação e fica «pendente»', async () => {
  let current = draft({ needsApproval: true })
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [current] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [] }),
    [`POST ${B}/tournament-drafts/d1/publish`]: () => {
      current = draft({ needsApproval: true, publishPending: true })
      return ok({ published: false, requested: true })
    },
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  expect(await screen.findByText(/precisa da aprovação de um administrador/)).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Publicar' }))
  expect(await screen.findByText(/Pedido enviado/)).toBeInTheDocument()
  expect(await screen.findByText(/Pedido de publicação pendente/)).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Publicar' })).toBeDisabled()
})

test('torneios publicados: mostra vagas livres e a lista de equipas inscritas', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [published({ hasPayments: true })] }),
    [`GET ${B}/club-tournaments/p1/teams`]: () =>
      ok({
        tournament: published(),
        teams: [
          { id: 't1', name: 'Os Vencedores', colorHex: '#ff0000', isDemo: false, leaderName: 'Ana Costa', players: 7, paid: 7, state: 'confirmed' },
          { id: 't2', name: 'Os Novos', colorHex: '#00ff00', isDemo: false, leaderName: 'Rui Dias', players: 4, paid: 0, state: 'forming' },
        ],
      }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  expect(await screen.findByText('Taça Publicada')).toBeInTheDocument()
  expect(screen.getByText(/vagas livres/)).toBeInTheDocument()
  expect(screen.getByText(/Já há pagamentos/)).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Ver equipas' }))
  expect(await screen.findByText('Os Vencedores')).toBeInTheDocument()
  expect(screen.getByText('Ana Costa')).toBeInTheDocument()
  expect(screen.getByText('Em formação')).toBeInTheDocument()
  expect(screen.getByText('Confirmada')).toBeInTheDocument()
})

test('torneios publicados: o gestor vê a pré-visualização, guarda e remove a capa; não há botão se terminou ou está suspenso', async () => {
  let current = published()
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [current, published({ id: 'p2', name: 'Taça Velha', status: 'finished' }), published({ id: 'p3', name: 'Taça Parada', suspended: true })] }),
    [`PUT ${B}/club-tournaments/p1/cover`]: () => {
      current = published({ hasCover: true, coverKey: 'k9' })
      return ok({ hasCover: true, coverKey: 'k9' })
    },
    [`DELETE ${B}/club-tournaments/p1/cover`]: () => {
      current = published()
      return ok({ hasCover: false, coverKey: null })
    },
  })
  const user = userEvent.setup({ applyAccept: false })
  renderApp('/rascunhos')
  await screen.findByText('Taça Publicada')
  expect(screen.queryByRole('button', { name: 'Capa de Taça Velha' })).not.toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Capa de Taça Parada' })).not.toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Capa de Taça Publicada' }))
  const box = within(await screen.findByRole('group', { name: 'Capa de Taça Publicada' }))
  await user.upload(box.getByLabelText('Escolher imagem de capa'), new File(['x'], 'doc.pdf', { type: 'application/pdf' }))
  expect(await box.findByText('Escolhe uma imagem JPG, PNG ou WebP.')).toBeInTheDocument()
  expect(api.of(`PUT ${B}/club-tournaments/p1/cover`)).toHaveLength(0)

  await user.upload(box.getByLabelText('Escolher imagem de capa'), new File(['x'], 'capa.png', { type: 'image/png' }))
  await user.click(await box.findByRole('button', { name: 'Guardar capa' }))
  expect(await screen.findByText(/Capa de «Taça Publicada» atualizada/)).toBeInTheDocument()
  expect(api.of(`PUT ${B}/club-tournaments/p1/cover`)).toHaveLength(1)

  const after = within(await screen.findByRole('group', { name: 'Capa de Taça Publicada' }))
  expect(await after.findByAltText('Capa atual de Taça Publicada')).toHaveAttribute('src', expect.stringContaining('/club-tournaments/p1/cover?size=thumb&v=k9'))
  await user.click(after.getByRole('button', { name: 'Remover capa' }))
  expect(await screen.findByText(/Capa de «Taça Publicada» removida/)).toBeInTheDocument()
  expect(api.of(`DELETE ${B}/club-tournaments/p1/cover`)).toHaveLength(1)
})

test('torneios publicados: «Jogos» aparece com inscrições fechadas e a decorrer, mas não com inscrições abertas', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({
      items: [
        published({ id: 'p1', name: 'Taça Aberta', status: 'registration_open' }),
        published({ id: 'p2', name: 'Taça Fechada', status: 'registration_closed' }),
        published({ id: 'p3', name: 'Taça A Decorrer', status: 'ongoing' }),
      ],
    }),
  })
  renderApp('/rascunhos')
  expect(await screen.findByText('Taça A Decorrer')).toBeInTheDocument()
  expect(screen.getByRole('link', { name: 'Jogos de Taça Fechada' })).toBeInTheDocument()
  expect(screen.getByRole('link', { name: 'Jogos de Taça A Decorrer' })).toBeInTheDocument()
  expect(screen.queryByRole('link', { name: 'Jogos de Taça Aberta' })).not.toBeInTheDocument()
})

// ---------- 13c-2: editar um torneio publicado ----------

const publishedDetail = (over: Record<string, unknown> = {}, tournament: Record<string, unknown> = {}) => ({
  tournament: draft({ id: 'p1', name: 'Taça Publicada', status: 'registration_open', registrationOpensAt: '2099-12-01T10:00:00Z', ...tournament }),
  hasPayments: false,
  lockedFields: [],
  canEdit: true,
  ...over,
})

test('torneio publicado: o gestor edita o preço, o painel avisa que os jogadores foram notificados', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [published()] }),
    [`GET ${B}/club-tournaments/p1`]: () => ok(publishedDetail()),
    [`PUT ${B}/club-tournaments/p1`]: () => ok({ tournament: publishedDetail().tournament, changed: ['entryFeeCents'], notified: true }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await user.click(await screen.findByRole('button', { name: 'Editar Taça Publicada' }))
  expect(await screen.findByText('Editar torneio publicado: Taça Publicada')).toBeInTheDocument()
  expect(screen.getByText(/Ainda não há pagamentos: podes editar tudo/)).toBeInTheDocument()
  expect(screen.getByLabelText('Início do torneio')).toBeEnabled()
  expect(screen.getByLabelText('Fim do torneio')).toBeEnabled()
  const price = screen.getByLabelText('Preço por equipa (€)')
  expect(price).toBeEnabled()
  await user.clear(price)
  await user.type(price, '75')
  await user.click(screen.getByRole('button', { name: 'Guardar alterações' }))
  expect(await screen.findByText(/os jogadores com equipa foram avisados/i)).toBeInTheDocument()
  const sent = api.of(`PUT ${B}/club-tournaments/p1`)
  expect(sent).toHaveLength(1)
  expect((sent[0].body as { entryFeeCents: number }).entryFeeCents).toBe(7500)
})

test('torneio publicado: marca outros locais do clube e envia extraVenueIds (o principal não aparece na lista)', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue(), venue({ id: 'v2', name: 'Campo B' }), venue({ id: 'v3', name: 'Campo C' })] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [published()] }),
    [`GET ${B}/club-tournaments/p1`]: () => ok(publishedDetail()),
    [`PUT ${B}/club-tournaments/p1`]: () => ok({ tournament: publishedDetail().tournament, changed: ['extraVenueIds'], notified: true }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await user.click(await screen.findByRole('button', { name: 'Editar Taça Publicada' }))
  expect(await screen.findByText('Outros locais (opcional)')).toBeInTheDocument()
  expect(screen.queryByRole('checkbox', { name: /Pavilhão Norte/ })).toBeNull()
  await user.click(screen.getByRole('checkbox', { name: /Campo C/ }))
  await user.click(screen.getByRole('checkbox', { name: /Campo B/ }))
  await user.click(screen.getByRole('button', { name: 'Guardar alterações' }))
  await screen.findByText(/os jogadores com equipa foram avisados/i)
  expect((api.of(`PUT ${B}/club-tournaments/p1`)[0].body as { extraVenueIds: string[] }).extraVenueIds).toEqual(['v3', 'v2'])
})

test('torneio publicado: depois do 1.º pagamento os campos bloqueados ficam desativados e o resto edita-se', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [published({ hasPayments: true })] }),
    [`GET ${B}/club-tournaments/p1`]: () =>
      ok(publishedDetail({ hasPayments: true, lockedFields: ['entryFeeCents', 'venueId', 'rules', 'sport'] })),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await user.click(await screen.findByRole('button', { name: 'Editar Taça Publicada' }))
  expect(await screen.findByText(/Já há pagamentos: os campos desativados estão bloqueados/)).toBeInTheDocument()
  expect(screen.getByLabelText('Preço por equipa (€)')).toBeDisabled()
  expect(screen.getByLabelText('Modalidade')).toBeDisabled()
  expect(screen.getByLabelText('Local')).toBeDisabled()
  expect(screen.getByLabelText('Regra 1')).toBeDisabled()
  expect(screen.getByLabelText('Nome')).toBeEnabled()
  expect(screen.getByLabelText('Início do torneio')).toBeDisabled()
  expect(screen.getByLabelText('Fim do torneio')).toBeDisabled()
  expect(screen.getByLabelText('Fecho das inscrições')).toBeEnabled()
})

test('torneio publicado: com as inscrições já abertas a abertura não se altera; erros 409 mostram-se por campo', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [published()] }),
    [`GET ${B}/club-tournaments/p1`]: () => ok(publishedDetail({}, { registrationOpensAt: '2020-01-01T10:00:00Z' })),
    [`PUT ${B}/club-tournaments/p1`]: () =>
      problem(409, 'tournament_has_teams', 'Já há equipas inscritas e esta alteração deixava-as incoerentes com o torneio.', {
        gender: ['Já há equipas inscritas: esta característica já não se altera.'],
      }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await user.click(await screen.findByRole('button', { name: 'Editar Taça Publicada' }))
  expect(await screen.findByLabelText('Abertura das inscrições (opcional)')).toBeDisabled()
  expect(screen.getByText(/As inscrições já abriram/)).toBeInTheDocument()
  await user.selectOptions(screen.getByLabelText('Género'), 'female')
  await user.click(screen.getByRole('button', { name: 'Guardar alterações' }))
  expect(await screen.findByText('Já há equipas inscritas: esta característica já não se altera.')).toBeInTheDocument()
  expect(screen.getByText(/deixava-as incoerentes/)).toBeInTheDocument()
})

test('torneio publicado: sem botão «Editar» quando está suspenso, a decorrer ou para o admin', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () =>
      ok({ items: [published({ id: 'a', name: 'Suspenso A', suspended: true }), published({ id: 'b', name: 'A Decorrer B', status: 'ongoing' })] }),
  })
  renderApp('/rascunhos')
  expect(await screen.findByText('Suspenso A')).toBeInTheDocument()
  expect(screen.getByText('A Decorrer B')).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: /^Editar / })).not.toBeInTheDocument()
})

test('gestor: pede a suspensão temporária de um torneio publicado (pedido decidido por um admin)', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [published({ id: 'p1', name: 'Taça Publicada', hasPayments: true }), published({ id: 's1', name: 'Já Suspenso', suspended: true, hasPayments: true }), published({ id: 'n1', name: 'Sem Pagamentos' })] }),
    [`POST ${B}/requests`]: () => ok({ id: 'r1' }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  expect(await screen.findByText('Já Suspenso')).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Pedir suspensão de Já Suspenso' })).not.toBeInTheDocument()
  // Sem pagamentos só se cancela: não há pedido de suspensão.
  expect(screen.queryByRole('button', { name: 'Pedir suspensão de Sem Pagamentos' })).not.toBeInTheDocument()
  await user.click(await screen.findByRole('button', { name: 'Pedir suspensão de Taça Publicada' }))
  await user.type(screen.getByLabelText('Motivo'), 'Pavilhão indisponível')
  await user.click(screen.getByRole('button', { name: 'Pedir' }))
  expect(await screen.findByText(/Um administrador vai decidi-lo/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/requests`)[0].body).toEqual({ kind: 'tournament_suspend_request', targetId: 'p1', reason: 'Pavilhão indisponível' })
})

test('rascunhos: mínimo de equipas obrigatório e máximo opcional (vazio = sem limite)', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`POST ${B}/tournament-drafts`]: () => new Response(JSON.stringify(draft()), { status: 201 }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  const novo = await screen.findByRole('button', { name: 'Novo rascunho' })
  await waitFor(() => expect(novo).toBeEnabled())
  await user.click(novo)
  const form = screen.getByRole('form', { name: 'Rascunho' })
  expect(within(form).getByLabelText('Mínimo de equipas')).toHaveValue('4')
  expect(within(form).getByText('Vazio = sem limite.')).toBeInTheDocument()
  await user.type(within(form).getByLabelText('Nome'), 'Sem limite')
  await user.clear(within(form).getByLabelText('Mínimo de equipas'))
  await user.type(within(form).getByLabelText('Mínimo de equipas'), '6')
  await user.clear(within(form).getByLabelText('Máximo de equipas (opcional)'))
  await user.selectOptions(within(form).getByLabelText('Local'), 'v1')
  fireEvent.change(within(form).getByLabelText('Início do torneio'), { target: { value: '2027-02-06' } })
  fireEvent.change(within(form).getByLabelText('Fim do torneio'), { target: { value: '2027-02-07' } })
  fireEvent.change(within(form).getByLabelText('Fecho das inscrições'), { target: { value: '2027-01-30T22:00' } })
  await user.click(within(form).getByRole('button', { name: 'Guardar rascunho' }))
  await waitFor(() => expect(api.of(`POST ${B}/tournament-drafts`)).toHaveLength(1))
  expect(api.of(`POST ${B}/tournament-drafts`)[0].body).toMatchObject({ minTeams: 6, maxTeams: null })
})

test('gestor: cancela um torneio sem pagamentos (motivo + confirmação); com pagamentos o botão não existe', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () =>
      ok({ items: [published({ id: 'p1', name: 'Taça Sem Pagamentos' }), published({ id: 'p2', name: 'Taça Com Pagamentos', hasPayments: true })] }),
    [`POST ${B}/club-tournaments/p1/cancel`]: () => ok({ cancelled: true }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  expect(await screen.findByText('Taça Com Pagamentos')).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Cancelar Taça Com Pagamentos' })).not.toBeInTheDocument()
  await user.click(await screen.findByRole('button', { name: 'Cancelar Taça Sem Pagamentos' }))
  expect(screen.getByText(/Cancelar é como apagar o torneio/)).toBeInTheDocument()
  const confirm = screen.getByRole('button', { name: 'Confirmar cancelamento' })
  expect(confirm).toBeDisabled()
  await user.type(screen.getByLabelText('Motivo do cancelamento'), 'Pavilhão indisponível')
  await user.click(confirm)
  expect(await screen.findByText(/cancelado\. Quem tinha equipa foi avisado/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/club-tournaments/p1/cancel`)[0].body).toEqual({ reason: 'Pavilhão indisponível' })
})

test('gestor: filtra os torneios publicados por estado, datas de realização e nome; cancelados e terminados esmaecem', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({
      items: [
        published({ id: 'a', name: 'Aberto de Janeiro', startsOn: '2027-01-10', endsOn: '2027-01-20' }),
        published({ id: 'b', name: 'Antigo Terminado', status: 'finished', startsOn: '2026-05-01', endsOn: '2026-05-10' }),
        published({ id: 'c', name: 'Torneio Anulado', status: 'cancelled', startsOn: '2027-03-01', endsOn: '2027-03-05' }),
      ],
    }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await screen.findByText('Aberto de Janeiro')
  const card = (name: string) => screen.getByRole('heading', { name: new RegExp(name) }).closest('div[class*="rounded"]') as HTMLElement
  expect(card('Aberto de Janeiro').className).not.toContain('opacity-60')
  expect(card('Antigo Terminado').className).toContain('opacity-60')
  expect(card('Torneio Anulado').className).toContain('opacity-60')
  expect(screen.getByText('3 de 3')).toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Terminado' }))
  expect(screen.getByText('1 de 3')).toBeInTheDocument()
  expect(screen.queryByText('Aberto de Janeiro')).not.toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Limpar filtros' }))

  // Datas de realização: o torneio cruza o intervalo «de/até».
  await user.type(screen.getByLabelText('Realização: de'), '2027-01-15')
  await user.type(screen.getByLabelText('Realização: até'), '2027-02-01')
  expect(screen.getByText('1 de 3')).toBeInTheDocument()
  expect(screen.getByText('Aberto de Janeiro')).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Limpar filtros' }))

  await user.type(screen.getByLabelText('Pesquisar (nome)'), 'anulado')
  expect(screen.getByText('1 de 3')).toBeInTheDocument()
  expect(screen.getByText('Torneio Anulado')).toBeInTheDocument()
})

test('admin: a página de rascunhos só mostra rascunhos (os publicados, cancelados e terminados ficam na página Torneios)', async () => {
  mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [draft({ id: 'd1', name: 'Rascunho Ativo' })] }),
  })
  renderApp('/rascunhos')
  expect(await screen.findByText('Rascunho Ativo')).toBeInTheDocument()
  expect(screen.queryByRole('region', { name: 'Torneios publicados' })).not.toBeInTheDocument()
})

const waiting = (over: Record<string, unknown> = {}) => published({
  id: 'w1', name: 'Taça Curta', status: 'registration_closed', hasPayments: true, minTeams: 4,
  awaitingDecisionAt: '2026-11-20T10:00:00Z', decisionDeadline: '2026-11-27T10:00:00Z', ...over,
})

test('gestor: torneio à espera de decisão mostra o aviso e deixa prolongar as inscrições', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [waiting()] }),
    [`POST ${B}/club-tournaments/w1/extend-registration`]: () => ok({ extended: true, registrationClosesAt: '2026-12-20T10:00:00Z' }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  expect(await screen.findByText('À espera de decisão do gestor')).toBeInTheDocument()
  expect(screen.getByText(/cancelado automaticamente/)).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Prolongar inscrições de Taça Curta' }))
  fireEvent.change(screen.getByLabelText('Novo fim das inscrições'), { target: { value: '2026-12-20T10:00' } })
  await user.click(screen.getByRole('button', { name: 'Prolongar' }))
  expect(await screen.findByText(/Inscrições de «Taça Curta» prolongadas/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/club-tournaments/w1/extend-registration`)).toHaveLength(1)
  expect(typeof (api.of(`POST ${B}/club-tournaments/w1/extend-registration`)[0].body as { registrationClosesAt: string }).registrationClosesAt).toBe('string')
})

test('gestor: prolongar com data inválida mostra o erro do campo', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [waiting()] }),
    [`POST ${B}/club-tournaments/w1/extend-registration`]: () =>
      problem(400, 'validation_error', 'Alguns campos são inválidos.', { registrationClosesAt: ['As inscrições fecham, no máximo, às 23:59 de 2 dias antes do início do torneio.'] }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await user.click(await screen.findByRole('button', { name: 'Prolongar inscrições de Taça Curta' }))
  fireEvent.change(screen.getByLabelText('Novo fim das inscrições'), { target: { value: '2027-02-20T10:00' } })
  await user.click(screen.getByRole('button', { name: 'Prolongar' }))
  expect(await screen.findByText(/no máximo, às 23:59/)).toBeInTheDocument()
})

test('gestor: pede o cancelamento com reembolso de um torneio à espera de decisão (só com pagamentos)', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [waiting(), waiting({ id: 'w2', name: 'Sem Pagos', hasPayments: false })] }),
    [`POST ${B}/requests`]: () => ok({ id: 'r1' }),
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  expect(await screen.findByText('Sem Pagos')).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Pedir cancelamento de Sem Pagos' })).not.toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Pedir cancelamento de Taça Curta' }))
  await user.type(screen.getByLabelText('Motivo'), 'Equipas insuficientes')
  await user.click(screen.getByRole('button', { name: 'Pedir' }))
  expect(await screen.findByText(/Um administrador vai decidi-lo/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/requests`)[0].body).toEqual({ kind: 'tournament_cancel_request', targetId: 'w1', reason: 'Equipas insuficientes' })
})

test('gestor: pede a mudança de datas de um torneio com pagamentos e vê o erro de validação', async () => {
  let attempt = 0
  const api = mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [published({ id: 'p1', name: 'Taça Paga', hasPayments: true }), published({ id: 'n1', name: 'Sem Pagos' })] }),
    [`POST ${B}/requests`]: () => {
      attempt += 1
      return attempt === 1
        ? problem(400, 'validation_error', 'Alguns campos são inválidos.', { startsOn: ['Início cedo demais para o fim das inscrições.'] })
        : ok({ id: 'r1' })
    },
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  expect(await screen.findByText('Sem Pagos')).toBeInTheDocument()
  // sem pagamentos o gestor edita as datas diretamente: não há pedido
  expect(screen.queryByRole('button', { name: 'Pedir mudança de datas de Sem Pagos' })).not.toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Pedir mudança de datas de Taça Paga' }))
  fireEvent.change(screen.getByLabelText('Novo início'), { target: { value: '2027-02-10' } })
  fireEvent.change(screen.getByLabelText('Novo fim'), { target: { value: '2027-02-12' } })
  await user.type(screen.getByLabelText('Motivo'), 'Pavilhão só livre mais tarde')
  await user.click(screen.getByRole('button', { name: 'Pedir' }))
  expect(await screen.findByText('Início cedo demais para o fim das inscrições.')).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Pedir' }))
  expect(await screen.findByText(/Um administrador vai decidi-lo/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/requests`)[1].body).toEqual({
    kind: 'tournament_dates_request', targetId: 'p1', reason: 'Pavilhão só livre mais tarde', startsOn: '2027-02-10', endsOn: '2027-02-12',
  })
})

const confirmations = () => ok({
  items: [
    { id: 'c1', teamName: 'Leões', status: 'pending', deadlineAt: '2026-12-01T10:00:00Z', newStartsOn: '2027-02-10', newEndsOn: '2027-02-12', decidedAt: null },
    { id: 'c2', teamName: 'Águias', status: 'declined', deadlineAt: '2026-12-01T10:00:00Z', newStartsOn: '2027-02-10', newEndsOn: '2027-02-12', decidedAt: '2026-11-29T10:00:00Z' },
  ],
})

test('gestor: vê quem já confirmou as novas datas (sem poder mexer no prazo)', async () => {
  mockApi({
    [`GET ${B}/session`]: managerSession(),
    [`GET ${B}/tournament-drafts`]: () => ok({ items: [] }),
    [`GET ${B}/venues`]: () => ok({ items: [venue()] }),
    [`GET ${B}/club-tournaments`]: () => ok({ items: [published({ id: 'p1', name: 'Taça Paga', hasPayments: true })] }),
    [`GET ${B}/club-tournaments/p1/date-confirmations`]: confirmations,
  })
  const user = userEvent.setup()
  renderApp('/rascunhos')
  await user.click(await screen.findByRole('button', { name: 'Ver confirmações de datas de Taça Paga' }))
  expect(await screen.findByText('Leões')).toBeInTheDocument()
  expect(screen.getByText(/Por responder/)).toBeInTheDocument()
  expect(screen.getByText(/Saiu \(não quis continuar\)/)).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Ajustar prazo' })).not.toBeInTheDocument()
})

test('admin: ajusta o prazo das confirmações das novas datas', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournaments`]: () => ok({ items: [tournament()] }),
    [`GET ${B}/club-tournaments/t1/date-confirmations`]: confirmations,
    [`POST ${B}/club-tournaments/t1/date-confirmations/deadline`]: () => ok({ updated: 1 }),
  })
  const user = userEvent.setup()
  renderApp('/torneios')
  await user.click(await screen.findByRole('button', { name: 'Confirmações de datas de Taça de Inverno' }))
  expect(await screen.findByText('Leões')).toBeInTheDocument()
  const hours = screen.getByLabelText('Horas a dar (a contar de agora)')
  await user.clear(hours)
  await user.type(hours, '72')
  await user.click(screen.getByRole('button', { name: 'Ajustar prazo' }))
  expect(await screen.findByText(/mais 72 h/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/club-tournaments/t1/date-confirmations/deadline`)[0].body).toEqual({ hours: 72 })
})

test('15a: o admin vê as equipas e os jogadores de qualquer torneio na página Torneios', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournaments`]: () => ok({ items: [tournament()] }),
    [`GET ${B}/club-tournaments/t1/teams`]: () =>
      ok({
        tournament: published(),
        teams: [{ id: 'x1', name: 'Os Vencedores', colorHex: '#ff0000', isDemo: false, leaderName: 'Ana Costa', players: 7, paid: 7, state: 'confirmed' }],
      }),
    [`GET ${B}/club-tournaments/t1/teams/x1/members`]: () =>
      ok({
        team: { id: 'x1', name: 'Os Vencedores', withdrawn: false, withdrawnReason: null },
        members: [{ name: 'Ana Costa', age: 30, gender: 'female', isLeader: true, paid: true, joinedAt: '2026-11-01T10:00:00Z' }],
      }),
  })
  const user = userEvent.setup()
  renderApp('/torneios')
  await user.click(await screen.findByRole('button', { name: /Equipas de Taça de Inverno/ }))
  expect(await screen.findByText('Os Vencedores')).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Ver jogadores de Os Vencedores' }))
  expect(await screen.findByLabelText('Jogadores de Os Vencedores')).toBeInTheDocument()
  expect(api.of(`GET ${B}/club-tournaments/t1/teams/x1/members`)).toHaveLength(1)
})
