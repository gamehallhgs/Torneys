import { useEffect, useState, type FormEvent } from 'react'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, MODALITY_LABEL, PROPOSAL_FORMAT_LABEL, type DayWindow, type ProposalsInput, type ProposalsPreview } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

const SELECT_CLASS = 'h-9 rounded-md border border-border bg-transparent px-3 text-sm'

/** Propostas de estrutura (14f-1): 2 ou 3 alternativas para o formato escolhido, com avisos. Só leitura. */
export function ProposalsForm() {
  const [count, setCount] = useState('12')
  const [format, setFormat] = useState<ProposalsInput['format']>('groups')
  const [withCapacity, setWithCapacity] = useState(false)
  const [modality, setModality] = useState<NonNullable<ProposalsInput['modality']>>('f7')
  const [fieldCount, setFieldCount] = useState('1')
  const [margin, setMargin] = useState('20')
  const [marginTouched, setMarginTouched] = useState(false)
  const [partMinutes, setPartMinutes] = useState('')
  const [breakMinutes, setBreakMinutes] = useState('')
  const [extraMinutes, setExtraMinutes] = useState('')
  const [days, setDays] = useState<DayWindow[]>([{ start: '10:00', end: '19:00' }])
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [result, setResult] = useState<ProposalsPreview | null>(null)

  // A margem predefinida vem da configuração da plataforma (só se o pedido falhar fica a de sempre, 20).
  useEffect(() => {
    if (!withCapacity || marginTouched) return
    let stale = false
    admin
      .formatDefaults()
      .then((d) => {
        if (!stale) setMargin(String(d.marginMinutes))
      })
      .catch(() => undefined)
    return () => {
      stale = true
    }
  }, [withCapacity, marginTouched])

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFields({})
    try {
      setResult(
        await admin.previewProposals({
          teamCount: Number(count),
          format,
          ...(withCapacity
            ? {
                modality,
                fields: Number(fieldCount),
                marginMinutes: Number(margin),
                days,
                ...(partMinutes ? { partMinutes: Number(partMinutes) } : {}),
                ...(breakMinutes ? { breakMinutes: Number(breakMinutes) } : {}),
                ...(extraMinutes ? { extraTimeMinutes: Number(extraMinutes) } : {}),
              }
            : {}),
        }),
      )
    } catch (err) {
      setResult(null)
      if (err instanceof ApiError) setFields(err.fields)
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <Card>
        <form onSubmit={submit} className="flex flex-col gap-4" aria-label="Pedir propostas">
          <Field label="Equipas confirmadas" type="number" min={2} max={128} value={count} onChange={(e) => setCount(e.target.value)} errors={fields.teamCount} />
          <div className="flex flex-col gap-1">
            <label htmlFor="proposalFormat" className="text-sm font-medium">Formato</label>
            <select id="proposalFormat" className={SELECT_CLASS} value={format} onChange={(e) => setFormat(e.target.value as typeof format)}>
              {Object.entries(PROPOSAL_FORMAT_LABEL).map(([v, l]) => <option key={v} value={v}>{l}</option>)}
            </select>
          </div>
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={withCapacity} onChange={(e) => setWithCapacity(e.target.checked)} />
            Avisar se os jogos cabem (dias, horário e campos)
          </label>
          {withCapacity && (
            <div className="flex flex-col gap-4" aria-label="Capacidade">
              <div className="flex flex-col gap-1">
                <label htmlFor="proposalModality" className="text-sm font-medium">Modalidade</label>
                <select id="proposalModality" className={SELECT_CLASS} value={modality} onChange={(e) => setModality(e.target.value as typeof modality)}>
                  {Object.entries(MODALITY_LABEL).map(([v, l]) => <option key={v} value={v}>{l}</option>)}
                </select>
              </div>
              <Field label="Campos" type="number" min={1} max={50} value={fieldCount} onChange={(e) => setFieldCount(e.target.value)} errors={fields.fields} />
              <Field
                label="Margem entre jogos (minutos)"
                type="number"
                min={0}
                max={120}
                value={margin}
                onChange={(e) => {
                  setMarginTouched(true)
                  setMargin(e.target.value)
                }}
                errors={fields.marginMinutes}
                hint="Cada jogo ocupa 2 partes + intervalo + esta margem."
              />
              <Field label="Tempo de cada parte (minutos)" type="number" min={5} max={60} value={partMinutes} onChange={(e) => setPartMinutes(e.target.value)} errors={fields.partMinutes} hint="Vazio = o predefinido da modalidade." />
              <Field label="Intervalo (minutos)" type="number" min={0} max={30} value={breakMinutes} onChange={(e) => setBreakMinutes(e.target.value)} errors={fields.breakMinutes} hint="Vazio = o predefinido da modalidade." />
              <Field label="Prolongamento possível (minutos, só eliminatória)" type="number" min={0} max={90} value={extraMinutes} onChange={(e) => setExtraMinutes(e.target.value)} hint="Não é reservado no calendário; serve para avisar que convém deixar folga." />
              {fields.modality?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
              <div className="flex flex-col gap-2">
                <span className="text-sm font-medium">Horário de cada dia</span>
                {days.map((d, i) => (
                  <div key={i} className="flex flex-wrap items-center gap-2 text-sm">
                    <span className="w-14">Dia {i + 1}</span>
                    <input
                      type="time"
                      aria-label={`Início do dia ${i + 1}`}
                      className="h-9 rounded-md border border-border bg-transparent px-2"
                      value={d.start}
                      onChange={(e) => setDays(days.map((x, j) => (j === i ? { ...x, start: e.target.value } : x)))}
                    />
                    <span>até</span>
                    <input
                      type="time"
                      aria-label={`Fim do dia ${i + 1}`}
                      className="h-9 rounded-md border border-border bg-transparent px-2"
                      value={d.end}
                      onChange={(e) => setDays(days.map((x, j) => (j === i ? { ...x, end: e.target.value } : x)))}
                    />
                    {days.length > 1 && (
                      <Button type="button" variant="outline" onClick={() => setDays(days.filter((_, j) => j !== i))}>Remover dia {i + 1}</Button>
                    )}
                  </div>
                ))}
                {fields.days?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
                <div>
                  <Button type="button" variant="outline" onClick={() => setDays([...days, days[days.length - 1] ?? { start: '10:00', end: '19:00' }])}>
                    Adicionar dia
                  </Button>
                </div>
              </div>
            </div>
          )}
          <Button type="submit" disabled={busy}>{busy ? 'A calcular…' : 'Ver propostas'}</Button>
        </form>
      </Card>

      {error && <Alert>{error}</Alert>}

      {result && (
        <div className="flex flex-col gap-4" aria-label="Propostas">
          {result.capacity !== null && (
            <p className="text-sm">
              Cabem {result.capacity} jogos ({result.slotMinutes} min por jogo; por campo e por dia: {result.gamesPerFieldPerDay.join(' + ')}).
            </p>
          )}
          {result.notes?.map((n) => <Alert key={n} kind="info">{n}</Alert>)}
          {result.proposals.length === 0 && (
            <Alert>Com {result.teamCount} equipas não há nenhuma proposta possível para este formato.</Alert>
          )}
          {result.proposals.map((p, i) => (
            <Card key={p.key}>
              <section aria-label={`Proposta ${i + 1}`} className="flex flex-col gap-1 text-sm">
                <h2 className="text-lg font-medium">{i + 1}. {p.title}</h2>
                <p>{p.summary}</p>
                <p>
                  {p.totalGames} jogos no total, pelo menos {p.minGamesPerTeam} por equipa garantidos
                  {p.byes > 0 ? `, ${p.byes} bye(s)` : ''}. Pontuação: {p.score}.
                </p>
                {p.warnings.length > 0 && (
                  <ul className="list-disc pl-5 text-muted-foreground">
                    {p.warnings.map((w) => <li key={w}>{w}</li>)}
                  </ul>
                )}
              </section>
            </Card>
          ))}
        </div>
      )}
    </>
  )
}
