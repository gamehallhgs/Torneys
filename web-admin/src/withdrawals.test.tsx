import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, test, vi } from 'vitest'
import { changeText, type GeneratedGameItem, type GenerationStatus, type TournamentTeam } from './lib/admin'
import { setCsrfToken } from './lib/api'
import { mockApi, ok, problem, renderApp, sessionOf } from './test-utils'

afterEach(() => {
  vi.unstubAllGlobals()
  setCsrfToken(null)
})

const B = '/api/v1/staff'
const T = `${B}/club-tournaments/t1`

const status = (): GenerationStatus => ({
  tournament: { id: 't1', name: 'Taça de Inverno', status: 'ongoing', suspended: false, minTeams: 2, neutralField: true, format: 'knockout' },
  canEdit: true,
  durations: { partMinutes: 25, breakMinutes: 15, extraTimeEnabled: true, extraPartMinutes: 5, extraPauseMinutes: 5 },
  durationsLocked: true,
  hasKnockout: true,
  defaults: { partMinutes: 25, breakMinutes: 15, extraTimeEnabled: true, extraPartMinutes: 5, extraPauseMinutes: 5 },
  limits: {
    partMinutes: { min: 5, max: 60 }, breakMinutes: { min: 0, max: 30 }, extraPartMinutes: { min: 0, max: 30 },
    extraPauseMinutes: { min: 0, max: 30 }, marginMinutes: { min: 0, max: 120 },
  },
  eligible: false,
  blockedCode: null,
  blockedMessage: null,
  teams: [],
  generated: true,
  gameCount: 3,
  hasResults: false,
  generatedAt: null,
  publishedAt: null,
  published: true,
  config: null,
})

const team = (id: string, name: string, over: Partial<TournamentTeam> = {}): TournamentTeam => ({
  id, name, withdrawn: false, withdrawnKind: null, withdrawnReason: null, withdrawnAt: null, ...over,
})

const game = (id: string, n: number, home: string | null, away: string | null, extra: Partial<GeneratedGameItem> = {}): GeneratedGameItem => ({
  id, matchNumber: n, stage: 'round', groupName: null, roundNumber: 1, roundLabel: 'Meias-finais', status: 'scheduled',
  home: home ? { id: home, name: home } : null, away: away ? { id: away, name: away } : null,
  homeSource: null, awaySource: null, leg: 0, tieNumber: n, ...extra,
})

const TEAMS = [team('a', 'Águias'), team('b', 'Bravos'), team('c', 'Cometas', { withdrawn: true, withdrawnKind: 'voluntary', withdrawnReason: 'Pediu para sair' })]
const GAMES = [
  game('g1', 1, 'a', 'b'),
  game('g2', 2, 'c', 'd', { status: 'cancelled', annulled: true }),
  game('g3', 3, null, null, { homeSource: 'Vencedor do jogo 1', awaySource: 'Vencedor do jogo 2', roundLabel: 'Final' }),
]

function base(extra: Parameters<typeof mockApi>[0] = {}, canEdit = true) {
  return mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status()),
    [`GET ${T}/games`]: () => ok({ published: true, items: GAMES }),
    [`GET ${T}/roster`]: () => ok({ canEdit, items: TEAMS }),
    ...extra,
  })
}

async function openCard(user: ReturnType<typeof userEvent.setup>) {
  await user.click(await screen.findByRole('button', { name: 'Gerir equipas e jogos' }))
  return within(await screen.findByRole('region', { name: 'Equipas e jogos especiais' }))
}

test('retirada: o cartão só carrega ao abrir e mostra quem já saiu', async () => {
  const api = base()
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  await screen.findByRole('button', { name: 'Gerir equipas e jogos' })
  expect(api.of(`GET ${T}/roster`)).toHaveLength(0)
  const card = await openCard(user)
  expect(await card.findByText(/Saiu — A equipa pediu para sair: Pediu para sair/)).toBeInTheDocument()
  expect(card.getByRole('button', { name: 'Retirar Águias' })).toBeInTheDocument()
  expect(card.queryByRole('button', { name: 'Retirar Cometas' })).not.toBeInTheDocument()
})

test('retirada: primeiro vê o que muda e só depois confirma, com o aviso de reembolso', async () => {
  const plan = {
    changes: [{ gameId: 'g1', matchNumber: 1, kind: 'admin_win', winnerTeamId: 'b', winnerName: 'Bravos' }],
    fills: [{ gameId: 'g3', matchNumber: 3, side: 'home', teamId: 'b', teamName: 'Bravos' }],
    notes: [],
  }
  const api = base({
    [`POST ${T}/teams/a/withdraw`]: () => ok({ preview: true, team: { id: 'a', name: 'Águias' }, plan, refundNotice: 'Se o motivo não for válido, a equipa tem direito a reembolso.' }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  const card = await openCard(user)
  await user.click(await card.findByRole('button', { name: 'Retirar Águias' }))
  await user.selectOptions(card.getByLabelText('Porquê sai'), 'manager')
  expect(card.getByText(/és tu que tens de a reembolsar/)).toBeInTheDocument()
  expect(card.getByRole('button', { name: 'Ver o que muda' })).toBeDisabled()
  await user.type(card.getByLabelText('Motivo'), 'Não compareceu')
  await user.click(card.getByRole('button', { name: 'Ver o que muda' }))

  expect(await card.findByText('Jogo 1: vitória administrativa (1–0) para Bravos')).toBeInTheDocument()
  expect(card.getByText('Jogo 3: Bravos passa a ocupar o lugar de casa')).toBeInTheDocument()
  expect(api.of(`POST ${T}/teams/a/withdraw`)[0].body).toEqual({ kind: 'manager', reason: 'Não compareceu', preview: true })

  api.calls.length = 0
  await user.type(card.getByLabelText('Motivo'), '!')
  expect(card.queryByRole('button', { name: /Confirmar saída/ })).not.toBeInTheDocument()
})

test('retirada: confirmar grava com preview falso e mostra o aviso', async () => {
  let left = false
  const api = base({
    [`POST ${T}/teams/a/withdraw`]: (body) => {
      const preview = (body as { preview: boolean }).preview
      left = !preview
      return ok({ preview, team: { id: 'a', name: 'Águias' }, plan: { changes: [], fills: [], notes: ['Restam 3 equipas na liga.'] }, refundNotice: null })
    },
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  const card = await openCard(user)
  await user.click(await card.findByRole('button', { name: 'Retirar Águias' }))
  await user.type(card.getByLabelText('Motivo'), 'A equipa desistiu')
  await user.click(card.getByRole('button', { name: 'Ver o que muda' }))
  expect(await card.findByText('Nenhum jogo muda.')).toBeInTheDocument()
  expect(card.queryByText(/és tu que tens de a reembolsar/)).not.toBeInTheDocument()
  await user.click(card.getByRole('button', { name: 'Confirmar saída de Águias' }))

  expect(await screen.findByText('Águias saiu do torneio.')).toBeInTheDocument()
  expect(left).toBe(true)
  expect(api.of(`POST ${T}/teams/a/withdraw`)[1].body).toEqual({ kind: 'voluntary', reason: 'A equipa desistiu', preview: false })
})

test('jogos: anular com motivo, repor e erro da API', async () => {
  const api = base({
    [`POST ${T}/games/g1/annul`]: () => ok({ gameId: 'g1', status: 'cancelled' }),
    [`POST ${T}/games/g2/restore`]: () => problem(409, 'game_cannot_restore', 'Este jogo foi decidido administrativamente.'),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  const card = await openCard(user)
  await user.selectOptions(await card.findByLabelText('Alterar um jogo'), 'g1')
  await user.click(card.getByRole('button', { name: 'Anular jogo' }))
  expect(card.getByRole('button', { name: 'Confirmar' })).toBeDisabled()
  await user.type(card.getByLabelText('Motivo do jogo'), 'Campo impraticável')
  await user.click(card.getByRole('button', { name: 'Confirmar' }))
  expect(await screen.findByText('Feito.')).toBeInTheDocument()
  expect(api.of(`POST ${T}/games/g1/annul`)[0].body).toEqual({ reason: 'Campo impraticável' })

  await user.selectOptions(card.getByLabelText('Alterar um jogo'), 'g2')
  await user.click(card.getByRole('button', { name: 'Repor jogo' }))
  await user.click(card.getByRole('button', { name: 'Confirmar' }))
  expect(await screen.findByText('Este jogo foi decidido administrativamente.')).toBeInTheDocument()
})

test('jogos: decidir o vencedor e pôr uma equipa num lugar simbólico', async () => {
  const api = base({
    [`POST ${T}/games/g1/administrative`]: () => ok({ gameId: 'g1', plan: { changes: [], fills: [], notes: [] } }),
    [`PUT ${T}/games/g3/teams`]: () => ok({ gameId: 'g3', side: 'away', teamId: 'a' }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  const card = await openCard(user)
  await user.selectOptions(await card.findByLabelText('Alterar um jogo'), 'g1')
  await user.click(card.getByRole('button', { name: 'Decidir vencedor' }))
  await user.selectOptions(card.getByLabelText('Equipa vencedora'), 'b')
  await user.type(card.getByLabelText('Motivo do jogo'), 'Águias sem jogadores')
  await user.click(card.getByRole('button', { name: 'Confirmar' }))
  expect(await screen.findByText('Feito.')).toBeInTheDocument()
  expect(api.of(`POST ${T}/games/g1/administrative`)[0].body).toEqual({ winnerTeamId: 'b', reason: 'Águias sem jogadores' })

  await user.selectOptions(card.getByLabelText('Alterar um jogo'), 'g3')
  await user.click(card.getByRole('button', { name: 'Pôr equipa num lugar' }))
  await user.selectOptions(card.getByLabelText('Lugar'), 'away')
  expect(card.queryByRole('option', { name: 'Cometas' })).not.toBeInTheDocument()
  await user.selectOptions(card.getByLabelText('Equipa'), 'a')
  await user.click(card.getByRole('button', { name: 'Confirmar' }))
  await screen.findByText('Feito.')
  expect(api.of(`PUT ${T}/games/g3/teams`)[0].body).toEqual({ side: 'away', teamId: 'a' })
})

test('retirada: quem não pode editar (admin) só vê a lista', async () => {
  base({}, false)
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  const card = await openCard(user)
  expect(await card.findByText(/Só o gestor do clube pode alterar/)).toBeInTheDocument()
  expect(card.queryByRole('button', { name: /Retirar/ })).not.toBeInTheDocument()
  expect(card.queryByLabelText('Alterar um jogo')).not.toBeInTheDocument()
})

test('retirada: texto de cada alteração', () => {
  expect(changeText({ gameId: 'x', matchNumber: 4, kind: 'annul', winnerTeamId: null, winnerName: '' })).toBe('Jogo 4: fica anulado')
  expect(changeText({ gameId: 'x', matchNumber: 5, kind: 'admin_skip', winnerTeamId: 'b', winnerName: 'Bravos' })).toBe('Jogo 5: não se joga; Bravos passa o confronto')
})

test('classificação: só carrega ao abrir e mostra o empate por decidir', async () => {
  const api = base({
    [`GET ${T}/generation`]: () => ok({ ...status(), tournament: { ...status().tournament, format: 'league' } }),
    [`GET ${T}/standings`]: () => ok({
      tiebreakers: ['points', 'goal_difference'], neutralField: true,
      groups: [{ name: null, rows: [
        { position: 1, teamId: 'a', name: 'Águias', played: 2, won: 1, drawn: 0, lost: 1, goalsFor: 2, goalsAgainst: 1, goalDifference: 1, points: 3, tied: true },
        { position: 1, teamId: 'b', name: 'Bravos', played: 2, won: 1, drawn: 0, lost: 1, goalsFor: 2, goalsAgainst: 1, goalDifference: 1, points: 3, tied: true },
      ] }],
    }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')
  await user.click(await screen.findByRole('button', { name: 'Ver classificação' }))
  const card = within(await screen.findByRole('region', { name: 'Classificação do torneio' }))
  expect(await card.findByText(/Pontos → Diferença de golos/)).toBeInTheDocument()
  expect(card.getAllByText('Empate por decidir')).toHaveLength(2)
  expect(api.of(`GET ${T}/standings`)).toHaveLength(1)
})

const tiedStandings = (over: Record<string, unknown> = {}) => ({
  tiebreakers: ['points'], neutralField: true, canEdit: true,
  groups: [{ name: null, complete: true, rows: [
    { position: 1, teamId: 'a', name: 'Águias', played: 2, won: 1, drawn: 0, lost: 1, goalsFor: 1, goalsAgainst: 1, goalDifference: 0, points: 3, tied: true, tieGroup: 0, decided: false },
    { position: 2, teamId: 'b', name: 'Bravos', played: 2, won: 1, drawn: 0, lost: 1, goalsFor: 1, goalsAgainst: 1, goalDifference: 0, points: 3, tied: true, tieGroup: 0, decided: false },
  ] }],
  best: null, decisions: [], ...over,
})

const leagueGeneration = () => ok({ ...status(), tournament: { ...status().tournament, format: 'league' } })

test('desempate: o gestor escolhe a ordem, escreve o motivo e guarda', async () => {
  const api = base({
    [`GET ${T}/generation`]: leagueGeneration,
    [`GET ${T}/standings`]: () => ok(tiedStandings()),
    [`POST ${T}/standings/decisions`]: () => ok({ decided: true }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')
  await user.click(await screen.findByRole('button', { name: 'Ver classificação' }))
  await user.click(await screen.findByRole('button', { name: 'Decidir empate de Águias, Bravos' }))

  const form = within(screen.getByRole('group', { name: 'Decidir empate' }))
  expect(form.getByRole('button', { name: 'Guardar decisão' })).toBeDisabled()
  await user.click(form.getByRole('button', { name: 'Descer Águias' }))
  await user.type(form.getByLabelText('Motivo do desempate'), 'Sorteio presencial')
  await user.click(form.getByRole('button', { name: 'Guardar decisão' }))

  expect(api.of(`POST ${T}/standings/decisions`)[0].body).toEqual({ scope: 'table', group: null, teamIds: ['b', 'a'], reason: 'Sorteio presencial' })
  expect(await screen.findByText('Empate decidido.')).toBeInTheDocument()
})

test('desempate: só se decide depois de todos os jogos terminarem, e o admin só vê', async () => {
  const incomplete = tiedStandings({ groups: [{ ...tiedStandings().groups[0], complete: false }] })
  base({ [`GET ${T}/generation`]: leagueGeneration, [`GET ${T}/standings`]: () => ok(incomplete) })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')
  await user.click(await screen.findByRole('button', { name: 'Ver classificação' }))
  expect(await screen.findByText(/só se pode decidir depois de todos os jogos terminarem/)).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: /Decidir empate de/ })).not.toBeInTheDocument()
})

test('desempate: mostra os melhores classificados e as decisões, que se podem desfazer', async () => {
  const withBest = tiedStandings({
    best: { groupPosition: 3, slots: 1, complete: true, rows: [
      { position: 1, groupName: 'Grupo A', teamId: 'a', name: 'Águias', played: 2, won: 1, drawn: 0, lost: 1, goalsFor: 1, goalsAgainst: 1, goalDifference: 0, points: 3, qualifies: true, tied: false, tieGroup: null, decided: true },
      { position: 2, groupName: 'Grupo B', teamId: 'b', name: 'Bravos', played: 2, won: 1, drawn: 0, lost: 1, goalsFor: 1, goalsAgainst: 1, goalDifference: 0, points: 3, qualifies: false, tied: false, tieGroup: null, decided: true },
    ] },
    decisions: [{ id: 'd1', scope: 'best', group: null, teamIds: ['a', 'b'], teamNames: ['Águias', 'Bravos'], reason: 'Sorteio', decidedAt: '2026-12-04T10:00:00Z', active: false }],
  })
  const api = base({
    [`GET ${T}/generation`]: leagueGeneration,
    [`GET ${T}/standings`]: () => ok(withBest),
    [`DELETE ${T}/standings/decisions/d1`]: () => ok({ removed: true }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')
  await user.click(await screen.findByRole('button', { name: 'Ver classificação' }))

  const best = within(await screen.findByRole('region', { name: 'Melhores classificados' }))
  expect(best.getByText(/Melhores 3.os classificados \(1 vaga\)/)).toBeInTheDocument()
  expect(best.getByText('Apurado')).toBeInTheDocument()
  const decisions = within(screen.getByRole('region', { name: 'Decisões do gestor' }))
  expect(decisions.getByText(/Águias › Bravos — Sorteio/)).toBeInTheDocument()
  expect(decisions.getByText('Sem efeito (os resultados mudaram)')).toBeInTheDocument()
  await user.click(decisions.getByRole('button', { name: 'Desfazer decisão Águias, Bravos' }))
  expect(api.of(`DELETE ${T}/standings/decisions/d1`)).toHaveLength(1)
})

test('15a: «Ver jogadores» só carrega ao clicar e mostra nome, idade, género, papel e pagamento', async () => {
  const api = base({
    [`GET ${T}/teams/c/members`]: () => ok({
      team: { id: 'c', name: 'Cometas', withdrawn: true, withdrawnReason: 'Pediu para sair' },
      members: [
        { name: 'Ana Líder', age: 40, gender: 'female', isLeader: true, paid: true, joinedAt: '2026-11-01T10:00:00Z' },
        { name: 'Rui Júnior', age: 17, gender: 'male', isLeader: false, paid: false, joinedAt: '2026-11-02T10:00:00Z' },
      ],
    }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  const card = await openCard(user)
  expect(api.of(`GET ${T}/teams/c/members`)).toHaveLength(0)
  await user.click(card.getByRole('button', { name: 'Ver jogadores de Cometas' }))
  const box = within(await screen.findByLabelText('Jogadores de Cometas'))
  expect(box.getByText('Saiu')).toBeInTheDocument()
  expect(box.getByText('Motivo: Pediu para sair')).toBeInTheDocument()
  expect(box.getByText('Ana Líder')).toBeInTheDocument()
  expect(box.getByText('Líder')).toBeInTheDocument()
  expect(box.getByText('Feminino')).toBeInTheDocument()
  expect(box.getByText('17')).toBeInTheDocument()
  expect(box.getAllByText('Sim')).toHaveLength(1)
  expect(api.of(`GET ${T}/teams/c/members`)).toHaveLength(1)
})


test('15b: excluir uma equipa por violar as regras avisa do tempo para desfazer e envia a regra', async () => {
  const plan = { changes: [{ gameId: 'g1', matchNumber: 1, kind: 'admin_win', winnerTeamId: 'b', winnerName: 'Bravos' }], fills: [], notes: [] }
  const api = base({
    [`POST ${T}/teams/a/withdraw`]: () => ok({ preview: true, team: { id: 'a', name: 'Águias' }, plan, refundNotice: 'Se o motivo não for válido, a equipa tem direito a reembolso.' }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  const card = await openCard(user)
  await user.click(await card.findByRole('button', { name: 'Retirar Águias' }))
  await user.selectOptions(card.getByLabelText('Porquê sai'), 'excluded')
  expect(card.getByText(/passados 30 segundos/)).toBeInTheDocument()
  expect(card.getByText(/és tu que tens de a reembolsar/)).toBeInTheDocument()
  await user.type(card.getByLabelText('Regra violada (opcional)'), 'Regra 4')
  await user.type(card.getByLabelText('Motivo'), 'Jogador inscrito em duas equipas')
  await user.click(card.getByRole('button', { name: 'Ver o que muda' }))
  await card.findByText('Jogo 1: vitória administrativa (1–0) para Bravos')
  expect(api.of(`POST ${T}/teams/a/withdraw`)[0].body).toEqual({
    kind: 'excluded', reason: 'Jogador inscrito em duas equipas', preview: true, rule: 'Regra 4',
  })
})

test('15b: a equipa excluída mostra «Desfazer exclusão» enquanto dura a janela e o gestor desfaz', async () => {
  const excluded = team('c', 'Cometas', {
    withdrawn: true, withdrawnKind: 'excluded', withdrawnReason: 'Regras', withdrawnAt: '2026-12-05T10:00:00Z', excludedRule: 'Regra 4', undoSecondsLeft: 20,
  })
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status()),
    [`GET ${T}/games`]: () => ok({ published: true, items: GAMES }),
    [`GET ${T}/roster`]: () => ok({ canEdit: true, undoSeconds: 30, items: [team('a', 'Águias'), excluded] }),
    [`POST ${T}/teams/c/exclusion/undo`]: () => ok({ teamId: 'c', undone: true, gamesRestored: 2 }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  const card = await openCard(user)
  expect(await card.findByText(/Excluída por violar as regras: Regras \(regra: Regra 4\)/)).toBeInTheDocument()
  await user.click(card.getByRole('button', { name: 'Desfazer exclusão de Cometas' }))
  expect(await card.findByText(/A exclusão de Cometas foi desfeita/)).toBeInTheDocument()
  expect(api.of(`POST ${T}/teams/c/exclusion/undo`)).toHaveLength(1)
})
