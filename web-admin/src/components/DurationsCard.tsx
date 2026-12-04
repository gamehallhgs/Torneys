import { useState, type FormEvent } from 'react'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, extraTimeTotal, type Durations, type GenerationStatus } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

/** 14h: tempo de cada parte, intervalo, prolongamento e campo neutro. Iguais para todos os jogos; ficam fixos quando o 1.º jogo começa. */
export function DurationsCard({ id, status, onSaved }: { id: string; status: GenerationStatus; onSaved: () => void }) {
  const d = status.durations
  const [part, setPart] = useState(String(d.partMinutes))
  const [brk, setBrk] = useState(String(d.breakMinutes))
  const [extraOn, setExtraOn] = useState(d.extraTimeEnabled)
  const [extraPart, setExtraPart] = useState(String(d.extraPartMinutes))
  const [extraPause, setExtraPause] = useState(String(d.extraPauseMinutes))
  const [neutral, setNeutral] = useState(status.tournament.neutralField)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [saved, setSaved] = useState(false)
  const [fields, setFields] = useState<Record<string, string[]>>({})

  const editable = status.canEdit && !status.durationsLocked
  const current: Durations = {
    partMinutes: Number(part), breakMinutes: Number(brk), extraTimeEnabled: extraOn,
    extraPartMinutes: Number(extraPart), extraPauseMinutes: Number(extraPause),
  }

  function reset() {
    const p = status.defaults
    setPart(String(p.partMinutes))
    setBrk(String(p.breakMinutes))
    setExtraPart(String(p.extraPartMinutes))
    setExtraPause(String(p.extraPauseMinutes))
    setExtraOn(status.hasKnockout)
    setSaved(false)
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setSaved(false)
    setFields({})
    try {
      await admin.updateDurations(id, {
        partMinutes: current.partMinutes,
        breakMinutes: current.breakMinutes,
        extraTimeEnabled: status.hasKnockout ? extraOn : false,
        extraPartMinutes: current.extraPartMinutes,
        extraPauseMinutes: current.extraPauseMinutes,
        neutralField: neutral,
      })
      setSaved(true)
      onSaved()
    } catch (err) {
      if (err instanceof ApiError) setFields(err.fields)
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  const limits = status.limits
  return (
    <Card>
      <form onSubmit={submit} aria-label="Durações do torneio" className="flex flex-col gap-4">
        <h3 className="font-medium">Durações e campo neutro</h3>
        {status.durationsLocked && <Alert kind="info">O torneio já começou: estes valores ficaram fixos.</Alert>}
        <Field label="Tempo de cada parte (minutos)" type="number" min={limits.partMinutes.min} max={limits.partMinutes.max} value={part} disabled={!editable} onChange={(e) => setPart(e.target.value)} errors={fields.partMinutes} />
        <Field label="Intervalo (minutos)" type="number" min={limits.breakMinutes.min} max={limits.breakMinutes.max} value={brk} disabled={!editable} onChange={(e) => setBrk(e.target.value)} errors={fields.breakMinutes} hint="Serve para planear o calendário; no jogo o intervalo dura o que for preciso." />
        {status.hasKnockout ? (
          <>
            <label className="flex items-center gap-2 text-sm">
              <input type="checkbox" checked={extraOn} disabled={!editable} onChange={(e) => setExtraOn(e.target.checked)} />
              Prolongamento nas eliminatórias (sem ele, o empate vai direto para penáltis)
            </label>
            {extraOn && (
              <>
                <Field label="Cada período do prolongamento (minutos)" type="number" min={1} max={limits.extraPartMinutes.max} value={extraPart} disabled={!editable} onChange={(e) => setExtraPart(e.target.value)} errors={fields.extraPartMinutes} />
                <Field label="Pausa antes do prolongamento (minutos)" type="number" min={0} max={limits.extraPauseMinutes.max} value={extraPause} disabled={!editable} onChange={(e) => setExtraPause(e.target.value)} errors={fields.extraPauseMinutes} />
                <p className="text-sm text-muted-foreground">Um jogo de eliminatória pode ocupar mais {extraTimeTotal(current)} minutos; o calendário não os reserva, por isso deixa folga.</p>
              </>
            )}
          </>
        ) : (
          <p className="text-sm text-muted-foreground">Este formato não tem eliminatórias, por isso não tem prolongamento.</p>
        )}
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={neutral} disabled={!editable} onChange={(e) => setNeutral(e.target.checked)} />
          Campo neutro (sem critérios de golos e vitórias fora de casa)
        </label>
        {error && <Alert>{error}</Alert>}
        {saved && <Alert kind="success">Durações guardadas.</Alert>}
        {editable && (
          <div className="flex flex-wrap gap-2">
            <Button type="submit" disabled={busy}>Guardar durações</Button>
            <Button type="button" variant="outline" disabled={busy} onClick={reset}>Repor predefinições</Button>
          </div>
        )}
      </form>
    </Card>
  )
}
