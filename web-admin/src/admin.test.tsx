import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, test, vi } from 'vitest'
import { setCsrfToken } from './lib/api'
import type { ClubSummary, StaffRequest } from './lib/admin'
import { account, mockApi, ok, problem, renderApp, sessionOf, statusOf } from './test-utils'

afterEach(() => {
  vi.unstubAllGlobals()
  setCsrfToken(null)
})

const B = '/api/v1/staff'
const adminSession = () => ok(sessionOf('active'))
const managerSession = () => ok({ ...sessionOf('active'), account: { ...account, role: 'manager', club: { id: 'c1', name: 'Clube A', status: 'active' } } })

const club = (over: Partial<ClubSummary> = {}): ClubSummary => ({
  id: 'c1', name: 'Clube dos Testes', status: 'active', contactEmail: 'contacto@clube.pt',
  district: 'Braga', municipality: 'Guimarães', parish: 'Azurém', createdAt: '2026-11-01T10:00:00Z',
  manager: null, invitation: { email: 'gestor@teste.pt', expiresAt: '2030-01-01T00:00:00Z', expired: false, forTransfer: false },
  ...over,
})

const request = (over: Partial<StaffRequest> = {}): StaffRequest => ({
  id: 'r1', kind: 'mfa_reset', status: 'pending', requestedBy: 'other', requestedByName: 'Bruno',
  targetStaffId: 't1', targetName: 'Gestor Teste', targetEmail: 'gestor@teste.pt', reason: 'Perdeu o telemóvel',
  createdAt: '2026-11-21T10:00:00Z', expiresAt: '2026-11-22T10:00:00Z', decidedBy: null, decisionNote: null,
  executedAt: null, closedAt: null, failureCode: null, newEmail: null,
  targetClubId: null, targetTournamentId: null, registrationClosesAt: null, ...over,
})

test('o menu do admin tem Clubes e Pedidos; o do gestor não, e as rotas de admin levam ao início', async () => {
  mockApi({ [`GET ${B}/session`]: managerSession })
  renderApp('/clubes')
  expect(await screen.findByText('Olá, Ana')).toBeInTheDocument()
  const menu = screen.getByRole('navigation', { name: 'Menu' })
  expect(within(menu).queryByRole('link', { name: 'Clubes' })).not.toBeInTheDocument()
  expect(within(menu).queryByRole('link', { name: 'Pedidos' })).not.toBeInTheDocument()
})

test('admin vê Clubes e Pedidos no menu', async () => {
  mockApi({ [`GET ${B}/session`]: adminSession })
  renderApp('/')
  const menu = await screen.findByRole('navigation', { name: 'Menu' })
  expect(within(menu).getByRole('link', { name: 'Clubes' })).toBeInTheDocument()
  expect(within(menu).getByRole('link', { name: 'Pedidos' })).toBeInTheDocument()
  expect(within(menu).getByRole('link', { name: 'Torneios' })).toBeInTheDocument()
})

test('clubes: lista, criar clube envia os dados e mostra erros por campo', async () => {
  let created = false
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/clubs`]: () => ok({ items: created ? [club(), club({ id: 'c2', name: 'Outro Clube' })] : [club()] }),
    [`POST ${B}/clubs`]: (body) => {
      const b = body as { name: string }
      if (b.name === 'x') return problem(400, 'validation_error', 'Alguns campos são inválidos.', { name: ['O nome do clube tem de ter entre 2 e 120 caracteres.'] })
      created = true
      return ok({ club: club({ id: 'c2', name: 'Outro Clube' }), emailSent: true })
    },
  })
  const user = userEvent.setup()
  renderApp('/clubes')
  expect(await screen.findByText('Clube dos Testes')).toBeInTheDocument()
  expect(screen.getByText(/Convite por aceitar/)).toHaveTextContent('gestor@teste.pt')

  await user.click(screen.getByRole('button', { name: 'Novo clube' }))
  await user.type(screen.getByLabelText('Nome do clube'), 'x')
  await user.click(screen.getByRole('button', { name: 'Criar clube e convidar gestor' }))
  expect(await screen.findByText('O nome do clube tem de ter entre 2 e 120 caracteres.')).toBeInTheDocument()

  await user.clear(screen.getByLabelText('Nome do clube'))
  await user.type(screen.getByLabelText('Nome do clube'), 'Outro Clube')
  await user.type(screen.getByLabelText('Email de contacto do clube'), 'c@clube.pt')
  await user.type(screen.getByLabelText('Distrito'), 'Braga')
  await user.type(screen.getByLabelText('Concelho'), 'Guimarães')
  await user.type(screen.getByLabelText('Freguesia'), 'Azurém')
  await user.type(screen.getByLabelText('Email do gestor a convidar'), 'novo@teste.pt')
  await user.click(screen.getByRole('button', { name: 'Criar clube e convidar gestor' }))

  expect(await screen.findByText(/Clube «Outro Clube» criado/)).toBeInTheDocument()
  expect(await screen.findByText('Outro Clube')).toBeInTheDocument()
  expect(api.of(`POST ${B}/clubs`)[1].body).toEqual({
    name: 'Outro Clube', contactEmail: 'c@clube.pt', district: 'Braga', municipality: 'Guimarães', parish: 'Azurém', managerEmail: 'novo@teste.pt',
  })
})

test('clubes: reenviar o convite (com o email corrigido) e convites expirados em destaque', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/clubs`]: () => ok({ items: [club({ invitation: { email: 'errado@teste.pt', expiresAt: '2020-01-01T00:00:00Z', expired: true, forTransfer: false } })] }),
    [`POST ${B}/clubs/c1/resend-invitation`]: () => ok({ invitation: { email: 'certo@teste.pt', expiresAt: '2030-01-01T00:00:00Z', expired: false, forTransfer: false }, emailSent: true }),
  })
  const user = userEvent.setup()
  renderApp('/clubes')
  expect(await screen.findByText(/expirou a/)).toBeInTheDocument()
  const input = screen.getByLabelText('Email do gestor (Clube dos Testes)')
  await user.clear(input)
  await user.type(input, 'certo@teste.pt')
  await user.click(screen.getByRole('button', { name: 'Reenviar convite' }))
  expect(await screen.findByText('Convite reenviado para certo@teste.pt.')).toBeInTheDocument()
  expect(api.of(`POST ${B}/clubs/c1/resend-invitation`)[0].body).toEqual({ managerEmail: 'certo@teste.pt' })
})

test('pedidos: o outro admin aprova; sem reautenticação pede o código e repete a aprovação', async () => {
  let approvals = 0
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/requests?status=pending`]: () => ok({ items: [request()] }),
    [`POST ${B}/requests/r1/approve`]: () => {
      approvals += 1
      return approvals === 1 ? problem(403, 'reauth_required', 'Confirma outra vez a tua identidade para continuares.') : ok(request({ status: 'executed' }))
    },
    [`GET ${B}/mfa/status`]: () => ok(statusOf({ state: 'active' })),
    [`POST ${B}/mfa/reauth`]: () => ok({ validUntil: '2030-01-01T00:00:00Z' }),
  })
  const user = userEvent.setup()
  renderApp('/pedidos')
  expect(await screen.findByText('Repor o MFA de uma conta')).toBeInTheDocument()
  expect(screen.getByText(/Pedido por Bruno/)).toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Aprovar' }))
  const box = await screen.findByRole('form', { name: 'Confirmar identidade' })
  await user.type(within(box).getByLabelText('Código'), '123456')
  await user.click(within(box).getByRole('button', { name: 'Confirmar' }))

  expect(await screen.findByText('Pedido aprovado e executado.')).toBeInTheDocument()
  expect(api.of(`POST ${B}/mfa/reauth`)[0].body).toEqual({ method: 'totp', code: '123456' })
  expect(approvals).toBe(2)
})

test('pedidos: o autor só pode cancelar; o outro admin pode rejeitar com nota', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/requests?status=pending`]: () => ok({ items: [request({ id: 'mine', requestedBy: 'u1', reason: 'Meu pedido' }), request({ id: 'theirs', reason: 'Pedido deles' })] }),
    [`POST ${B}/requests/theirs/reject`]: () => ok(request({ status: 'rejected' })),
  })
  const user = userEvent.setup()
  renderApp('/pedidos')
  const mine = (await screen.findByText('Motivo: Meu pedido')).closest('div')!
  expect(within(mine).getByRole('button', { name: 'Cancelar pedido' })).toBeInTheDocument()
  expect(within(mine).queryByRole('button', { name: 'Aprovar' })).not.toBeInTheDocument()

  const theirs = screen.getByText('Motivo: Pedido deles').closest('div')!
  await user.click(within(theirs).getByRole('button', { name: 'Rejeitar' }))
  await user.type(within(theirs).getByLabelText('Nota da rejeição (opcional)'), 'Não confirmei')
  await user.click(within(theirs).getByRole('button', { name: 'Confirmar rejeição' }))
  expect(await screen.findByText('Pedido rejeitado.')).toBeInTheDocument()
  expect(api.of(`POST ${B}/requests/theirs/reject`)[0].body).toEqual({ note: 'Não confirmei' })
})

test('pedidos: abrir uma transferência pede o email do novo titular; mostra o novo email a quem aprova; filtro por estado', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: adminSession,
    [`GET ${B}/requests?status=pending`]: () => ok({ items: [request({ kind: 'manager_transfer', newEmail: 'novo@teste.pt' })] }),
    [`GET ${B}/requests?status=executed`]: () => ok({ items: [] }),
    [`POST ${B}/requests`]: () => ok(request({ kind: 'manager_transfer' })),
  })
  const user = userEvent.setup()
  renderApp('/pedidos')
  expect(await screen.findByText('novo@teste.pt')).toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Novo pedido' }))
  expect(screen.queryByLabelText('Email do novo titular')).not.toBeInTheDocument()
  await user.selectOptions(screen.getByLabelText('O que queres fazer?'), 'manager_transfer')
  await user.type(screen.getByLabelText('Email do gestor atual'), 'gestor@teste.pt')
  await user.type(screen.getByLabelText('Email do novo titular'), 'novo@teste.pt')
  await user.type(screen.getByLabelText('Motivo'), 'Saiu do clube')
  await user.click(screen.getByRole('button', { name: 'Abrir pedido' }))
  expect(await screen.findByText(/Pedido aberto/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/requests`)[0].body).toEqual({ kind: 'manager_transfer', targetEmail: 'gestor@teste.pt', reason: 'Saiu do clube', newEmail: 'novo@teste.pt' })

  await user.click(screen.getByRole('button', { name: 'Executados' }))
  expect(await screen.findByText('Não há pedidos neste estado.')).toBeInTheDocument()
  await waitFor(() => expect(api.of(`GET ${B}/requests?status=executed`)).toHaveLength(1))
})
