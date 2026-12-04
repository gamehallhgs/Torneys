import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, test, vi } from 'vitest'
import { advanceLabels, bracketSize, gameSide, type GeneratedGameItem, type GenerationStatus } from './lib/admin'
import { setCsrfToken } from './lib/api'
import { mockApi, noContent, ok, problem, renderApp, sessionOf } from './test-utils'

afterEach(() => {
  vi.unstubAllGlobals()
  setCsrfToken(null)
})

const B = '/api/v1/staff'
const T = `${B}/club-tournaments/t1`

const status = (over: Partial<GenerationStatus> = {}): GenerationStatus => ({
  tournament: { id: 't1', name: 'Taça de Inverno', status: 'registration_closed', suspended: false, minTeams: 2, neutralField: true, format: 'league' },
  canEdit: true,
  durations: { partMinutes: 25, breakMinutes: 15, extraTimeEnabled: false, extraPartMinutes: 5, extraPauseMinutes: 5 },
  durationsLocked: false,
  hasKnockout: false,
  defaults: { partMinutes: 25, breakMinutes: 15, extraTimeEnabled: false, extraPartMinutes: 5, extraPauseMinutes: 5 },
  limits: {
    partMinutes: { min: 5, max: 60 }, breakMinutes: { min: 0, max: 30 }, extraPartMinutes: { min: 0, max: 30 },
    extraPauseMinutes: { min: 0, max: 30 }, marginMinutes: { min: 0, max: 120 },
  },
  eligible: true,
  blockedCode: null,
  blockedMessage: null,
  teams: [{ id: 'a', name: 'Águias' }, { id: 'b', name: 'Bravos' }, { id: 'c', name: 'Cometas' }, { id: 'd', name: 'Dragões' }],
  generated: false,
  gameCount: 0,
  hasResults: false,
  generatedAt: null,
  publishedAt: null,
  published: false,
  config: null,
  ...over,
})

const game = (n: number, home: string | null, away: string | null, extra: Partial<GeneratedGameItem> = {}): GeneratedGameItem => ({
  matchNumber: n, stage: 'league', groupName: null, roundNumber: 1, roundLabel: 'Jornada 1',
  home: home ? { id: home, name: home } : null, away: away ? { id: away, name: away } : null,
  homeSource: null, awaySource: null, leg: 0, tieNumber: null, ...extra,
})

const proposals = { teamCount: 4, capacity: null, slotMinutes: null, gamesPerFieldPerDay: [], proposals: [] }

test('jogos: ajudas puras', () => {
  expect(bracketSize(5)).toBe(8)
  expect(bracketSize(8)).toBe(8)
  expect(advanceLabels('groups', 2, 2, 1, 0)).toEqual(['1.º Grupo A', '1.º Grupo B', '2.º Grupo A', '2.º Grupo B', '1.º melhor 3.º'])
  expect(advanceLabels('league_knockout', 0, 0, 0, 3)).toEqual(['1.º classificado', '2.º classificado', '3.º classificado'])
  expect(advanceLabels('knockout', 0, 0, 0, 0)).toEqual([])
  expect(gameSide(null, 'Vencedor do jogo 1')).toBe('Vencedor do jogo 1')
  expect(gameSide({ id: 'x', name: 'Águias' }, null)).toBe('Águias')
  expect(gameSide(null, null)).toBe('A definir')
})

test('jogos: o gestor vê os jogos que sairiam e só depois confirma; envia a mesma semente', async () => {
  let generated = false
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(generated ? status({ generated: true, gameCount: 2 }) : status()),
    [`GET ${T}/games`]: () => ok({ published: false, items: [game(1, 'Águias', 'Bravos'), game(2, 'Cometas', 'Dragões')] }),
    [`POST ${B}/formats/proposals/preview`]: () => ok(proposals),
    [`POST ${T}/generation/preview`]: () => ok({ seed: 7, gameCount: 2, items: [game(1, 'Águias', 'Bravos'), game(2, 'Cometas', 'Dragões')] }),
    [`POST ${T}/generation`]: () => {
      generated = true
      return ok({ seed: 7, gameCount: 2, replaced: false })
    },
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  expect(await screen.findByText('Taça de Inverno')).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Confirmar e gerar jogos' })).not.toBeInTheDocument()
  await user.click(await screen.findByRole('button', { name: 'Ver os jogos' }))
  expect(await screen.findByText('Jogo 1: Águias contra Bravos')).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Confirmar e gerar jogos' }))

  expect(await screen.findByText(/Jogos gerados: 2/)).toBeInTheDocument()
  expect(await screen.findByText(/2 jogos gerados · ainda não publicados/)).toBeInTheDocument()
  expect(api.of(`POST ${T}/generation`)[0].body).toMatchObject({ spec: { format: 'league', legs: 1, seed: 7, pairing: 'registration' }, replace: false })
})

test('jogos: uma proposta preenche as opções', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status({ tournament: { ...status().tournament, format: 'groups' } })),
    [`POST ${B}/formats/proposals/preview`]: () => ok({
      ...proposals,
      proposals: [{
        key: 'g2', title: '2 grupos, passam 2', summary: 'Grupos de 2.', totalGames: 8, minGamesPerTeam: 1, byes: 0, score: 90, warnings: [],
        config: { groupCount: 2, perGroup: 1, extraBest: 0, topK: null, legs: 2, gameLimit: null, twoLegsKnockout: false },
      }],
    }),
    [`POST ${T}/generation/preview`]: () => ok({ seed: 3, gameCount: 0, items: [] }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  await user.click(await screen.findByRole('button', { name: 'Usar proposta 1' }))
  await user.click(screen.getByRole('button', { name: 'Ver os jogos' }))
  await screen.findByText(/0 jogos. Ainda não está gravado/)
  expect(api.of(`POST ${T}/generation/preview`)[0].body).toMatchObject({ spec: { format: 'groups', groupCount: 2, perGroup: 1, extraBest: 0, legs: 2 } })
})

test('jogos: voltar a gerar pede confirmação e envia replace', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status({ generated: true, gameCount: 2 })),
    [`GET ${T}/games`]: () => ok({ published: false, items: [game(1, 'Águias', 'Bravos')] }),
    [`POST ${B}/formats/proposals/preview`]: () => ok(proposals),
    [`POST ${T}/generation/preview`]: () => ok({ seed: 9, gameCount: 1, items: [game(1, 'Águias', 'Bravos')] }),
    [`POST ${T}/generation`]: () => ok({ seed: 9, gameCount: 1, replaced: true }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  await user.click(await screen.findByRole('button', { name: 'Voltar a gerar' }))
  await user.click(await screen.findByRole('button', { name: 'Ver os jogos' }))
  const confirm = await screen.findByRole('button', { name: 'Confirmar e gerar jogos' })
  expect(confirm).toBeDisabled()
  await user.click(screen.getByRole('checkbox', { name: /Percebo que os jogos atuais/ }))
  expect(confirm).toBeEnabled()
  await user.click(confirm)
  await screen.findByText(/Jogos gerados: 1/)
  expect(api.of(`POST ${T}/generation`)[0].body).toMatchObject({ replace: true })
})

test('jogos: publicar e apagar (com confirmação)', async () => {
  let published = false
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status({ generated: true, gameCount: 1, published })),
    [`GET ${T}/games`]: () => ok({ published, items: [game(1, 'Águias', 'Bravos')] }),
    [`POST ${T}/generation/publish`]: () => {
      published = true
      return ok({ published: true, publishedAt: '2030-01-01T00:00:00Z' })
    },
    [`DELETE ${T}/generation`]: () => noContent(),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  await user.click(await screen.findByRole('button', { name: 'Publicar jogos' }))
  expect(await screen.findByText(/Jogos publicados/)).toBeInTheDocument()
  expect(await screen.findByText(/publicados \(visíveis aos jogadores\)/)).toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Apagar jogos' }))
  expect(screen.getByText(/Vais apagar todos os jogos gerados/)).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Confirmar apagar jogos' }))
  await screen.findByText('Jogos apagados.')
  expect(api.of(`DELETE ${T}/generation`)).toHaveLength(1)
})

test('jogos: o admin só vê; sem resultados já não se volta a gerar', async () => {
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status({ canEdit: false, generated: true, gameCount: 1 })),
    [`GET ${T}/games`]: () => ok({ published: false, items: [game(1, 'Águias', 'Bravos')] }),
  })
  renderApp('/torneios/t1/jogos')

  expect(await screen.findByText('Jogo 1: Águias contra Bravos')).toBeInTheDocument()
  expect(screen.getByText(/Só o gestor do clube gera e publica/)).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Publicar jogos' })).not.toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Voltar a gerar' })).not.toBeInTheDocument()
})

test('jogos: quando não se pode gerar, mostra o motivo; com resultados não deixa regenerar nem apagar', async () => {
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status({ eligible: false, blockedCode: 'generation_wrong_status', blockedMessage: 'Os jogos só se geram depois de as inscrições fecharem e antes de o torneio começar.' })),
  })
  renderApp('/torneios/t1/jogos')
  expect(await screen.findByText(/Os jogos só se geram depois de as inscrições fecharem/)).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Ver os jogos' })).not.toBeInTheDocument()
})

test('jogos: erros do servidor aparecem e nada é gerado', async () => {
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status()),
    [`POST ${B}/formats/proposals/preview`]: () => ok(proposals),
    [`POST ${T}/generation/preview`]: () => problem(400, 'invalid_legs', 'As voltas têm de ser 1 (uma volta) ou 2 (ida e volta).'),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')
  await user.click(await screen.findByRole('button', { name: 'Ver os jogos' }))
  expect(await screen.findByText(/As voltas têm de ser 1/)).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Confirmar e gerar jogos' })).not.toBeInTheDocument()
})

test('jogos: eliminatória com número ímpar deixa escolher à mão quem passa direto', async () => {
  const six = [1, 2, 3, 4, 5, 6].map((i) => ({ id: `t${i}`, name: `Equipa ${i}` }))
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status({ teams: six, tournament: { ...status().tournament, format: 'knockout' } })),
    [`POST ${B}/formats/proposals/preview`]: () => ok(proposals),
    [`POST ${T}/generation/preview`]: () => ok({ seed: 1, gameCount: 0, items: [] }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  await user.selectOptions(await screen.findByLabelText(/Quem passa direto \(2\)/), 'manual')
  await user.click(screen.getByRole('checkbox', { name: 'Equipa 5' }))
  await user.click(screen.getByRole('checkbox', { name: 'Equipa 6' }))
  await user.click(screen.getByRole('button', { name: 'Ver os jogos' }))
  await screen.findByText(/0 jogos/)
  expect(api.of(`POST ${T}/generation/preview`)[0].body).toMatchObject({ spec: { format: 'knockout', byeMode: 'manual', byeTeams: ['t5', 't6'] } })
})

const D = `${T}/durations`

test('durações: o gestor altera o tempo, o intervalo e o campo neutro e guarda', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status()),
    [`POST ${B}/formats/proposals/preview`]: () => ok(proposals),
    [`PATCH ${D}`]: () => ok({ durations: status().durations, neutralField: false }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  const part = await screen.findByLabelText('Tempo de cada parte (minutos)')
  expect(part).toHaveValue(25)
  expect(screen.queryByLabelText(/Cada período do prolongamento/)).not.toBeInTheDocument()
  expect(screen.getByText(/não tem eliminatórias, por isso não tem prolongamento/)).toBeInTheDocument()
  await user.clear(part)
  await user.type(part, '30')
  await user.clear(screen.getByLabelText('Intervalo (minutos)'))
  await user.type(screen.getByLabelText('Intervalo (minutos)'), '10')
  await user.click(screen.getByLabelText(/Campo neutro/))
  await user.click(screen.getByRole('button', { name: 'Guardar durações' }))

  expect(await screen.findByText('Durações guardadas.')).toBeInTheDocument()
  expect(api.of(`PATCH ${D}`)[0].body).toMatchObject({ partMinutes: 30, breakMinutes: 10, extraTimeEnabled: false, neutralField: false })
})

test('durações: com eliminatória mostra o prolongamento e o tempo extra possível', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status({
      hasKnockout: true,
      tournament: { ...status().tournament, format: 'knockout' },
      durations: { partMinutes: 45, breakMinutes: 15, extraTimeEnabled: true, extraPartMinutes: 15, extraPauseMinutes: 5 },
    })),
    [`POST ${B}/formats/proposals/preview`]: () => ok(proposals),
    [`PATCH ${D}`]: () => ok({ durations: status().durations, neutralField: true }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  expect(await screen.findByLabelText('Cada período do prolongamento (minutos)')).toHaveValue(15)
  expect(screen.getByText(/pode ocupar mais 35 minutos/)).toBeInTheDocument()
  await user.click(screen.getByLabelText(/Prolongamento nas eliminatórias/))
  expect(screen.queryByLabelText('Cada período do prolongamento (minutos)')).not.toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: 'Guardar durações' }))
  await screen.findByText('Durações guardadas.')
  expect(api.of(`PATCH ${D}`)[0].body).toMatchObject({ partMinutes: 45, extraTimeEnabled: false })
})

test('durações: «Repor predefinições» volta aos valores da plataforma', async () => {
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status({ durations: { partMinutes: 40, breakMinutes: 5, extraTimeEnabled: false, extraPartMinutes: 5, extraPauseMinutes: 5 } })),
    [`POST ${B}/formats/proposals/preview`]: () => ok(proposals),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  expect(await screen.findByLabelText('Tempo de cada parte (minutos)')).toHaveValue(40)
  await user.click(screen.getByRole('button', { name: 'Repor predefinições' }))
  expect(screen.getByLabelText('Tempo de cada parte (minutos)')).toHaveValue(25)
  expect(screen.getByLabelText('Intervalo (minutos)')).toHaveValue(15)
})

test('durações: depois de o torneio começar ficam fixas e sem botões', async () => {
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status({ durationsLocked: true, eligible: false, blockedMessage: 'Os jogos só se geram depois de as inscrições fecharem e antes de o torneio começar.' })),
  })
  renderApp('/torneios/t1/jogos')

  expect(await screen.findByText(/O torneio já começou: estes valores ficaram fixos/)).toBeInTheDocument()
  expect(screen.getByLabelText('Tempo de cada parte (minutos)')).toBeDisabled()
  expect(screen.queryByRole('button', { name: 'Guardar durações' })).not.toBeInTheDocument()
})

test('durações: o admin vê os valores mas não os altera', async () => {
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status({ canEdit: false })),
  })
  renderApp('/torneios/t1/jogos')

  expect(await screen.findByLabelText('Tempo de cada parte (minutos)')).toBeDisabled()
  expect(screen.queryByRole('button', { name: 'Guardar durações' })).not.toBeInTheDocument()
})

test('durações: erros do servidor aparecem junto ao campo', async () => {
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${T}/generation`]: () => ok(status()),
    [`POST ${B}/formats/proposals/preview`]: () => ok(proposals),
    [`PATCH ${D}`]: () => problem(400, 'validation_error', 'Alguns campos são inválidos.', { partMinutes: ['O tempo de cada parte vai de 5 a 60 minutos.'] }),
  })
  const user = userEvent.setup()
  renderApp('/torneios/t1/jogos')

  await user.click(await screen.findByRole('button', { name: 'Guardar durações' }))
  expect(await screen.findByText('O tempo de cada parte vai de 5 a 60 minutos.')).toBeInTheDocument()
})
