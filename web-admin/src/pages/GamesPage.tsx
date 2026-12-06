import { useEffect, useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { AppShell } from '@/components/AppShell'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { DurationsCard } from '@/components/DurationsCard'
import { StandingsCard } from '@/components/StandingsCard'
import { WithdrawalsCard } from '@/components/WithdrawalsCard'
import {
  admin, advanceLabels, bracketSize, formatDate, gameSide, groupSizes, LEG_LABEL, PROPOSAL_FORMAT_LABEL, validGroupCounts,
  type GamesPreviewResult, type GeneratedGameItem, type GenerationSpec, type GenerationStatus, type ProposalItem, type ProposalsInput,
} from '@/lib/admin'
import { errorMessage } from '@/lib/api'

const SELECT_CLASS = 'h-9 rounded-md border border-border bg-transparent px-3 text-sm'

interface Cfg {
  groupCount: string
  perGroup: string
  extraBest: string
  topK: string
  legs: '1' | '2'
  gameLimit: string
  thirdPlace: boolean
  twoLegsKnockout: boolean
  byeMode: 'registration' | 'random' | 'manual'
  byeTeams: string[]
  hosting: 'manual' | 'draw'
  pairing: 'registration' | 'random'
  distribution: 'draw' | 'manual'
  groupOf: Record<string, number>
}

const DEFAULT_CFG: Cfg = {
  groupCount: '2', perGroup: '2', extraBest: '0', topK: '4', legs: '1', gameLimit: '', thirdPlace: false, twoLegsKnockout: false,
  byeMode: 'registration', byeTeams: [], hosting: 'manual', pairing: 'registration', distribution: 'draw', groupOf: {},
}

const num = (v: string) => (v.trim() === '' ? undefined : Number(v))

function toSpec(format: ProposalsInput['format'], c: Cfg, teams: { id: string }[], seed?: number): GenerationSpec {
  const spec: GenerationSpec = { format, seed }
  const knockout = format !== 'league'
  if (format === 'league' || format === 'league_knockout') {
    spec.legs = Number(c.legs)
    if (c.gameLimit) spec.gameLimit = Number(c.gameLimit)
  }

  if (format === 'groups') {
    spec.legs = Number(c.legs)
    spec.perGroup = num(c.perGroup)
    spec.extraBest = num(c.extraBest) ?? 0
    if (c.distribution === 'manual') {
      const count = num(c.groupCount) ?? 0
      spec.manualGroups = Array.from({ length: count }, (_, g) => teams.filter((t) => (c.groupOf[t.id] ?? 0) === g).map((t) => t.id))
    } else {
      spec.groupCount = num(c.groupCount)
    }
  }

  if (format === 'league_knockout') spec.topK = num(c.topK)
  if (knockout) {
    spec.thirdPlace = c.thirdPlace
    spec.twoLegsKnockout = c.twoLegsKnockout
    spec.byeMode = c.byeMode
    if (c.byeMode === 'manual') spec.byeTeams = c.byeTeams
    spec.hosting = c.hosting
  }

  if (format === 'knockout' || format === 'league') spec.pairing = c.pairing
  return spec
}

function GameList({ items, showStatus = false }: { items: GeneratedGameItem[]; showStatus?: boolean }) {
  const sections: { key: string; title: string; games: GeneratedGameItem[] }[] = []
  for (const g of items) {
    const title = `${g.groupName ? `${g.groupName} · ` : ''}${g.roundLabel ?? `Ronda ${g.roundNumber}`}`
    const last = sections[sections.length - 1]
    if (last && last.title === title) last.games.push(g)
    else sections.push({ key: `${title}-${g.matchNumber}`, title, games: [g] })
  }

  return (
    <div className="flex flex-col gap-3">
      {sections.map((s) => (
        <section key={s.key} aria-label={s.title} className="flex flex-col gap-1">
          <h4 className="text-sm font-medium">{s.title}</h4>
          <ul className="flex flex-col gap-1 text-sm">
            {s.games.map((g) => (
              <li key={g.matchNumber}>
                Jogo {g.matchNumber}: {gameSide(g.home, g.homeSource)} contra {gameSide(g.away, g.awaySource)}
                {g.leg > 0 && ` (${LEG_LABEL[g.leg]}${g.tieNumber ? `, confronto ${g.tieNumber}` : ''})`}
                {showStatus && g.annulled && ' · Anulado'}
                {showStatus && !g.annulled && g.decidedAdministratively && ` · Decidido administrativamente (${g.homeGoals ?? 0}–${g.awayGoals ?? 0})`}
                {showStatus && g.scheduledAt && ` · ${formatDate(g.scheduledAt)}`}
                {showStatus && g.fieldName && ` · ${g.fieldName}`}
              </li>
            ))}
          </ul>
        </section>
      ))}
    </div>
  )
}

/** 14f-2: o gestor escolhe a estrutura, vê os jogos que sairiam e gera-os; depois publica-os. O admin só vê. */
export default function GamesPage() {
  const { id = '' } = useParams()
  const [status, setStatus] = useState<GenerationStatus | null>(null)
  const [games, setGames] = useState<GeneratedGameItem[]>([])
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [editing, setEditing] = useState(false)
  const [proposals, setProposals] = useState<ProposalItem[] | null>(null)
  const [cfg, setCfg] = useState<Cfg>(DEFAULT_CFG)
  const [seed, setSeed] = useState<number | undefined>(undefined)
  const [preview, setPreview] = useState<GamesPreviewResult | null>(null)
  const [understood, setUnderstood] = useState(false)
  const [deleting, setDeleting] = useState(false)

  const [reloadKey, setReloadKey] = useState(0)
  const reload = () => setReloadKey((k) => k + 1)

  useEffect(() => {
    let stale = false
    admin
      .generationStatus(id)
      .then(async (s) => {
        const items = s.generated ? (await admin.generatedGames(id)).items : []
        if (stale) return
        setStatus(s)
        setGames(items)
        setError(null)
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [id, reloadKey])

  const format = status?.tournament.format
  const teams = status?.teams ?? []
  const showSetup = !!status && status.canEdit && status.eligible && (!status.generated || editing)

  useEffect(() => {
    if (!showSetup || !format) return
    let stale = false
    admin
      .previewProposals({ teamCount: teams.length, format })
      .then((r) => {
        if (!stale) setProposals(r.proposals)
      })
      .catch(() => {
        if (!stale) setProposals([])
      })
    return () => {
      stale = true
    }
  }, [showSetup, format, teams.length])

  function change(patch: Partial<Cfg>) {
    setCfg((c) => ({ ...c, ...patch }))
    setPreview(null)
  }

  function pickProposal(p: ProposalItem) {
    change({
      groupCount: p.config.groupCount?.toString() ?? cfg.groupCount,
      perGroup: p.config.perGroup?.toString() ?? cfg.perGroup,
      extraBest: (p.config.extraBest ?? 0).toString(),
      topK: p.config.topK?.toString() ?? cfg.topK,
      legs: p.config.legs === 2 ? '2' : '1',
      gameLimit: p.config.gameLimit?.toString() ?? '',
      twoLegsKnockout: p.config.twoLegsKnockout,
      byeMode: 'registration',
      byeTeams: [],
      distribution: 'draw',
    })
  }

  const groupCount = Number(cfg.groupCount) || 0
  const qualified =
    format === 'groups' ? (Number(cfg.perGroup) || 0) * groupCount + (Number(cfg.extraBest) || 0)
      : format === 'league_knockout' ? Number(cfg.topK) || 0
        : format === 'knockout' ? teams.length : 0
  const byesNeeded = qualified >= 2 ? bracketSize(qualified) - qualified : 0
  const byeOptions: { value: string; label: string }[] =
    format === 'knockout'
      ? teams.map((t) => ({ value: t.id, label: t.name }))
      : advanceLabels(format ?? 'league', groupCount, Number(cfg.perGroup) || 0, Number(cfg.extraBest) || 0, Number(cfg.topK) || 0).map((l) => ({ value: l, label: l }))

  async function showGames() {
    if (!format) return
    setBusy(true)
    setError(null)
    setNotice(null)
    try {
      const r = await admin.previewGames(id, toSpec(format, cfg, teams, seed))
      setSeed(r.seed)
      setPreview(r)
    } catch (e) {
      setPreview(null)
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  async function drawAgain() {
    setSeed(undefined)
    setPreview(null)
    if (!format) return
    setBusy(true)
    setError(null)
    try {
      const r = await admin.previewGames(id, toSpec(format, cfg, teams, undefined))
      setSeed(r.seed)
      setPreview(r)
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  async function confirm() {
    if (!format || !preview) return
    setBusy(true)
    setError(null)
    try {
      const r = await admin.generateGames(id, toSpec(format, cfg, teams, preview.seed), !!status?.generated)
      setNotice(`Jogos gerados: ${r.gameCount}. Ainda só tu e os admins os veem; carrega em «Publicar jogos» quando estiverem prontos.`)
      setEditing(false)
      setPreview(null)
      setUnderstood(false)
      reload()
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  async function publish() {
    setBusy(true)
    setError(null)
    try {
      await admin.publishGames(id)
      setNotice('Jogos publicados: os jogadores já os veem.')
      reload()
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  async function remove() {
    setBusy(true)
    setError(null)
    try {
      await admin.deleteGames(id)
      setNotice('Jogos apagados.')
      setDeleting(false)
      reload()
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  const needsConfirmation = !!status?.generated
  const canConfirm = !!preview && (!needsConfirmation || understood)

  return (
    <AppShell>
      <h1 className="text-2xl font-semibold">Jogos do torneio</h1>
      <Link className="text-sm underline" to="/rascunhos">← Torneios</Link>
      {error && <Alert>{error}</Alert>}
      {notice && <Alert kind="success">{notice}</Alert>}
      {!status && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}

      {status && (
        <>
          <Card>
            <h2 className="text-lg font-semibold">{status.tournament.name}</h2>
            <p className="text-sm text-muted-foreground">
              {PROPOSAL_FORMAT_LABEL[status.tournament.format]} · {teams.length} equipas confirmadas (mínimo {status.tournament.minTeams})
            </p>
            {!status.generated && !status.eligible && status.blockedMessage && <p className="mt-2 text-sm">{status.blockedMessage}</p>}
            {!status.canEdit && <p className="mt-2 text-sm text-muted-foreground">Só o gestor do clube gera e publica os jogos.</p>}
            {status.tournament.status === 'registration_closed' && !status.published && (
              <p className="mt-2 text-sm">O torneio só passa a «A decorrer» quando os jogos estiverem gerados e publicados.</p>
            )}
          </Card>

          <DurationsCard key={`${id}-${status.durationsLocked}`} id={id} status={status} onSaved={reload} />

          {(status.tournament.status === 'registration_closed' || status.tournament.status === 'ongoing') && (
            <WithdrawalsCard id={id} games={games} onChanged={reload} />
          )}

          {status.generated && ['league', 'groups', 'league_knockout'].includes(status.tournament.format) && <StandingsCard id={id} />}

          {status.generated && (
            <Card>
              <section aria-label="Jogos gerados" className="flex flex-col gap-3">
                <h3 className="font-medium">
                  {status.gameCount} jogos gerados · {status.published ? 'publicados (visíveis aos jogadores)' : 'ainda não publicados (só gestor e admins veem)'}
                </h3>
                {status.hasResults && <Alert kind="info">Já há jogos com resultado: já não se pode voltar a gerar nem apagar.</Alert>}
                {status.canEdit && (
                  <div className="flex flex-wrap gap-2">
                    {!status.published && <Button disabled={busy} onClick={() => void publish()}>Publicar jogos</Button>}
                    {!status.hasResults && status.eligible && !editing && (
                      <Button variant="outline" disabled={busy} onClick={() => setEditing(true)}>Voltar a gerar</Button>
                    )}
                    {!status.hasResults && !deleting && <Button variant="outline" onClick={() => setDeleting(true)}>Apagar jogos</Button>}
                  </div>
                )}
                {deleting && (
                  <div className="flex flex-col gap-2">
                    <Alert>
                      Vais apagar todos os jogos gerados, com as horas e os campos já definidos.
                      {status.published && ' Os jogadores deixam de os ver.'}
                    </Alert>
                    <div className="flex gap-2">
                      <Button disabled={busy} onClick={() => void remove()}>Confirmar apagar jogos</Button>
                      <Button variant="outline" onClick={() => setDeleting(false)}>Voltar</Button>
                    </div>
                  </div>
                )}
                <GameList items={games} showStatus />
              </section>
            </Card>
          )}

          {showSetup && format && (
            <Card>
              <section aria-label="Gerar jogos" className="flex flex-col gap-4">
                <h3 className="font-medium">{status.generated ? 'Voltar a gerar os jogos' : 'Gerar os jogos'}</h3>

                {proposals && proposals.length > 0 && (
                  <div className="flex flex-col gap-2" aria-label="Propostas">
                    <span className="text-sm font-medium">Propostas</span>
                    {proposals.map((p, i) => (
                      <div key={p.key} className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border p-2 text-sm">
                        <div>
                          <p className="font-medium">{p.title}</p>
                          <p className="text-muted-foreground">{p.summary} {p.totalGames} jogos.</p>
                        </div>
                        <Button type="button" size="sm" variant="outline" aria-label={`Usar proposta ${i + 1}`} onClick={() => pickProposal(p)}>Usar</Button>
                      </div>
                    ))}
                  </div>
                )}

                {(format === 'league' || format === 'league_knockout' || format === 'groups') && (
                  <div className="flex flex-col gap-1">
                    <label htmlFor="gLegs" className="text-sm font-medium">{format === 'groups' ? 'Voltas em cada grupo' : 'Voltas da liga'}</label>
                    <select id="gLegs" className={SELECT_CLASS} value={cfg.legs} onChange={(e) => change({ legs: e.target.value as Cfg['legs'] })}>
                      <option value="1">Uma volta</option>
                      <option value="2">Ida e volta</option>
                    </select>
                  </div>
                )}
                {(format === 'league' || format === 'league_knockout') && (
                  <Field label="Limite de jogos por equipa (vazio = todos contra todos)" type="number" min={1} value={cfg.gameLimit} onChange={(e) => change({ gameLimit: e.target.value })} />
                )}

                {format === 'groups' && (
                  <>
                    <Field label="Número de grupos" type="number" min={1} max={validGroupCounts(teams.length).length || 1} value={cfg.groupCount} onChange={(e) => change({ groupCount: e.target.value })} />
                    <Field label="Equipas que passam de cada grupo" type="number" min={1} value={cfg.perGroup} onChange={(e) => change({ perGroup: e.target.value })} />
                    <Field label="Melhores do lugar seguinte" type="number" min={0} value={cfg.extraBest} onChange={(e) => change({ extraBest: e.target.value })} />
                    <div className="flex flex-col gap-1">
                      <label htmlFor="gDistribution" className="text-sm font-medium">Distribuição pelos grupos</label>
                      <select id="gDistribution" className={SELECT_CLASS} value={cfg.distribution} onChange={(e) => change({ distribution: e.target.value as Cfg['distribution'] })}>
                        <option value="draw">Sorteio</option>
                        <option value="manual">À mão</option>
                      </select>
                    </div>
                    {cfg.distribution === 'manual' && (
                      <div className="flex flex-col gap-2" aria-label="Grupos à mão">
                        <p className="text-xs text-muted-foreground">Tamanhos esperados: {groupSizes(teams.length, groupCount).join(' / ')}.</p>
                        {teams.map((t) => (
                          <div key={t.id} className="flex items-center gap-2 text-sm">
                            <label htmlFor={`g-${t.id}`} className="w-48 truncate">{t.name}</label>
                            <select
                              id={`g-${t.id}`}
                              className={SELECT_CLASS}
                              value={cfg.groupOf[t.id] ?? 0}
                              onChange={(e) => change({ groupOf: { ...cfg.groupOf, [t.id]: Number(e.target.value) } })}
                            >
                              {Array.from({ length: groupCount }, (_, g) => (
                                <option key={g} value={g}>Grupo {String.fromCharCode(65 + g)}</option>
                              ))}
                            </select>
                          </div>
                        ))}
                      </div>
                    )}
                  </>
                )}

                {format === 'league_knockout' && (
                  <Field label="Quantas equipas passam para a eliminatória" type="number" min={2} value={cfg.topK} onChange={(e) => change({ topK: e.target.value })} />
                )}

                {(format === 'knockout' || format === 'league') && (
                  <div className="flex flex-col gap-1">
                    <label htmlFor="gPairing" className="text-sm font-medium">{format === 'knockout' ? 'Emparelhamento' : 'Ordem das equipas'}</label>
                    <select id="gPairing" className={SELECT_CLASS} value={cfg.pairing} onChange={(e) => change({ pairing: e.target.value as Cfg['pairing'] })}>
                      <option value="registration">Ordem de inscrição</option>
                      <option value="random">Sorteio</option>
                    </select>
                  </div>
                )}

                {format !== 'league' && (
                  <>
                    <label className="flex items-center gap-2 text-sm">
                      <input type="checkbox" checked={cfg.thirdPlace} onChange={(e) => change({ thirdPlace: e.target.checked })} />
                      Jogo do 3.º e 4.º lugar
                    </label>
                    <label className="flex items-center gap-2 text-sm">
                      <input type="checkbox" checked={cfg.twoLegsKnockout} onChange={(e) => change({ twoLegsKnockout: e.target.checked })} />
                      Eliminatória em ida e volta (menos a final)
                    </label>
                    {cfg.twoLegsKnockout && (
                      <div className="flex flex-col gap-1">
                        <label htmlFor="gHosting" className="text-sm font-medium">Quem recebe a 1.ª mão</label>
                        <select id="gHosting" className={SELECT_CLASS} value={cfg.hosting} onChange={(e) => change({ hosting: e.target.value as Cfg['hosting'] })}>
                          <option value="manual">A 1.ª equipa de cada confronto</option>
                          <option value="draw">Sorteio equilibrado</option>
                        </select>
                      </div>
                    )}
                    {byesNeeded > 0 && (
                      <div className="flex flex-col gap-1">
                        <label htmlFor="gBye" className="text-sm font-medium">Quem passa direto ({byesNeeded})</label>
                        <select id="gBye" className={SELECT_CLASS} value={cfg.byeMode} onChange={(e) => change({ byeMode: e.target.value as Cfg['byeMode'], byeTeams: [] })}>
                          <option value="registration">{format === 'knockout' ? 'Ordem de inscrição' : 'Os melhores classificados'}</option>
                          <option value="random">Ao acaso</option>
                          <option value="manual">À mão</option>
                        </select>
                        {cfg.byeMode === 'manual' && (
                          <fieldset className="flex flex-col gap-1 pt-1" aria-label="Quem passa direto à mão">
                            {byeOptions.map((o) => (
                              <label key={o.value} className="flex items-center gap-2 text-sm">
                                <input
                                  type="checkbox"
                                  checked={cfg.byeTeams.includes(o.value)}
                                  onChange={(e) => change({ byeTeams: e.target.checked ? [...cfg.byeTeams, o.value] : cfg.byeTeams.filter((x) => x !== o.value) })}
                                />
                                {o.label}
                              </label>
                            ))}
                          </fieldset>
                        )}
                      </div>
                    )}
                  </>
                )}

                <div className="flex flex-wrap gap-2">
                  <Button type="button" variant="outline" disabled={busy} onClick={() => void showGames()}>Ver os jogos</Button>
                  {preview && <Button type="button" variant="outline" disabled={busy} onClick={() => void drawAgain()}>Sortear de novo</Button>}
                  {status.generated && <Button type="button" variant="outline" onClick={() => { setEditing(false); setPreview(null) }}>Cancelar</Button>}
                </div>

                {preview && (
                  <div className="flex flex-col gap-3" aria-label="Pré-visualização dos jogos">
                    <p className="text-sm">{preview.gameCount} jogos. Ainda não está gravado.</p>
                    <GameList items={preview.items} />
                    {needsConfirmation && (
                      <label className="flex items-start gap-2 text-sm">
                        <input type="checkbox" checked={understood} onChange={(e) => setUnderstood(e.target.checked)} />
                        <span>
                          Percebo que os jogos atuais, com as horas e os campos já definidos, serão apagados e substituídos
                          {status.published ? ' (e os jogadores passam a ver os novos)' : ''}.
                        </span>
                      </label>
                    )}
                    <div>
                      <Button disabled={busy || !canConfirm} onClick={() => void confirm()}>Confirmar e gerar jogos</Button>
                    </div>
                  </div>
                )}
              </section>
            </Card>
          )}
        </>
      )}
    </AppShell>
  )
}
