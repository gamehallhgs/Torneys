import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, test, vi } from 'vitest'
import { setCsrfToken } from './lib/api'
import type { AdminTournament, ClubSummary, StaffRequest } from './lib/admin'
import { mockApi, ok, renderApp, sessionOf } from './test-utils'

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
  id: 't1', name: 'Taça de Inverno', organizerName: 'Clube A', status: 'registration_open', suspended: false,
  suspendedAt: null, suspensionReason: null, startsOn: '2026-12-10', endsOn: '2026-12-12',
  registrationClosesAt: '2026-12-01T10:00:00Z', teamsRegistered: 3, ...over,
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
  expect(screen.getAllByRole('button', { name: /torneio/ })).toHaveLength(4) // suspender/retomar + cancelar, nos dois ativos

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

test('torneios: cancelar abre um pedido tournament_cancel', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/tournaments`]: () => ok({ items: [tournament()] }),
    [`POST ${B}/requests`]: () => ok({}),
  })
  const user = userEvent.setup()
  renderApp('/torneios')
  await user.click(await screen.findByRole('button', { name: 'Cancelar torneio' }))
  await user.type(screen.getByLabelText('Motivo'), 'Pavilhão destruído')
  await user.click(screen.getByRole('button', { name: 'Pedir' }))
  await screen.findByText(/Pedido aberto para «Taça de Inverno»/)
  expect(api.of(`POST ${B}/requests`)[0].body).toEqual({ kind: 'tournament_cancel', targetId: 't1', reason: 'Pavilhão destruído' })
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
