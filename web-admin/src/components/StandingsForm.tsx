import { useState, type FormEvent } from 'react'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, parseGameLine, type StandingsGame, type StandingsPreview } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

const TEXTAREA_CLASS = 'rounded-md border border-border bg-transparent px-3 py-2 text-sm'

/** Classificação de um grupo ou liga com resultados fictícios (14d). Só leitura: nada é gravado. */
export function StandingsForm() {
  const [teams, setTeams] = useState('')
  const [games, setGames] = useState('')
  const [neutral, setNeutral] = useState(true)
  const [qualify, setQualify] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [plan, setPlan] = useState<StandingsPreview | null>(null)

  async function submit(e: FormEvent) {
    e.preventDefault()
    setError(null)
    const names = teams.split('\n').map((l) => l.trim()).filter(Boolean)
    const parsed: StandingsGame[] = []
    for (const line of games.split('\n').map((l) => l.trim()).filter(Boolean)) {
      const g = parseGameLine(line)
      if (!g) {
        setPlan(null)
        setError(`Linha de jogo inválida: «${line}». Usa «Casa 2-1 Fora».`)
        return
      }
      parsed.push(g)
    }
    setBusy(true)
    try {
      setPlan(await admin.previewStandings({ teams: names, games: parsed, neutral, ...(qualify.trim() !== '' ? { qualifyCount: Number(qualify) } : {}) }))
    } catch (err) {
      setPlan(null)
      setError(err instanceof ApiError ? errorMessage(err) : 'Não foi possível calcular a classificação.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <Card>
        <form onSubmit={submit} className="flex flex-col gap-4" aria-label="Calcular classificação">
          <div className="flex flex-col gap-1">
            <label htmlFor="standTeams" className="text-sm font-medium">Equipas (uma por linha)</label>
            <textarea id="standTeams" rows={4} className={TEXTAREA_CLASS} value={teams} onChange={(e) => setTeams(e.target.value)} />
          </div>
          <div className="flex flex-col gap-1">
            <label htmlFor="standGames" className="text-sm font-medium">Jogos (um por linha)</label>
            <textarea id="standGames" rows={6} className={TEXTAREA_CLASS} value={games} onChange={(e) => setGames(e.target.value)} />
            <p className="text-xs text-muted-foreground">
              «Casa 2-1 Fora». A equipa que aparece primeiro é a da casa. Cartões opcionais: «Casa 2-1 Fora ; 1,0,0,1» (amarelos e vermelhos da casa, amarelos e vermelhos de fora).
            </p>
          </div>
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={neutral} onChange={(e) => setNeutral(e.target.checked)} />
            Campo neutro (os critérios «fora de casa» não contam)
          </label>
          <div className="flex flex-col gap-1">
            <label htmlFor="standQualify" className="text-sm font-medium">Quantas equipas passam (opcional)</label>
            <input
              id="standQualify"
              type="number"
              min={1}
              className="h-9 rounded-md border border-border bg-transparent px-3 text-sm"
              value={qualify}
              onChange={(e) => setQualify(e.target.value)}
            />
          </div>
          <Button type="submit" disabled={busy}>{busy ? 'A calcular…' : 'Calcular classificação'}</Button>
        </form>
      </Card>

      {error && <Alert>{error}</Alert>}

      {plan && (
        <Card>
          <div className="flex flex-col gap-4" aria-label="Classificação">
            {plan.needsManualDecision && (
              <p className="text-sm font-medium">Há equipas empatadas em todos os critérios: o gestor decide à mão (a ordem mostrada entre elas é só alfabética).</p>
            )}
            {plan.boundaryTied && <p className="text-sm font-medium">O empate passa pela linha de quem se apura: o gestor tem de decidir quem passa.</p>}
            <div className="overflow-x-auto">
              <table className="w-full text-sm">
                <thead>
                  <tr className="text-left">
                    <th className="pr-3">#</th><th className="pr-3">Equipa</th><th className="pr-3">J</th><th className="pr-3">V</th>
                    <th className="pr-3">E</th><th className="pr-3">D</th><th className="pr-3">GM</th><th className="pr-3">GS</th>
                    <th className="pr-3">DG</th><th className="pr-3">Pts</th><th>Estado</th>
                  </tr>
                </thead>
                <tbody>
                  {plan.rows.map((r) => (
                    <tr key={r.team}>
                      <td className="pr-3">{r.rank}</td><td className="pr-3">{r.team}</td><td className="pr-3">{r.played}</td>
                      <td className="pr-3">{r.won}</td><td className="pr-3">{r.drawn}</td><td className="pr-3">{r.lost}</td>
                      <td className="pr-3">{r.goalsFor}</td><td className="pr-3">{r.goalsAgainst}</td>
                      <td className="pr-3">{r.goalDifference}</td><td className="pr-3 font-medium">{r.points}</td>
                      <td>{[r.qualified ? 'Passa' : '', r.tied ? 'Empate por decidir' : ''].filter(Boolean).join(' · ')}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div>
              <h2 className="text-sm font-medium">Critérios de desempate, por ordem</h2>
              <ol className="list-decimal pl-5 text-sm">
                {plan.criteria.map((c) => <li key={c}>{c}</li>)}
              </ol>
            </div>
          </div>
        </Card>
      )}
    </>
  )
}
