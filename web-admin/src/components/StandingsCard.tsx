import { useState } from 'react'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, TIEBREAKER_LABEL, type StaffStandings } from '@/lib/admin'
import { errorMessage } from '@/lib/api'

interface TieForm {
  scope: 'table' | 'best'
  group: string | null
  order: { id: string; name: string }[]
}

/**
 * 14i-2/14i-3: a classificação como o gestor a vê (inclui jogos ainda não publicados). Carrega ao abrir.
 * O gestor decide à mão os empates totais (nos grupos/liga e entre os melhores N-ésimos), só depois de todos os jogos
 * terminarem, com motivo. A decisão só vale enquanto as mesmas equipas continuarem empatadas.
 */
export function StandingsCard({ id }: { id: string }) {
  const [open, setOpen] = useState(false)
  const [data, setData] = useState<StaffStandings | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [form, setForm] = useState<TieForm | null>(null)
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)

  async function load() {
    setError(null)
    try {
      setData(await admin.staffStandings(id))
    } catch (e) {
      setError(errorMessage(e))
    }
  }

  async function toggle() {
    const next = !open
    setOpen(next)
    if (next) await load()
  }

  function startForm(scope: 'table' | 'best', group: string | null, teams: { id: string; name: string }[]) {
    setForm({ scope, group, order: teams })
    setReason('')
    setNotice(null)
  }

  function move(index: number, delta: number) {
    setForm((f) => {
      if (!f) return f
      const order = [...f.order]
      const to = index + delta
      if (to < 0 || to >= order.length) return f
      ;[order[index], order[to]] = [order[to], order[index]]
      return { ...f, order }
    })
  }

  async function save() {
    if (!form) return
    setBusy(true)
    setError(null)
    try {
      await admin.decideTie(id, { scope: form.scope, group: form.group, teamIds: form.order.map((t) => t.id), reason: reason.trim() })
      setForm(null)
      setNotice('Empate decidido.')
      await load()
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  async function clear(decisionId: string) {
    setBusy(true)
    setError(null)
    try {
      await admin.clearTieDecision(id, decisionId)
      setNotice('Decisão desfeita.')
      await load()
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  const canEdit = data?.canEdit === true

  function tieSets<T extends { tieGroup?: number | null; teamId: string; name: string }>(rows: T[]) {
    const sets = new Map<number, { id: string; name: string }[]>()
    for (const r of rows) {
      if (r.tieGroup == null) continue
      sets.set(r.tieGroup, [...(sets.get(r.tieGroup) ?? []), { id: r.teamId, name: r.name }])
    }
    return [...sets.values()]
  }

  function tieButtons({ scope, group, rows, complete }: {
    scope: 'table' | 'best'
    group: string | null
    rows: { tieGroup?: number | null; teamId: string; name: string }[]
    complete: boolean
  }) {
    const sets = tieSets(rows)
    if (sets.length === 0) return null
    if (!canEdit) return null
    if (!complete) {
      return <p className="mt-1 text-xs text-muted-foreground">O empate só se pode decidir depois de todos os jogos terminarem.</p>
    }
    return (
      <div className="mt-2 flex flex-wrap gap-2">
        {sets.map((teams) => {
          const names = teams.map((t) => t.name).join(', ')
          return (
            <Button key={names} variant="outline" onClick={() => startForm(scope, group, teams)} aria-label={`Decidir empate de ${names}`}>
              Decidir empate: {names}
            </Button>
          )
        })}
      </div>
    )
  }

  const badge = (text: string) => <span className="ml-1 rounded bg-muted px-1 text-xs">{text}</span>

  return (
    <Card>
      <div className="flex items-center justify-between gap-3">
        <h3 className="font-medium">Classificação</h3>
        <Button variant="outline" onClick={toggle}>{open ? 'Fechar classificação' : 'Ver classificação'}</Button>
      </div>
      {open && (
        <section aria-label="Classificação do torneio" className="mt-3 flex flex-col gap-4">
          {error && <Alert kind="error">{error}</Alert>}
          {notice && <Alert kind="success">{notice}</Alert>}
          {!data && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
          {data && (
            <>
              <p className="text-sm text-muted-foreground">
                Critérios de desempate, por ordem: {data.tiebreakers.map((k) => TIEBREAKER_LABEL[k] ?? k).join(' → ')}.
              </p>
              {data.groups.map((g) => (
                <div key={g.name ?? 'unico'} className="overflow-x-auto">
                  {g.name && <h4 className="mb-1 text-sm font-medium">{g.name}</h4>}
                  <table className="w-full text-sm">
                    <thead>
                      <tr className="text-left text-muted-foreground">
                        <th>#</th><th>Equipa</th><th>J</th><th>V</th><th>E</th><th>D</th><th>GM</th><th>GS</th><th>DG</th><th>Pts</th>
                      </tr>
                    </thead>
                    <tbody>
                      {g.rows.map((r) => (
                        <tr key={r.teamId}>
                          <td>{r.position}</td>
                          <td>
                            {r.name}
                            {r.tied && badge('Empate por decidir')}
                            {r.decided && badge('Desempatado pelo gestor')}
                          </td>
                          <td>{r.played}</td><td>{r.won}</td><td>{r.drawn}</td><td>{r.lost}</td>
                          <td>{r.goalsFor}</td><td>{r.goalsAgainst}</td><td>{r.goalDifference}</td><td>{r.points}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                  {tieButtons({ scope: 'table', group: g.name, rows: g.rows, complete: g.complete === true })}
                </div>
              ))}

              {data.best && (
                <div className="overflow-x-auto" role="region" aria-label="Melhores classificados">
                  <h4 className="mb-1 text-sm font-medium">
                    Melhores {data.best.groupPosition}.os classificados ({data.best.slots} {data.best.slots === 1 ? 'vaga' : 'vagas'})
                  </h4>
                  <table className="w-full text-sm">
                    <thead>
                      <tr className="text-left text-muted-foreground">
                        <th>#</th><th>Grupo</th><th>Equipa</th><th>J</th><th>V</th><th>E</th><th>D</th><th>GM</th><th>GS</th><th>DG</th><th>Pts</th>
                      </tr>
                    </thead>
                    <tbody>
                      {data.best.rows.map((r) => (
                        <tr key={r.teamId}>
                          <td>{r.position}</td>
                          <td>{r.groupName}</td>
                          <td>
                            {r.name}
                            {r.qualifies && badge('Apurado')}
                            {r.tied && r.tieGroup != null && badge('Empate por decidir')}
                            {r.tied && r.tieGroup == null && badge('Decide primeiro o empate no grupo')}
                            {r.decided && badge('Desempatado pelo gestor')}
                          </td>
                          <td>{r.played}</td><td>{r.won}</td><td>{r.drawn}</td><td>{r.lost}</td>
                          <td>{r.goalsFor}</td><td>{r.goalsAgainst}</td><td>{r.goalDifference}</td><td>{r.points}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                  {tieButtons({ scope: 'best', group: null, rows: data.best.rows, complete: data.best.complete })}
                </div>
              )}

              {form && (
                <div role="group" aria-label="Decidir empate" className="flex flex-col gap-2 rounded-md border border-border p-3">
                  <p className="text-sm font-medium">Escolhe a ordem final (a primeira fica à frente):</p>
                  <ol className="flex flex-col gap-1 text-sm">
                    {form.order.map((t, i) => (
                      <li key={t.id} className="flex items-center gap-2">
                        <span className="w-5">{i + 1}.</span>
                        <span className="flex-1">{t.name}</span>
                        <Button variant="outline" disabled={i === 0} onClick={() => move(i, -1)} aria-label={`Subir ${t.name}`}>Subir</Button>
                        <Button variant="outline" disabled={i === form.order.length - 1} onClick={() => move(i, 1)} aria-label={`Descer ${t.name}`}>Descer</Button>
                      </li>
                    ))}
                  </ol>
                  <Field label="Motivo do desempate" maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} />
                  <div className="flex flex-wrap gap-2">
                    <Button disabled={busy || reason.trim() === ''} onClick={() => void save()}>Guardar decisão</Button>
                    <Button variant="outline" onClick={() => setForm(null)}>Cancelar</Button>
                  </div>
                </div>
              )}

              {data.decisions && data.decisions.length > 0 && (
                <div role="region" aria-label="Decisões do gestor" className="flex flex-col gap-2">
                  <h4 className="text-sm font-medium">Decisões de desempate</h4>
                  <ul className="flex flex-col gap-2 text-sm">
                    {data.decisions.map((d) => (
                      <li key={d.id} className="flex flex-wrap items-center gap-2">
                        <span>
                          {d.scope === 'best' ? 'Melhores classificados' : d.group ?? 'Tabela'}: {d.teamNames.join(' › ')} — {d.reason}
                        </span>
                        {!d.active && badge('Sem efeito (os resultados mudaram)')}
                        {canEdit && (
                          <Button variant="outline" disabled={busy} onClick={() => void clear(d.id)} aria-label={`Desfazer decisão ${d.teamNames.join(', ')}`}>
                            Desfazer decisão
                          </Button>
                        )}
                      </li>
                    ))}
                  </ul>
                </div>
              )}
            </>
          )}
        </section>
      )}
    </Card>
  )
}
