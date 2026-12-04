import { useState, type FormEvent } from 'react'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, LEAGUE_BYE_LABEL, slotLabel, validGameLimits, type LeagueAdvanceInput, type LeagueAdvancePreview, type LeaguePreview } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

const SELECT_CLASS = 'h-9 rounded-md border border-border bg-transparent px-3 text-sm'

const resting = (r: LeaguePreview['rounds'][number]) => (r.resting && r.resting.length > 0 ? r.resting : r.rest ? [r.rest] : [])

/** Pré-visualização da liga (14b): todos contra todos, jornada a jornada. Só leitura. */
export function LeagueForm() {
  const [count, setCount] = useState('6')
  const [names, setNames] = useState('')
  const [legs, setLegs] = useState<'1' | '2'>('1')
  const [order, setOrder] = useState<'registration' | 'random'>('registration')
  const [seed, setSeed] = useState('')
  const [limit, setLimit] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [plan, setPlan] = useState<LeaguePreview | null>(null)
  // Liga + eliminatória (14c-3): os k primeiros passam.
  const [withKnockout, setWithKnockout] = useState(false)
  const [topK, setTopK] = useState('4')
  const [byeMode, setByeMode] = useState<LeagueAdvanceInput['byeMode']>('best')
  const [byeNames, setByeNames] = useState('')
  const [thirdPlace, setThirdPlace] = useState(false)
  const [advance, setAdvance] = useState<LeagueAdvancePreview | null>(null)
  const [advanceError, setAdvanceError] = useState<string | null>(null)

  const typed = names.split('\n').map((l) => l.trim()).filter(Boolean)
  const teamTotal = typed.length > 0 ? typed.length : Number(count)
  const limits = validGameLimits(teamTotal)
  // Um limite que deixou de ser possível (mudou o número de equipas) volta a «sem limite».
  const limitValue = limits.includes(Number(limit)) ? limit : ''

  const topKOptions = teamTotal >= 2 && teamTotal <= 64 ? Array.from({ length: teamTotal - 1 }, (_, i) => i + 2) : []
  const topKValue = topKOptions.includes(Number(topK)) ? Number(topK) : (topKOptions.includes(4) ? 4 : (topKOptions[0] ?? 2))

  async function showBracket() {
    setBusy(true)
    setAdvanceError(null)
    try {
      setAdvance(
        await admin.previewLeagueAdvance({
          ...(typed.length > 0 ? { teams: typed } : { teamCount: Number(count) }),
          topK: topKValue,
          byeMode,
          ...(byeMode === 'manual' ? { byeTeams: byeNames.split('\n').map((l) => l.trim()).filter(Boolean) } : {}),
          thirdPlace,
          ...(seed.trim() !== '' ? { seed: Number(seed) } : {}),
        }),
      )
    } catch (err) {
      setAdvance(null)
      setAdvanceError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFields({})
    const teams = names.split('\n').map((l) => l.trim()).filter(Boolean)
    try {
      setPlan(
        await admin.previewLeague({
          ...(teams.length > 0 ? { teams } : { teamCount: Number(count) }),
          legs: limitValue !== '' ? 1 : legs === '2' ? 2 : 1,
          ...(limitValue !== '' ? { gameLimit: Number(limitValue) } : {}),
          order,
          ...(seed.trim() !== '' ? { seed: Number(seed) } : {}),
        }),
      )
    } catch (err) {
      setPlan(null)
      if (err instanceof ApiError) setFields(err.fields)
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <Card>
        <form onSubmit={submit} className="flex flex-col gap-4" aria-label="Pré-visualizar liga">
          <Field
            label="Número de equipas"
            type="number"
            min={2}
            max={64}
            value={count}
            onChange={(e) => setCount(e.target.value)}
            errors={fields.teamCount}
            hint="Ignorado se escreveres os nomes das equipas abaixo."
          />
          <div className="flex flex-col gap-1">
            <label htmlFor="leagueNames" className="text-sm font-medium">Nomes das equipas (opcional, um por linha)</label>
            <textarea
              id="leagueNames"
              rows={4}
              className="rounded-md border border-border bg-transparent px-3 py-2 text-sm"
              value={names}
              onChange={(e) => setNames(e.target.value)}
            />
            {fields.teams?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
          </div>
          <div className="flex flex-col gap-1">
            <label htmlFor="limit" className="text-sm font-medium">Jogos por equipa</label>
            <select id="limit" className={SELECT_CLASS} value={limitValue} onChange={(e) => setLimit(e.target.value)}>
              <option value="">Todos contra todos</option>
              {limits.filter((p) => p < teamTotal - 1).map((p) => (
                <option key={p} value={p}>{p} jogos por equipa (adversários sorteados)</option>
              ))}
            </select>
            <p className="text-xs text-muted-foreground">
              {limits.length > 0
                ? `Com ${teamTotal} equipas, cada equipa pode fazer ${limits.join(', ')} jogos (o último é a liga completa).`
                : 'Indica pelo menos 2 equipas.'}
            </p>
          </div>
          <div className="flex flex-col gap-1">
            <label htmlFor="legs" className="text-sm font-medium">Voltas</label>
            <select id="legs" className={SELECT_CLASS} value={limitValue !== '' ? '1' : legs} disabled={limitValue !== ''} onChange={(e) => setLegs(e.target.value as '1' | '2')}>
              <option value="1">Uma volta</option>
              <option value="2">Ida e volta</option>
            </select>
            {limitValue !== '' && <p className="text-xs text-muted-foreground">O limite de jogos não se combina com ida e volta.</p>}
          </div>
          <div className="flex flex-col gap-1">
            <label htmlFor="leagueOrder" className="text-sm font-medium">Distribuição das equipas</label>
            <select id="leagueOrder" className={SELECT_CLASS} value={order} onChange={(e) => setOrder(e.target.value as typeof order)}>
              <option value="registration">Por ordem de inscrição</option>
              <option value="random">Sorteio</option>
            </select>
          </div>
          <Field
            label="Semente do sorteio (opcional)"
            type="number"
            value={seed}
            onChange={(e) => setSeed(e.target.value)}
            hint="Com a mesma semente o sorteio dá sempre o mesmo resultado."
          />
          <Button type="submit" disabled={busy}>{busy ? 'A calcular…' : 'Pré-visualizar liga'}</Button>
        </form>
      </Card>

      {error && <Alert>{error}</Alert>}

      {plan && (
        <Card>
          <div className="flex flex-col gap-4" aria-label="Calendário da liga">
            <p className="text-sm">
              {plan.teams} equipas, {plan.gameLimit && plan.gameLimit < plan.teams - 1 ? `${plan.gameLimit} jogos por equipa` : plan.legs === 2 ? 'ida e volta' : 'uma volta'}, {plan.roundsPerLeg * plan.legs} jornadas, {plan.matchCount} jogos.
              Semente: {plan.seed}.
            </p>
            {plan.rounds.map((r) => (
              <section key={r.number} aria-label={`Jornada ${r.number}`}>
                <h2 className="mb-1 text-lg font-medium">
                  Jornada {r.number}
                  {plan.legs === 2 && <span className="text-sm font-normal text-muted-foreground"> ({r.leg === 1 ? 'ida' : 'volta'})</span>}
                </h2>
                <ul className="flex flex-col gap-1 text-sm">
                  {r.matches.map((m) => (
                    <li key={m.number}>
                      <span className="font-medium">Jogo {m.number}:</span> {m.home} <span className="text-muted-foreground">(casa) contra</span> {m.away}
                    </li>
                  ))}
                  {resting(r).length > 0 && (
                    <li className="text-muted-foreground">{resting(r).length === 1 ? 'Descansa' : 'Descansam'}: {resting(r).join(', ')}</li>
                  )}
                </ul>
              </section>
            ))}
          </div>
        </Card>
      )}

      <Card>
        <label className="flex items-center gap-2 text-sm font-medium">
          <input
            type="checkbox"
            checked={withKnockout}
            onChange={(e) => {
              setWithKnockout(e.target.checked)
              if (!e.target.checked) {
                setAdvance(null)
                setAdvanceError(null)
              }
            }}
          />
          Depois da liga há eliminatórias
        </label>
        <p className="mt-1 text-xs text-muted-foreground">Desligado: a liga termina na classificação final.</p>
      </Card>

      {withKnockout && (
        <>
      <Card>
        <div className="flex flex-col gap-4" aria-label="Passar à eliminatória">
          <h2 className="text-lg font-medium">Depois da liga: eliminatória</h2>
          <div className="flex flex-col gap-1">
            <label htmlFor="topK" className="text-sm font-medium">Equipas que passam à eliminatória</label>
            <select id="topK" className={SELECT_CLASS} value={topKValue} onChange={(e) => setTopK(e.target.value)}>
              {topKOptions.map((k) => <option key={k} value={k}>{k}</option>)}
            </select>
            <p className="text-xs text-muted-foreground">Entram por classificação: o 1.º contra o último, o 2.º contra o penúltimo…</p>
          </div>
          <div className="flex flex-col gap-1">
            <label htmlFor="leagueByes" className="text-sm font-medium">Quem passa direto (se o nº não for potência de 2)</label>
            <select id="leagueByes" className={SELECT_CLASS} value={byeMode} onChange={(e) => setByeMode(e.target.value as typeof byeMode)}>
              {Object.entries(LEAGUE_BYE_LABEL).map(([v, l]) => <option key={v} value={v}>{l}</option>)}
            </select>
          </div>
          {byeMode === 'manual' && (
            <div className="flex flex-col gap-1">
              <label htmlFor="leagueByeNames" className="text-sm font-medium">Lugares que passam direto (um por linha, ex.: 3.º classificado)</label>
              <textarea
                id="leagueByeNames"
                rows={3}
                className="rounded-md border border-border bg-transparent px-3 py-2 text-sm"
                value={byeNames}
                onChange={(e) => setByeNames(e.target.value)}
              />
            </div>
          )}
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={thirdPlace} onChange={(e) => setThirdPlace(e.target.checked)} />
            Jogo do 3.º lugar
          </label>
          <Button type="button" disabled={busy || topKOptions.length === 0} onClick={() => void showBracket()}>Ver quadro da eliminatória</Button>
        </div>
      </Card>

      {advanceError && <Alert>{advanceError}</Alert>}

      {advance && (
        <Card>
          <div className="flex flex-col gap-4" aria-label="Quadro após a liga">
            <p className="text-sm">
              {advance.qualified} equipas apuradas, quadro de {advance.size}, {advance.matchCount} jogos.
              {advance.byes.length > 0 && <> Passam direto: {advance.byes.join(', ')}.</>}
            </p>
            {advance.rounds.map((r) => (
              <section key={r.number} aria-label={r.label}>
                <h2 className="mb-1 text-lg font-medium">{r.label}</h2>
                <ul className="flex flex-col gap-1 text-sm">
                  {r.matches.map((m) => (
                    <li key={m.number}>
                      <span className="font-medium">Jogo {m.number}{m.thirdPlace ? ' (3.º lugar)' : ''}:</span>{' '}
                      {slotLabel(m.home, advance.twoLegs)} <span className="text-muted-foreground">contra</span> {slotLabel(m.away, advance.twoLegs)}
                    </li>
                  ))}
                </ul>
              </section>
            ))}
          </div>
        </Card>
      )}
        </>
      )}
    </>
  )
}
