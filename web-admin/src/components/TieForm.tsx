import { useState, type FormEvent } from 'react'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { Field } from '@/components/Field'
import { admin, parseScore, type TieOutcome } from '@/lib/admin'
import { errorMessage } from '@/lib/api'

const DECIDED: Record<string, string> = { extra_time: 'no prolongamento', penalties: 'nos penáltis' }
const NEEDS: Record<string, string> = { extra_time: 'o prolongamento', penalties: 'os penáltis' }

/** Quem passa num confronto (14d): resultado ou agregado → prolongamento (se houver) → penáltis. Só leitura. */
export function TieForm() {
  const [teamA, setTeamA] = useState('Equipa A')
  const [teamB, setTeamB] = useState('Equipa B')
  const [twoLegs, setTwoLegs] = useState(false)
  const [leg1, setLeg1] = useState('')
  const [leg2, setLeg2] = useState('')
  const [extraEnabled, setExtraEnabled] = useState(true)
  const [extra, setExtra] = useState('')
  const [pens, setPens] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [outcome, setOutcome] = useState<TieOutcome | null>(null)

  async function submit(e: FormEvent) {
    e.preventDefault()
    setError(null)
    const legs = [leg1, ...(twoLegs ? [leg2] : [])].map(parseScore)
    if (legs.some((l) => l === null)) {
      setOutcome(null)
      setError('Escreve os resultados no formato «golos da equipa A-golos da equipa B», por exemplo 2-1.')
      return
    }
    const extraTime = extra.trim() !== '' ? parseScore(extra) : undefined
    const penalties = pens.trim() !== '' ? parseScore(pens) : undefined
    if (extraTime === null || penalties === null) {
      setOutcome(null)
      setError('Escreve o prolongamento e os penáltis no formato 2-1.')
      return
    }
    setBusy(true)
    try {
      setOutcome(
        await admin.previewTie({
          teamA,
          teamB,
          legs: legs as { a: number; b: number }[],
          extraTimeEnabled: extraEnabled,
          ...(extraTime ? { extraTime } : {}),
          ...(penalties ? { penalties } : {}),
        }),
      )
    } catch (err) {
      setOutcome(null)
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <Card>
        <form onSubmit={submit} className="flex flex-col gap-4" aria-label="Decidir confronto">
          <Field label="Equipa A" value={teamA} onChange={(e) => setTeamA(e.target.value)} />
          <Field label="Equipa B" value={teamB} onChange={(e) => setTeamB(e.target.value)} />
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={twoLegs} onChange={(e) => setTwoLegs(e.target.checked)} />
            Ida e volta
          </label>
          <Field
            label={twoLegs ? 'Resultado da ida (golos de A-golos de B)' : 'Resultado do jogo (golos de A-golos de B)'}
            value={leg1}
            onChange={(e) => setLeg1(e.target.value)}
            hint="Sempre pela ordem A-B, mesmo na volta."
          />
          {twoLegs && <Field label="Resultado da volta (golos de A-golos de B)" value={leg2} onChange={(e) => setLeg2(e.target.value)} />}
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={extraEnabled} onChange={(e) => setExtraEnabled(e.target.checked)} />
            O torneio tem prolongamento
          </label>
          <Field label="Prolongamento (golos de A-golos de B, opcional)" value={extra} onChange={(e) => setExtra(e.target.value)} />
          <Field label="Penáltis (A-B, opcional)" value={pens} onChange={(e) => setPens(e.target.value)} />
          <Button type="submit" disabled={busy}>{busy ? 'A calcular…' : 'Ver quem passa'}</Button>
        </form>
      </Card>

      {error && <Alert>{error}</Alert>}

      {outcome && (
        <Card>
          <p className="text-sm" aria-label="Resultado do confronto">
            {outcome.winner
              ? `Passa ${outcome.winner}${outcome.decidedBy && DECIDED[outcome.decidedBy] ? ` ${DECIDED[outcome.decidedBy]}` : ` (${twoLegs ? 'agregado' : 'resultado'} ${outcome.aggregateA}-${outcome.aggregateB})`}.`
              : `Empate (${outcome.aggregateA}-${outcome.aggregateB}): falta ${NEEDS[outcome.needs ?? 'penalties']}.`}
          </p>
        </Card>
      )}
    </>
  )
}
