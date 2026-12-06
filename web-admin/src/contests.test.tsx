import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, test, vi } from 'vitest'
import type { TeamContest } from './lib/admin'
import { setCsrfToken } from './lib/api'
import { mockApi, ok, problem, renderApp, sessionOf, statusOf } from './test-utils'

afterEach(() => {
  vi.unstubAllGlobals()
  setCsrfToken(null)
})

const B = '/api/v1/staff'

const contest = (over: Partial<TeamContest> = {}): TeamContest => ({
  id: 'k1',
  status: 'pending',
  createdAt: '2026-12-05T10:00:00Z',
  message: 'A exclusão foi injusta.',
  team: { id: 'a', name: 'Águias' },
  tournament: { id: 't1', name: 'Taça de Inverno' },
  club: 'Clube dos Testes',
  leader: 'Ana Líder',
  exclusion: { reason: 'Jogador duplicado', rule: 'Regra 4', at: '2026-12-04T10:00:00Z' },
  refundCents: 1000,
  proposal: null,
  canConfirm: false,
  canPropose: true,
  decision: null,
  ...over,
})

test('15c: o admin propõe a decisão; sem reautenticação pede o código e repete a proposta', async () => {
  let proposals = 0
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${B}/team-contests?status=open`]: () => ok({ items: [contest()] }),
    [`POST ${B}/team-contests/k1/propose`]: () => {
      proposals += 1
      return proposals === 1 ? problem(403, 'reauth_required', 'Confirma outra vez a tua identidade para continuares.') : ok({ id: 'k1', status: 'proposed' })
    },
    [`GET ${B}/mfa/status`]: () => ok(statusOf({ state: 'active' })),
    [`POST ${B}/mfa/reauth`]: () => ok({ validUntil: '2030-01-01T00:00:00Z' }),
  })
  const user = userEvent.setup()
  renderApp('/contestacoes')
  expect(await screen.findByText('Águias')).toBeInTheDocument()
  expect(screen.getByText(/Exclusão do gestor: Jogador duplicado \(regra: Regra 4\)/)).toBeInTheDocument()
  expect(screen.getByText('Reembolso se for aceite: 10,00 €')).toBeInTheDocument()

  const propose = screen.getByRole('button', { name: 'Propor decisão' })
  expect(propose).toBeDisabled()
  await user.type(screen.getByLabelText('Resposta para a equipa'), 'Reconhecemos o erro.')
  await user.click(propose)
  const box = await screen.findByRole('form', { name: 'Confirmar identidade' })
  await user.type(within(box).getByLabelText('Código'), '123456')
  await user.click(within(box).getByRole('button', { name: 'Confirmar' }))

  expect(await screen.findByText(/Falta a confirmação de outro administrador/)).toBeInTheDocument()
  expect(proposals).toBe(2)
  expect(api.of(`POST ${B}/team-contests/k1/propose`)[1].body).toEqual({ decision: 'accept', note: 'Reconhecemos o erro.' })
})

test('15c: o 2.º admin confirma e quem propôs só espera', async () => {
  const proposal = { decision: 'reject' as const, note: 'A regra foi violada.', by: 'Bruno', at: '2026-12-05T11:00:00Z' }
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${B}/team-contests?status=open`]: () =>
      ok({
        items: [
          contest({ status: 'proposed', canPropose: false, canConfirm: true, proposal }),
          contest({ id: 'k2', status: 'proposed', canPropose: false, canConfirm: false, proposal, team: { id: 'b', name: 'Bravos' } }),
        ],
      }),
    [`POST ${B}/team-contests/k1/confirm`]: () => ok({ id: 'k1', status: 'rejected', refundCents: 0 }),
  })
  const user = userEvent.setup()
  renderApp('/contestacoes')
  expect(await screen.findByText('Águias')).toBeInTheDocument()
  expect(screen.getAllByText((_, el) => el?.tagName === 'P' && /^Proposta de Bruno: rejeitar/.test(el.textContent ?? ''))).toHaveLength(2)
  expect(screen.getByText(/Foste tu a propor/)).toBeInTheDocument()
  expect(screen.getAllByRole('button', { name: 'Confirmar decisão' })).toHaveLength(1)

  await user.click(screen.getByRole('button', { name: 'Confirmar decisão' }))
  expect(await screen.findByText('Decisão tomada. Os jogadores da equipa foram avisados.')).toBeInTheDocument()
  expect(api.of(`POST ${B}/team-contests/k1/confirm`)).toHaveLength(1)
})
