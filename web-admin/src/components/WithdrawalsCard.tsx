import { useEffect, useState } from 'react'
import { TeamMembers } from '@/components/TeamMembers'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, changeText, gameSide, type GeneratedGameItem, type TournamentTeam, type WithdrawalResult } from '@/lib/admin'
import { errorMessage } from '@/lib/api'

const SELECT_CLASS = 'h-9 rounded-md border border-border bg-transparent px-3 text-sm'

const CONTEST_TEXT = {
  pending: 'à espera de decisão dos administradores',
  proposed: 'à espera de decisão dos administradores',
  accepted: 'aceite (a equipa fica fora do torneio e é reembolsada)',
  rejected: 'rejeitada',
} as const

const KIND_TEXT = { voluntary: 'A equipa pediu para sair', manager: 'Retirada pelo gestor', excluded: 'Excluída por violar as regras' } as const

type Action = 'annul' | 'restore' | 'decide' | 'slot'

function gameLabel(g: GeneratedGameItem): string {
  const state = g.annulled ? ' · anulado' : g.decidedAdministratively ? ' · decidido administrativamente' : g.status === 'finished' ? ' · terminado' : ''
  return `Jogo ${g.matchNumber}: ${gameSide(g.home, g.homeSource)} contra ${gameSide(g.away, g.awaySource)}${state}`
}

/** 14i: retirar equipas e mexer nos jogos à mão (anular, repor, decidir o vencedor, pôr uma equipa num lugar). Só o gestor altera. */
export function WithdrawalsCard({ id, games, onChanged }: { id: string; games: GeneratedGameItem[]; onChanged: () => void }) {
  const [open, setOpen] = useState(false)
  const [teams, setTeams] = useState<TournamentTeam[]>([])
  const [canEdit, setCanEdit] = useState(false)
  const [loaded, setLoaded] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [reloadKey, setReloadKey] = useState(0)

  const [picked, setPicked] = useState<TournamentTeam | null>(null)
  const [kind, setKind] = useState<'voluntary' | 'manager' | 'excluded'>('voluntary')
  const [reason, setReason] = useState('')
  const [rule, setRule] = useState('')
  const [undoSeconds, setUndoSeconds] = useState(30)
  const [result, setResult] = useState<WithdrawalResult | null>(null)

  const [gameId, setGameId] = useState('')
  const [action, setAction] = useState<Action | null>(null)
  const [gReason, setGReason] = useState('')
  const [winner, setWinner] = useState('')
  const [side, setSide] = useState<'home' | 'away'>('home')
  const [slotTeam, setSlotTeam] = useState('')

  useEffect(() => {
    if (!open) return undefined
    let stale = false
    admin
      .tournamentTeams(id)
      .then((r) => {
        if (stale) return
        setTeams(r.items)
        setCanEdit(r.canEdit)
        if (r.undoSeconds) setUndoSeconds(r.undoSeconds)
        setLoaded(true)
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [id, open, reloadKey])

  // O botão «Desfazer exclusão» desaparece sozinho quando acaba a janela.
  useEffect(() => {
    const left = Math.max(0, ...teams.map((t) => t.undoSecondsLeft ?? 0))
    if (!open || left <= 0) return undefined
    const timer = setTimeout(() => setReloadKey((k) => k + 1), (left + 1) * 1000)
    return () => clearTimeout(timer)
  }, [teams, open])

  const real = games.filter((g) => g.id)
  const game = real.find((g) => g.id === gameId) ?? null
  const active = teams.filter((t) => !t.withdrawn)
  const canAnnul = !!game && !game.annulled
  const canRestore = !!game && !!game.annulled && !game.decidedAdministratively
  const canDecide = !!game && !game.annulled && !!game.home && !!game.away && (game.status === 'scheduled' || game.status === 'postponed')
  const canSlot = !!game && !game.annulled && game.status === 'scheduled' && !!(game.homeSource || game.awaySource)

  function reloadAll() {
    setReloadKey((k) => k + 1)
    onChanged()
  }

  function clearTeamForm() {
    setPicked(null)
    setResult(null)
    setReason('')
    setRule('')
    setKind('voluntary')
  }

  function clearGameForm() {
    setAction(null)
    setGReason('')
    setWinner('')
    setSlotTeam('')
  }

  async function withdraw(preview: boolean) {
    if (!picked) return
    setBusy(true)
    setError(null)
    setNotice(null)
    try {
      const r = await admin.withdrawTeam(id, picked.id, kind === 'excluded' ? { kind, reason, preview, rule } : { kind, reason, preview })
      if (preview) {
        setResult(r)
      } else {
        setNotice(kind === 'excluded'
          ? `${picked.name} foi excluída. Tens ${undoSeconds} segundos para desfazer; só depois é que os jogadores são avisados.`
          : `${picked.name} saiu do torneio.`)
        clearTeamForm()
        reloadAll()
      }
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  async function undo(t: TournamentTeam) {
    setBusy(true)
    setError(null)
    setNotice(null)
    try {
      await admin.undoExclusion(id, t.id)
      setNotice(`A exclusão de ${t.name} foi desfeita. Ninguém foi avisado.`)
      reloadAll()
    } catch (e) {
      setError(errorMessage(e))
      setReloadKey((k) => k + 1)
    } finally {
      setBusy(false)
    }
  }

  async function runGame() {
    if (!game?.id || !action) return
    setBusy(true)
    setError(null)
    setNotice(null)
    try {
      if (action === 'annul') await admin.annulGame(id, game.id, gReason)
      else if (action === 'restore') await admin.restoreGame(id, game.id)
      else if (action === 'decide') await admin.decideGame(id, game.id, winner, gReason)
      else await admin.setGameTeam(id, game.id, side, slotTeam)
      setNotice('Feito.')
      clearGameForm()
      setGameId('')
      reloadAll()
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  const gameReady =
    action === 'restore' ||
    (action === 'annul' && gReason.trim() !== '') ||
    (action === 'decide' && gReason.trim() !== '' && winner !== '') ||
    (action === 'slot' && slotTeam !== '')

  return (
    <Card>
      <section aria-label="Equipas e jogos especiais" className="flex flex-col gap-3">
        <h3 className="font-medium">Equipas que saem e jogos especiais</h3>
        {!open && (
          <div>
            <Button variant="outline" onClick={() => setOpen(true)}>Gerir equipas e jogos</Button>
          </div>
        )}
        {open && (
          <>
            {error && <Alert>{error}</Alert>}
            {notice && <Alert kind="success">{notice}</Alert>}
            {!loaded && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
            {loaded && (
              <>
                {!canEdit && <p className="text-sm text-muted-foreground">Só o gestor do clube pode alterar, e só com as inscrições fechadas ou com o torneio a decorrer.</p>}
                <ul className="flex flex-col gap-1 text-sm" aria-label="Equipas">
                  {teams.map((t) => (
                    <li key={t.id} className="flex flex-wrap items-center gap-2">
                      <span className={t.withdrawn ? 'text-muted-foreground line-through' : ''}>{t.name}</span>
                      {t.withdrawn && t.withdrawnKind && (
                        <span className="text-xs text-muted-foreground">
                          Saiu — {KIND_TEXT[t.withdrawnKind]}: {t.withdrawnReason}
                          {t.excludedRule ? ` (regra: ${t.excludedRule})` : ''}
                        </span>
                      )}
                      {t.contest && (
                        <span className="text-xs text-muted-foreground">
                          Contestação: {CONTEST_TEXT[t.contest.status]}
                          {t.contest.decisionNote ? ` — «${t.contest.decisionNote}»` : ''}
                        </span>
                      )}
                      {canEdit && t.withdrawnKind === 'excluded' && !!t.undoSecondsLeft && (
                        <Button size="sm" variant="outline" disabled={busy} aria-label={`Desfazer exclusão de ${t.name}`} onClick={() => void undo(t)}>
                          Desfazer exclusão
                        </Button>
                      )}
                      <TeamMembers tournamentId={id} teamId={t.id} teamName={t.name} />
                      {canEdit && !t.withdrawn && (
                        <Button size="sm" variant="outline" aria-label={`Retirar ${t.name}`} onClick={() => { clearTeamForm(); setPicked(t) }}>Retirar</Button>
                      )}
                    </li>
                  ))}
                </ul>

                {picked && (
                  <div className="flex flex-col gap-2 rounded-md border border-border p-3" aria-label={`Retirar ${picked.name}`}>
                    <p className="text-sm font-medium">Retirar {picked.name}</p>
                    <div className="flex flex-col gap-1">
                      <label htmlFor="wKind" className="text-sm font-medium">Porquê sai</label>
                      <select id="wKind" className={SELECT_CLASS} value={kind} onChange={(e) => { setKind(e.target.value as 'voluntary' | 'manager' | 'excluded'); setResult(null) }}>
                        <option value="voluntary">{KIND_TEXT.voluntary} (sem reembolso)</option>
                        <option value="manager">{KIND_TEXT.manager} (por incumprimento)</option>
                        <option value="excluded">{KIND_TEXT.excluded}</option>
                      </select>
                    </div>
                    {kind === 'excluded' && (
                      <>
                        <Alert kind="info">
                          Os jogadores da equipa só são avisados (push, app e email) passados {undoSeconds} segundos; até lá podes desfazer. Depois disso só por contestação.
                        </Alert>
                        <Field label="Regra violada (opcional)" maxLength={200} value={rule} onChange={(e) => setRule(e.target.value)} />
                      </>
                    )}
                    {(kind === 'manager' || kind === 'excluded') && (
                      <Alert kind="info">
                        Se o motivo não for válido, a equipa tem direito a reembolso e és tu que tens de a reembolsar.
                      </Alert>
                    )}
                    <Field label="Motivo" maxLength={500} value={reason} onChange={(e) => { setReason(e.target.value); setResult(null) }} />
                    <div className="flex flex-wrap gap-2">
                      <Button variant="outline" disabled={busy || reason.trim() === ''} onClick={() => void withdraw(true)}>Ver o que muda</Button>
                      <Button variant="outline" onClick={clearTeamForm}>Cancelar</Button>
                    </div>
                    {result && (
                      <div className="flex flex-col gap-2" aria-label="O que muda">
                        {result.plan.changes.length === 0 && result.plan.fills.length === 0 && <p className="text-sm">Nenhum jogo muda.</p>}
                        <ul className="flex flex-col gap-1 text-sm">
                          {result.plan.changes.map((c) => <li key={c.gameId}>{changeText(c)}</li>)}
                          {result.plan.fills.map((f) => (
                            <li key={`${f.gameId}-${f.side}`}>Jogo {f.matchNumber}: {f.teamName} passa a ocupar o lugar de {f.side === 'home' ? 'casa' : 'fora'}</li>
                          ))}
                          {result.plan.notes.map((n) => <li key={n} className="text-muted-foreground">{n}</li>)}
                        </ul>
                        {result.refundNotice && <Alert kind="info">{result.refundNotice}</Alert>}
                        <div>
                          <Button disabled={busy} onClick={() => void withdraw(false)}>Confirmar saída de {picked.name}</Button>
                        </div>
                      </div>
                    )}
                  </div>
                )}

                {canEdit && real.length > 0 && (
                  <div className="flex flex-col gap-2" aria-label="Alterações ao jogo">
                    <div className="flex flex-col gap-1">
                      <label htmlFor="wGame" className="text-sm font-medium">Alterar um jogo</label>
                      <select id="wGame" className={SELECT_CLASS} value={gameId} onChange={(e) => { setGameId(e.target.value); clearGameForm() }}>
                        <option value="">Escolhe um jogo</option>
                        {real.map((g) => <option key={g.id} value={g.id}>{gameLabel(g)}</option>)}
                      </select>
                    </div>
                    {game && (
                      <div className="flex flex-wrap gap-2">
                        {canAnnul && <Button size="sm" variant="outline" onClick={() => { clearGameForm(); setAction('annul') }}>Anular jogo</Button>}
                        {canRestore && <Button size="sm" variant="outline" onClick={() => { clearGameForm(); setAction('restore') }}>Repor jogo</Button>}
                        {canDecide && <Button size="sm" variant="outline" onClick={() => { clearGameForm(); setAction('decide') }}>Decidir vencedor</Button>}
                        {canSlot && <Button size="sm" variant="outline" onClick={() => { clearGameForm(); setAction('slot') }}>Pôr equipa num lugar</Button>}
                        {!canAnnul && !canRestore && !canDecide && !canSlot && <p className="text-sm text-muted-foreground">Este jogo não tem alterações possíveis.</p>}
                      </div>
                    )}
                    {game && action === 'annul' && (
                      <p className="text-sm">O resultado deste jogo deixa de contar (na classificação e nos marcadores).</p>
                    )}
                    {game && action === 'decide' && (
                      <div className="flex flex-col gap-1">
                        <label htmlFor="wWinner" className="text-sm font-medium">Equipa vencedora</label>
                        <select id="wWinner" className={SELECT_CLASS} value={winner} onChange={(e) => setWinner(e.target.value)}>
                          <option value="">Escolhe a vencedora</option>
                          {game.home && <option value={game.home.id}>{game.home.name}</option>}
                          {game.away && <option value={game.away.id}>{game.away.name}</option>}
                        </select>
                        <p className="text-xs text-muted-foreground">O jogo fica 1–0 para ela e, na eliminatória, ela passa à fase seguinte.</p>
                      </div>
                    )}
                    {game && action === 'slot' && (
                      <div className="flex flex-wrap gap-2">
                        <div className="flex flex-col gap-1">
                          <label htmlFor="wSide" className="text-sm font-medium">Lugar</label>
                          <select id="wSide" className={SELECT_CLASS} value={side} onChange={(e) => setSide(e.target.value as 'home' | 'away')}>
                            {game.homeSource && <option value="home">Casa ({game.homeSource})</option>}
                            {game.awaySource && <option value="away">Fora ({game.awaySource})</option>}
                          </select>
                        </div>
                        <div className="flex flex-col gap-1">
                          <label htmlFor="wTeam" className="text-sm font-medium">Equipa</label>
                          <select id="wTeam" className={SELECT_CLASS} value={slotTeam} onChange={(e) => setSlotTeam(e.target.value)}>
                            <option value="">Escolhe a equipa</option>
                            {active.map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
                          </select>
                        </div>
                      </div>
                    )}
                    {game && (action === 'annul' || action === 'decide') && (
                      <Field label="Motivo do jogo" maxLength={500} value={gReason} onChange={(e) => setGReason(e.target.value)} />
                    )}
                    {game && action && (
                      <div>
                        <Button disabled={busy || !gameReady} onClick={() => void runGame()}>Confirmar</Button>
                      </div>
                    )}
                  </div>
                )}
              </>
            )}
          </>
        )}
      </section>
    </Card>
  )
}
