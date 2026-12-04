import { fireEvent, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, test, vi } from 'vitest'
import { setCsrfToken } from './lib/api'
import { parseGameLine, parseScore, groupSizes, slotLabel, validGameLimits, validGroupCounts, type KnockoutSlot } from './lib/admin'
import { mockApi, ok, problem, renderApp, sessionOf } from './test-utils'

afterEach(() => {
  vi.unstubAllGlobals()
  setCsrfToken(null)
})

const B = '/api/v1/staff'
const team = (t: string): KnockoutSlot => ({ kind: 'team', team: t, match: null })
const winner = (m: number): KnockoutSlot => ({ kind: 'winner', team: null, match: m })

const preview = {
  seed: 5, size: 8, twoLegs: false, teams: 6, byes: ['Equipa 1', 'Equipa 2'], matchCount: 5,
  rounds: [
    { number: 1, label: 'Quartos de final', matches: [{ number: 1, thirdPlace: false, tie: 1, leg: 0, home: team('Equipa 4'), away: team('Equipa 5') }] },
    { number: 2, label: 'Meias-finais', matches: [{ number: 2, thirdPlace: false, tie: 2, leg: 0, home: team('Equipa 1'), away: winner(1) }] },
  ],
}

test('formatos: pré-visualiza a eliminatória e mostra byes e jogos', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/knockout/preview`]: () => ok(preview),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  const count = await screen.findByLabelText('Número de equipas')
  await user.clear(count)
  await user.type(count, '6')
  await user.click(screen.getByRole('button', { name: 'Pré-visualizar' }))

  expect(await screen.findByText(/6 equipas, quadro de 8, 5 jogos/)).toBeInTheDocument()
  expect(screen.getByText(/Passam direto: Equipa 1, Equipa 2/)).toBeInTheDocument()
  expect(screen.getByText((_, el) => el?.tagName === 'LI' && el.textContent === 'Jogo 2: Equipa 1 contra Vencedor do jogo 1')).toBeInTheDocument()
  const call = api.calls.find((c) => c.key === `POST ${B}/formats/knockout/preview`)!
  expect(call.body).toMatchObject({ teamCount: 6, byeMode: 'registration', pairing: 'registration', thirdPlace: false })
})

test('formatos: à mão envia os nomes de quem passa direto; erros do servidor aparecem', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/knockout/preview`]: () => problem(400, 'wrong_bye_count', 'Tens de escolher exatamente 2 equipa(s) para passar(em) direto.'),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText(/Quem passa direto/), 'manual')
  await user.type(screen.getByLabelText(/Equipas que passam direto/), 'Equipa 5')
  await user.click(screen.getByLabelText('Jogo do 3.º lugar'))
  await user.click(screen.getByRole('button', { name: 'Pré-visualizar' }))

  expect(await screen.findByText(/exatamente 2 equipa/)).toBeInTheDocument()
  const call = api.calls.find((c) => c.key === `POST ${B}/formats/knockout/preview`)!
  expect(call.body).toMatchObject({ byeMode: 'manual', byeTeams: ['Equipa 5'], thirdPlace: true })
})

test('formatos: texto dos lados de um jogo', () => {
  expect(slotLabel(team('A'))).toBe('A')
  expect(slotLabel(winner(3))).toBe('Vencedor do jogo 3')
  expect(slotLabel({ kind: 'loser', team: null, match: 4 })).toBe('Derrotado do jogo 4')
})

test('formatos: liga mostra jornadas, descanso e envia ida e volta', async () => {
  const league = {
    seed: 2, teams: 3, legs: 2, order: ['A', 'B', 'C'], roundsPerLeg: 3, matchCount: 6,
    rounds: [
      { number: 1, leg: 1, rest: 'A', matches: [{ number: 1, home: 'B', away: 'C' }] },
      { number: 4, leg: 2, rest: 'A', matches: [{ number: 4, home: 'C', away: 'B' }] },
    ],
  }
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/league/preview`]: () => ok(league),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'league')
  await user.selectOptions(screen.getByLabelText('Voltas'), '2')
  await user.click(screen.getByRole('button', { name: 'Pré-visualizar liga' }))

  expect(await screen.findByText(/3 equipas, ida e volta, 6 jornadas, 6 jogos/)).toBeInTheDocument()
  expect(screen.getAllByText('Descansa: A')).toHaveLength(2)
  expect(screen.getByText('Jornada 4', { exact: false })).toBeInTheDocument()
  const call = api.calls.find((c) => c.key === `POST ${B}/formats/league/preview`)!
  expect(call.body).toMatchObject({ teamCount: 6, legs: 2, order: 'registration' })
})

test('formatos: erro da liga aparece', async () => {
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/league/preview`]: () => problem(400, 'validation_error', 'Alguns campos são inválidos.', { teamCount: ['Indica entre 2 e 64 equipas.'] }),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'league')
  await user.click(screen.getByRole('button', { name: 'Pré-visualizar liga' }))

  expect(await screen.findByText('Indica entre 2 e 64 equipas.')).toBeInTheDocument()
})

test('formatos: ida e volta mostra ida/volta e trocar o campo mantém a semente', async () => {
  const twoLegs = {
    seed: 77, size: 4, twoLegs: true, teams: 4, byes: [], matchCount: 5,
    rounds: [
      {
        number: 1, label: 'Meias-finais',
        matches: [
          { number: 1, thirdPlace: false, tie: 1, leg: 1, home: team('A'), away: team('D') },
          { number: 2, thirdPlace: false, tie: 2, leg: 1, home: team('B'), away: team('C') },
          { number: 3, thirdPlace: false, tie: 1, leg: 2, home: team('D'), away: team('A') },
          { number: 4, thirdPlace: false, tie: 2, leg: 2, home: team('C'), away: team('B') },
        ],
      },
      { number: 2, label: 'Final', matches: [{ number: 5, thirdPlace: false, tie: 3, leg: 0, home: winner(1), away: winner(2) }] },
    ],
  }
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/knockout/preview`]: () => ok(twoLegs),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.click(await screen.findByLabelText(/Ida e volta/))
  await user.click(screen.getByRole('button', { name: 'Pré-visualizar' }))
  expect(await screen.findByText(/Jogo 1 \(ida, confronto 1\):/)).toBeInTheDocument()
  expect(screen.getByText(/Jogo 3 \(volta, confronto 1\):/)).toBeInTheDocument()
  expect(screen.getByText((_, el) => el?.tagName === 'LI' && el.textContent?.startsWith('Jogo 5: Vencedor do confronto 1 contra Vencedor do confronto 2') === true)).toBeInTheDocument()
  const first = api.calls.filter((c) => c.key === `POST ${B}/formats/knockout/preview`)[0]
  expect(first.body).toMatchObject({ twoLegs: true, hosting: 'manual' })

  await user.click(screen.getByRole('button', { name: 'Trocar campo do confronto 2' }))
  await vi.waitFor(() => expect(api.calls.filter((c) => c.key === `POST ${B}/formats/knockout/preview`)).toHaveLength(2))
  const second = api.calls.filter((c) => c.key === `POST ${B}/formats/knockout/preview`)[1]
  expect(second.body).toMatchObject({ twoLegs: true, swapTies: [2], seed: 77 })
})

test('formatos: sorteio do campo envia hosting draw e não mostra botões de trocar', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/knockout/preview`]: () => ok({ ...preview, twoLegs: false }),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.click(await screen.findByLabelText(/Ida e volta/))
  await user.selectOptions(screen.getByLabelText('Quem recebe a 1.ª mão'), 'draw')
  await user.click(screen.getByRole('button', { name: 'Pré-visualizar' }))
  await screen.findByText(/quadro de 8/)
  expect(api.calls.find((c) => c.key === `POST ${B}/formats/knockout/preview`)!.body).toMatchObject({ twoLegs: true, hosting: 'draw' })
  expect(screen.queryByRole('button', { name: /Trocar campo/ })).not.toBeInTheDocument()
})

test('formatos: jogos possíveis por equipa (N×p par, p ≤ N−1)', () => {
  expect(validGameLimits(8)).toEqual([1, 2, 3, 4, 5, 6, 7])
  expect(validGameLimits(7)).toEqual([2, 4, 6])
  expect(validGameLimits(9)).toEqual([2, 4, 6, 8])
  expect(validGameLimits(2)).toEqual([1])
  expect(validGameLimits(1)).toEqual([])
})

test('formatos: liga com limite mostra alternativas, envia gameLimit e não deixa ida e volta', async () => {
  const limited = {
    seed: 4, teams: 7, legs: 1, gameLimit: 4, validLimits: [2, 4, 6], order: ['A', 'B', 'C', 'D', 'E', 'F', 'G'], roundsPerLeg: 5, matchCount: 14,
    rounds: [{ number: 1, leg: 1, rest: null, resting: ['A', 'B'], matches: [{ number: 1, home: 'C', away: 'D' }] }],
  }
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/league/preview`]: () => ok(limited),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'league')
  const count = screen.getByLabelText('Número de equipas')
  await user.clear(count)
  await user.type(count, '7')
  expect(screen.getByText(/cada equipa pode fazer 2, 4, 6 jogos/)).toBeInTheDocument()
  expect(screen.queryByRole('option', { name: /3 jogos por equipa/ })).not.toBeInTheDocument()

  await user.selectOptions(screen.getByLabelText('Jogos por equipa'), '4')
  expect(screen.getByLabelText('Voltas')).toBeDisabled()
  await user.click(screen.getByRole('button', { name: 'Pré-visualizar liga' }))

  expect(await screen.findByText(/7 equipas, 4 jogos por equipa, 5 jornadas, 14 jogos/)).toBeInTheDocument()
  expect(screen.getByText('Descansam: A, B')).toBeInTheDocument()
  const call = api.calls.find((c) => c.key === `POST ${B}/formats/league/preview`)!
  expect(call.body).toMatchObject({ teamCount: 7, gameLimit: 4, legs: 1 })
})

test('formatos: se o número de equipas muda, um limite que deixou de ser possível volta a «sem limite»', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/league/preview`]: () => ok({ seed: 1, teams: 5, legs: 1, order: [], roundsPerLeg: 5, matchCount: 10, rounds: [] }),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'league')
  await user.selectOptions(screen.getByLabelText('Jogos por equipa'), '3')
  const count = screen.getByLabelText('Número de equipas')
  await user.clear(count)
  await user.type(count, '7')
  await user.click(screen.getByRole('button', { name: 'Pré-visualizar liga' }))

  await screen.findByText(/5 equipas/)
  expect(api.calls.find((c) => c.key === `POST ${B}/formats/league/preview`)!.body).not.toHaveProperty('gameLimit')
})

test('formatos: grupos possíveis e tamanhos', () => {
  expect(validGroupCounts(7)).toEqual([1, 2, 3])
  expect(validGroupCounts(1)).toEqual([])
  expect(validGroupCounts(64)).toHaveLength(26)
  expect(groupSizes(10, 3)).toEqual([4, 3, 3])
})

test('formatos: fase de grupos mostra o calendário de cada grupo e envia o pedido', async () => {
  const sample = {
    seed: 3, teams: ['A', 'B', 'C', 'D'], legs: 1, groupCount: 2, validGroupCounts: [1, 2], matchCount: 2,
    groups: [
      { name: 'Grupo A', teams: ['A', 'C'], matchCount: 1, rounds: [{ number: 1, leg: 1, matches: [{ number: 1, home: 'A', away: 'C' }] }] },
      { name: 'Grupo B', teams: ['B', 'D'], matchCount: 1, rounds: [{ number: 1, leg: 1, matches: [{ number: 2, home: 'B', away: 'D' }] }] },
    ],
  }
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/groups/preview`]: () => ok(sample),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'groups')
  const count = screen.getByLabelText('Número de equipas')
  await user.clear(count)
  await user.type(count, '4')
  await user.selectOptions(screen.getByLabelText('Número de grupos'), '2')
  await user.click(screen.getByRole('button', { name: 'Sortear grupos' }))

  expect(await screen.findByText(/4 equipas em 2 grupos, uma volta, 2 jogos/)).toBeInTheDocument()
  expect(screen.getByText(/Jogo 2:/)).toBeInTheDocument()
  expect(api.calls.find((c) => c.key === `POST ${B}/formats/groups/preview`)!.body).toMatchObject({ teamCount: 4, groupCount: 2, legs: 1 })
})

test('formatos: mover uma equipa à mão avisa se os grupos ficam desiguais e aplica os grupos manuais', async () => {
  const sample = {
    seed: 3, teams: ['A', 'B', 'C', 'D', 'E', 'F'], legs: 1, groupCount: 2, validGroupCounts: [1, 2, 3], matchCount: 6,
    groups: [
      { name: 'Grupo A', teams: ['A', 'C', 'E'], matchCount: 3, rounds: [] },
      { name: 'Grupo B', teams: ['B', 'D', 'F'], matchCount: 3, rounds: [] },
    ],
  }
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/groups/preview`]: () => ok(sample),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'groups')
  await user.click(screen.getByRole('button', { name: 'Sortear grupos' }))
  await screen.findByText(/6 equipas em 2 grupos/)

  // Passar C para o grupo B deixa 2 + 4.
  await user.selectOptions(screen.getByLabelText('Grupo de C'), '1')
  expect(screen.getByText(/diferem em mais de 1 equipa/)).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Aplicar grupos manuais' })).toBeDisabled()
  await user.selectOptions(screen.getByLabelText('Grupo de D'), '0')
  expect(screen.queryByText(/diferem em mais de 1 equipa/)).not.toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Aplicar grupos manuais' }))
  const calls = api.calls.filter((c) => c.key === `POST ${B}/formats/groups/preview`)
  expect(calls).toHaveLength(2)
  expect(calls[1].body).toMatchObject({ distribution: 'manual', groups: [['A', 'D', 'E'], ['B', 'C', 'F']] })
})

test('formatos: grupos → quadro da eliminatória envia o apuramento e mostra os byes', async () => {
  const sample = {
    seed: 3, teams: ['A', 'B', 'C', 'D', 'E', 'F', 'G', 'H', 'I', 'J'], legs: 1, groupCount: 3, validGroupCounts: [1, 2, 3, 4, 5], matchCount: 12,
    groups: [
      { name: 'Grupo A', teams: ['A', 'D', 'G', 'J'], matchCount: 6, rounds: [] },
      { name: 'Grupo B', teams: ['B', 'E', 'H'], matchCount: 3, rounds: [] },
      { name: 'Grupo C', teams: ['C', 'F', 'I'], matchCount: 3, rounds: [] },
    ],
  }
  const bracket = {
    seed: 3, groupSizes: [4, 3, 3], validPerGroup: [1, 2], validExtraBest: [0, 1, 2], qualified: 6, perGroup: 2, extraBest: 0,
    seeds: [], sameGroupFirstRound: 0, size: 8, twoLegs: false, byes: ['1.º Grupo A', '1.º Grupo B'], matchCount: 5,
    rounds: [{
      number: 1, label: 'Quartos de final',
      matches: [{ number: 1, thirdPlace: false, tie: 1, leg: 0, home: { kind: 'team', team: '1.º Grupo C', match: null }, away: { kind: 'team', team: '2.º Grupo C', match: null } }],
    }],
  }
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/groups/preview`]: () => ok(sample),
    [`POST ${B}/formats/groups/advance/preview`]: () => ok(bracket),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'groups')
  await user.click(screen.getByRole('button', { name: 'Sortear grupos' }))
  await screen.findByText(/10 equipas em 3 grupos/)
  expect(screen.getByRole('option', { name: 'Os melhores 1.º classificados dos grupos' })).toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Ver quadro da eliminatória' }))
  expect(await screen.findByText(/6 equipas apuradas, quadro de 8, 5 jogos/)).toBeInTheDocument()
  expect(screen.getByText(/Passam direto: 1.º Grupo A, 1.º Grupo B/)).toBeInTheDocument()
  expect(screen.getByText(/Jogo 1:/)).toBeInTheDocument()
  expect(api.calls.find((c) => c.key === `POST ${B}/formats/groups/advance/preview`)!.body)
    .toMatchObject({ groupCount: 3, perGroup: 2, extraBest: 0, byeMode: 'winners', thirdPlace: false, seed: 3 })
})

test('formatos: com grupos de 2 equipas só passa 1 por grupo', async () => {
  const sample = {
    seed: 1, teams: ['A', 'B', 'C', 'D'], legs: 1, groupCount: 2, validGroupCounts: [1, 2], matchCount: 2,
    groups: [
      { name: 'Grupo A', teams: ['A', 'C'], matchCount: 1, rounds: [] },
      { name: 'Grupo B', teams: ['B', 'D'], matchCount: 1, rounds: [] },
    ],
  }
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/groups/preview`]: () => ok(sample),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'groups')
  await user.click(screen.getByRole('button', { name: 'Sortear grupos' }))
  await screen.findByText(/4 equipas em 2 grupos/)
  expect(screen.getAllByRole('option', { name: '1' }).length).toBeGreaterThan(0)
  expect(screen.queryByRole('option', { name: '2' })).not.toBeInTheDocument()
})

test('formatos: liga → eliminatória envia o nº de apurados e mostra o quadro', async () => {
  const bracket = {
    seed: 1, validTopK: [2, 3, 4, 5, 6, 7], qualified: 4, seeds: [], size: 4, twoLegs: false, byes: [], matchCount: 3,
    rounds: [{
      number: 1, label: 'Meias-finais',
      matches: [{ number: 1, thirdPlace: false, tie: 1, leg: 0, home: { kind: 'team', team: '1.º classificado', match: null }, away: { kind: 'team', team: '4.º classificado', match: null } }],
    }],
  }
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/league/advance/preview`]: () => ok(bracket),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'league')
  const count = screen.getByLabelText('Número de equipas')
  await user.clear(count)
  await user.type(count, '8')
  expect(screen.queryByRole('button', { name: 'Ver quadro da eliminatória' })).not.toBeInTheDocument()
  await user.click(screen.getByLabelText('Depois da liga há eliminatórias'))
  await user.click(screen.getByRole('button', { name: 'Ver quadro da eliminatória' }))

  expect(await screen.findByText(/4 equipas apuradas, quadro de 4, 3 jogos/)).toBeInTheDocument()
  expect(screen.getByText(/Jogo 1:/)).toBeInTheDocument()
  expect(api.calls.find((c) => c.key === `POST ${B}/formats/league/advance/preview`)!.body)
    .toMatchObject({ teamCount: 8, topK: 4, byeMode: 'best', thirdPlace: false })
})

test('formatos: liga → eliminatória mostra o erro do servidor', async () => {
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/league/advance/preview`]: () => problem(400, 'third_place_unavailable', 'O jogo do 3.º lugar só existe quando as duas meias-finais são confrontos.'),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'league')
  await user.click(screen.getByLabelText('Depois da liga há eliminatórias'))
  await user.click(screen.getByLabelText('Jogo do 3.º lugar'))
  await user.click(screen.getByRole('button', { name: 'Ver quadro da eliminatória' }))
  expect(await screen.findByText(/só existe quando as duas meias-finais/)).toBeInTheDocument()
})

test('formatos: linhas de jogos e resultados são lidos com ou sem cartões', () => {
  expect(parseGameLine('Os Leões 2-1 Águias FC')).toEqual({ home: 'Os Leões', away: 'Águias FC', homeGoals: 2, awayGoals: 1 })
  expect(parseGameLine('A 0 - 0 B ; 1,0,0,1')).toEqual({ home: 'A', away: 'B', homeGoals: 0, awayGoals: 0, homeYellow: 1, homeRed: 0, awayYellow: 0, awayRed: 1 })
  expect(parseGameLine('sem resultado')).toBeNull()
  expect(parseScore(' 4-3 ')).toEqual({ a: 4, b: 3 })
  expect(parseScore('x')).toBeNull()
})

test('formatos: classificação envia equipas e jogos e mostra empates por decidir e quem passa', async () => {
  const row = (team: string, position: number, rank: number, tied: boolean, qualified: boolean) => ({
    position, rank, tied, team, played: 1, won: 1, drawn: 0, lost: 0, goalsFor: 1, goalsAgainst: 0, goalDifference: 1, points: 3,
    awayGoalsFor: 0, awayWins: 0, opponentPoints: 0, opponentGoalDifference: -1, opponentGoalsFor: 0, fairPlay: 0, qualified,
  })
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/standings/preview`]: () => ok({
      neutral: true, criteria: ['Pontos', 'Diferença de golos'], needsManualDecision: true, boundaryTied: true,
      rows: [row('X', 1, 1, true, true), row('Y', 2, 1, true, false)],
    }),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'standings')
  await user.type(screen.getByLabelText('Equipas (uma por linha)'), 'X{enter}Y{enter}P{enter}Q')
  await user.type(screen.getByLabelText('Jogos (um por linha)'), 'X 1-0 P{enter}Y 1-0 Q')
  await user.type(screen.getByLabelText('Quantas equipas passam (opcional)'), '1')
  await user.click(screen.getByRole('button', { name: 'Calcular classificação' }))

  expect(await screen.findByText(/o gestor decide à mão/)).toBeInTheDocument()
  expect(screen.getByText(/tem de decidir quem passa/)).toBeInTheDocument()
  expect(screen.getByText(/Passa · Empate por decidir/)).toBeInTheDocument()
  expect(api.calls.find((c) => c.key === `POST ${B}/formats/standings/preview`)!.body).toMatchObject({
    teams: ['X', 'Y', 'P', 'Q'], neutral: true, qualifyCount: 1,
    games: [{ home: 'X', away: 'P', homeGoals: 1, awayGoals: 0 }, { home: 'Y', away: 'Q', homeGoals: 1, awayGoals: 0 }],
  })
})

test('formatos: classificação avisa de uma linha de jogo inválida sem chamar o servidor', async () => {
  const api = mockApi({ [`GET ${B}/session`]: () => ok(sessionOf('active')) })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'standings')
  await user.type(screen.getByLabelText('Jogos (um por linha)'), 'isto não é um jogo')
  await user.click(screen.getByRole('button', { name: 'Calcular classificação' }))
  expect(await screen.findByText(/Linha de jogo inválida/)).toBeInTheDocument()
  expect(api.calls.some((c) => c.key === `POST ${B}/formats/standings/preview`)).toBe(false)
})

test('formatos: confronto mostra quem passa, ou o que falta jogar', async () => {
  const outcomes = [
    { winner: null, decidedBy: null, needs: 'extra_time', aggregateA: 1, aggregateB: 1 },
    { winner: 'Equipa B', decidedBy: 'penalties', needs: null, aggregateA: 1, aggregateB: 1 },
  ]
  let n = 0
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/tie/preview`]: () => ok(outcomes[n++]),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'tie')
  await user.type(screen.getByLabelText(/Resultado do jogo/), '1-1')
  await user.click(screen.getByRole('button', { name: 'Ver quem passa' }))
  expect(await screen.findByText(/falta o prolongamento/)).toBeInTheDocument()

  await user.type(screen.getByLabelText(/^Penáltis/), '3-4')
  await user.click(screen.getByRole('button', { name: 'Ver quem passa' }))
  expect(await screen.findByText('Passa Equipa B nos penáltis.')).toBeInTheDocument()
  const calls = api.calls.filter((c) => c.key === `POST ${B}/formats/tie/preview`)
  expect(calls[0].body).toMatchObject({ legs: [{ a: 1, b: 1 }], extraTimeEnabled: true })
  expect(calls[1].body).toMatchObject({ penalties: { a: 3, b: 4 } })
})

test('formatos: propostas mostram as alternativas e os avisos e enviam o horário e a capacidade', async () => {
  const proposal = (key: string, title: string, totalGames: number, warnings: string[]) => ({
    key, title, summary: 'Resumo.', totalGames, minGamesPerTeam: 3, byes: 0, score: 100, warnings,
    config: { groupCount: 3, perGroup: 2, extraBest: 0, topK: null, legs: 1, gameLimit: null, twoLegsKnockout: false },
  })
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/proposals/preview`]: () => ok({
      teamCount: 12, capacity: 12, slotMinutes: 85, gamesPerFieldPerDay: [6, 6],
      proposals: [proposal('a', '3 grupos, passam 2 por grupo', 10, []), proposal('b', '4 grupos, passam 2 por grupo', 14, ['Precisa de 14 jogos e só cabem 12.'])],
    }),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'proposals')
  expect(screen.queryByLabelText('Modalidade')).not.toBeInTheDocument()
  await user.click(screen.getByLabelText(/Avisar se os jogos cabem/))
  await user.click(screen.getByRole('button', { name: 'Adicionar dia' }))
  fireEvent.change(screen.getByLabelText('Fim do dia 2'), { target: { value: '14:00' } })
  await user.click(screen.getByRole('button', { name: 'Ver propostas' }))

  expect(await screen.findByText('1. 3 grupos, passam 2 por grupo')).toBeInTheDocument()
  expect(screen.getByText('2. 4 grupos, passam 2 por grupo')).toBeInTheDocument()
  expect(screen.getByText('Precisa de 14 jogos e só cabem 12.')).toBeInTheDocument()
  expect(screen.getByText(/Cabem 12 jogos \(85 min por jogo; por campo e por dia: 6 \+ 6\)/)).toBeInTheDocument()
  expect(api.calls.find((c) => c.key === `POST ${B}/formats/proposals/preview`)!.body).toMatchObject({
    teamCount: 12, format: 'groups', modality: 'f7', fields: 1, marginMinutes: 20,
    days: [{ start: '10:00', end: '19:00' }, { start: '10:00', end: '14:00' }],
  })
})

test('formatos: propostas sem capacidade não enviam horário e dá para remover dias', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/proposals/preview`]: () => ok({ teamCount: 12, capacity: null, slotMinutes: null, gamesPerFieldPerDay: [], proposals: [] }),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'proposals')
  await user.click(screen.getByRole('button', { name: 'Ver propostas' }))
  await screen.findByText(/não há nenhuma proposta possível/)
  expect(api.calls.find((c) => c.key === `POST ${B}/formats/proposals/preview`)!.body).not.toHaveProperty('days')

  await user.click(screen.getByLabelText(/Avisar se os jogos cabem/))
  await user.click(screen.getByRole('button', { name: 'Adicionar dia' }))
  expect(screen.getByText('Dia 2')).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Remover dia 1' }))
  expect(screen.queryByText('Dia 2')).not.toBeInTheDocument()
})

test('formatos: propostas sem alternativas mostram um aviso', async () => {
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`POST ${B}/formats/proposals/preview`]: () => ok({ teamCount: 3, capacity: null, slotMinutes: null, gamesPerFieldPerDay: [], proposals: [] }),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'proposals')
  await user.click(screen.getByRole('button', { name: 'Ver propostas' }))
  expect(await screen.findByText(/não há nenhuma proposta possível/)).toBeInTheDocument()
})

test('formatos: a margem predefinida vem da plataforma e o prolongamento gera um aviso', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${B}/formats/defaults`]: () => ok({ marginMinutes: 30, sports: {}, limits: {} }),
    [`POST ${B}/formats/proposals/preview`]: () => ok({
      teamCount: 8, capacity: 6, slotMinutes: 90, gamesPerFieldPerDay: [6], extraTimeMinutes: 15,
      notes: ['Com prolongamento, um jogo de eliminatória pode ocupar mais 15 minutos; o calendário reserva só o tempo normal, por isso deixa folga.'],
      proposals: [],
    }),
  })
  const user = userEvent.setup()
  renderApp('/formatos')

  await user.selectOptions(await screen.findByLabelText('Formato'), 'proposals')
  await user.click(screen.getByLabelText(/Avisar se os jogos cabem/))
  expect(await screen.findByLabelText(/Margem entre jogos/)).toHaveValue(30)
  await user.type(screen.getByLabelText(/Tempo de cada parte/), '30')
  await user.type(screen.getByLabelText(/Prolongamento possível/), '15')
  await user.click(screen.getByRole('button', { name: 'Ver propostas' }))

  expect(await screen.findByText(/pode ocupar mais 15 minutos/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/formats/proposals/preview`)[0].body).toMatchObject({ marginMinutes: 30, partMinutes: 30, extraTimeMinutes: 15 })
})
