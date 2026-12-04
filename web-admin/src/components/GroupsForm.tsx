import { useState, type FormEvent } from 'react'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { ADVANCE_BYE_LABEL, admin, groupSizes, slotLabel, validGroupCounts, type AdvancePreview, type AdvancePreviewInput, type GroupsPreview } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

const SELECT_CLASS = 'h-9 rounded-md border border-border bg-transparent px-3 text-sm'
const letter = (i: number) => `Grupo ${String.fromCharCode(65 + i)}`

/** Pré-visualização da fase de grupos (14c-1): equipas por grupo e calendário de cada grupo. Só leitura. */
export function GroupsForm() {
  const [count, setCount] = useState('8')
  const [names, setNames] = useState('')
  const [groupCount, setGroupCount] = useState('2')
  const [legs, setLegs] = useState<'1' | '2'>('1')
  const [seed, setSeed] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [plan, setPlan] = useState<GroupsPreview | null>(null)
  // Atribuição equipa → grupo (índice), editável à mão depois do sorteio.
  const [assign, setAssign] = useState<Record<string, number>>({})
  // Quem passa à eliminatória (14c-2).
  const [perGroup, setPerGroup] = useState('2')
  const [extraBest, setExtraBest] = useState('0')
  const [byeMode, setByeMode] = useState<AdvancePreviewInput['byeMode']>('winners')
  const [byeNames, setByeNames] = useState('')
  const [thirdPlace, setThirdPlace] = useState(false)
  const [advance, setAdvance] = useState<AdvancePreview | null>(null)
  const [advanceError, setAdvanceError] = useState<string | null>(null)

  const typed = names.split('\n').map((l) => l.trim()).filter(Boolean)
  const teamTotal = typed.length > 0 ? typed.length : Number(count)
  const counts = validGroupCounts(teamTotal)
  const groupValue = counts.includes(Number(groupCount)) ? groupCount : counts.length > 0 ? '1' : ''

  async function call(input: Parameters<typeof admin.previewGroups>[0]) {
    setBusy(true)
    setError(null)
    setFields({})
    try {
      const res = await admin.previewGroups(input)
      setPlan(res)
      setAdvance(null)
      const map: Record<string, number> = {}
      res.groups.forEach((g, i) => g.teams.forEach((t) => { map[t] = i }))
      setAssign(map)
    } catch (err) {
      if (err instanceof ApiError) setFields(err.fields)
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  const sizes = plan ? plan.groups.map((g) => g.teams.length) : []
  const perGroupOptions = Array.from({ length: Math.max(0, (sizes.length > 0 ? Math.min(...sizes) : 0) - 1) }, (_, i) => i + 1)
  const perGroupValue = perGroupOptions.includes(Number(perGroup)) ? Number(perGroup) : (perGroupOptions[perGroupOptions.length - 1] ?? 1)
  const extraCount = sizes.filter((n) => n > perGroupValue).length
  const extraValue = Math.min(Number(extraBest), Math.max(0, extraCount - 1))

  async function showBracket() {
    if (!plan) return
    setBusy(true)
    setAdvanceError(null)
    try {
      setAdvance(
        await admin.previewAdvance({
          teams: plan.teams,
          groupCount: plan.groupCount,
          perGroup: perGroupValue,
          extraBest: extraValue,
          byeMode,
          ...(byeMode === 'manual' ? { byeTeams: byeNames.split('\n').map((l) => l.trim()).filter(Boolean) } : {}),
          thirdPlace,
          seed: plan.seed,
        }),
      )
    } catch (err) {
      setAdvance(null)
      setAdvanceError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  function submit(e: FormEvent) {
    e.preventDefault()
    void call({
      ...(typed.length > 0 ? { teams: typed } : { teamCount: Number(count) }),
      groupCount: Number(groupValue),
      legs: legs === '2' ? 2 : 1,
      ...(seed.trim() !== '' ? { seed: Number(seed) } : {}),
    })
  }

  // Grupos à mão: mantém a ordem das equipas do sorteio dentro de cada grupo.
  const manualGroups = plan ? plan.groups.map((_, i) => plan.teams.filter((t) => assign[t] === i)) : []
  const manualSizes = manualGroups.map((g) => g.length)
  const unbalanced = manualSizes.length > 0 && Math.max(...manualSizes) - Math.min(...manualSizes) > 1
  const tooSmall = manualSizes.some((n) => n < 2)

  return (
    <>
      <Card>
        <form onSubmit={submit} className="flex flex-col gap-4" aria-label="Pré-visualizar grupos">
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
            <label htmlFor="groupNames" className="text-sm font-medium">Nomes das equipas (opcional, um por linha)</label>
            <textarea
              id="groupNames"
              rows={4}
              className="rounded-md border border-border bg-transparent px-3 py-2 text-sm"
              value={names}
              onChange={(e) => setNames(e.target.value)}
            />
            {fields.teams?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
          </div>
          <div className="flex flex-col gap-1">
            <label htmlFor="groupCount" className="text-sm font-medium">Número de grupos</label>
            <select id="groupCount" className={SELECT_CLASS} value={groupValue} onChange={(e) => setGroupCount(e.target.value)}>
              {counts.map((g) => (
                <option key={g} value={g}>{g} {g === 1 ? 'grupo' : 'grupos'} ({groupSizes(teamTotal, g).join(' + ')} equipas)</option>
              ))}
            </select>
            <p className="text-xs text-muted-foreground">Cada grupo tem pelo menos 2 equipas e os grupos diferem no máximo em 1 equipa.</p>
          </div>
          <div className="flex flex-col gap-1">
            <label htmlFor="groupLegs" className="text-sm font-medium">Voltas em cada grupo</label>
            <select id="groupLegs" className={SELECT_CLASS} value={legs} onChange={(e) => setLegs(e.target.value as '1' | '2')}>
              <option value="1">Uma volta</option>
              <option value="2">Ida e volta</option>
            </select>
          </div>
          <Field
            label="Semente do sorteio (opcional)"
            type="number"
            value={seed}
            onChange={(e) => setSeed(e.target.value)}
            hint="Com a mesma semente o sorteio dá sempre o mesmo resultado."
          />
          <Button type="submit" disabled={busy || groupValue === ''}>{busy ? 'A calcular…' : 'Sortear grupos'}</Button>
        </form>
      </Card>

      {error && <Alert>{error}</Alert>}

      {plan && (
        <>
          <Card>
            <div className="flex flex-col gap-3" aria-label="Grupos à mão">
              <h2 className="text-lg font-medium">Mudar equipas de grupo</h2>
              <ul className="flex flex-col gap-1 text-sm">
                {plan.teams.map((t) => (
                  <li key={t} className="flex items-center gap-2">
                    <span className="w-48 truncate">{t}</span>
                    <select
                      aria-label={`Grupo de ${t}`}
                      className={SELECT_CLASS}
                      value={assign[t] ?? 0}
                      onChange={(e) => setAssign({ ...assign, [t]: Number(e.target.value) })}
                    >
                      {plan.groups.map((_, i) => <option key={i} value={i}>{letter(i)}</option>)}
                    </select>
                  </li>
                ))}
              </ul>
              {unbalanced && <p className="text-sm text-destructive">Os grupos diferem em mais de 1 equipa ({manualSizes.join(' + ')}).</p>}
              {tooSmall && <p className="text-sm text-destructive">Cada grupo precisa de pelo menos 2 equipas.</p>}
              <Button
                type="button"
                disabled={busy || unbalanced || tooSmall}
                onClick={() => void call({ distribution: 'manual', legs: plan.legs === 2 ? 2 : 1, groups: manualGroups })}
              >
                Aplicar grupos manuais
              </Button>
            </div>
          </Card>

          <Card>
            <div className="flex flex-col gap-6" aria-label="Calendário dos grupos">
              <p className="text-sm">
                {plan.teams.length} equipas em {plan.groupCount} {plan.groupCount === 1 ? 'grupo' : 'grupos'}, {plan.legs === 2 ? 'ida e volta' : 'uma volta'}, {plan.matchCount} jogos.
                Semente: {plan.seed}.
              </p>
              {plan.groups.map((g) => (
                <section key={g.name} aria-label={g.name}>
                  <h2 className="text-lg font-medium">{g.name}</h2>
                  <p className="mb-2 text-sm text-muted-foreground">{g.teams.join(', ')} ({g.matchCount} jogos)</p>
                  {g.rounds.map((r) => (
                    <div key={r.number} className="mb-2">
                      <h3 className="text-sm font-medium">
                        Jornada {r.number}
                        {plan.legs === 2 && <span className="font-normal text-muted-foreground"> ({r.leg === 1 ? 'ida' : 'volta'})</span>}
                      </h3>
                      <ul className="flex flex-col gap-1 text-sm">
                        {r.matches.map((m) => (
                          <li key={m.number}>
                            <span className="font-medium">Jogo {m.number}:</span> {m.home} <span className="text-muted-foreground">(casa) contra</span> {m.away}
                          </li>
                        ))}
                        {r.resting && r.resting.length > 0 && <li className="text-muted-foreground">Descansa: {r.resting.join(', ')}</li>}
                      </ul>
                    </div>
                  ))}
                </section>
              ))}
            </div>
          </Card>

          <Card>
            <div className="flex flex-col gap-4" aria-label="Passar à eliminatória">
              <h2 className="text-lg font-medium">Passar à eliminatória</h2>
              <div className="flex flex-col gap-1">
                <label htmlFor="perGroup" className="text-sm font-medium">Equipas que passam por grupo</label>
                <select id="perGroup" className={SELECT_CLASS} value={perGroupValue} onChange={(e) => setPerGroup(e.target.value)}>
                  {perGroupOptions.map((k) => <option key={k} value={k}>{k}</option>)}
                </select>
              </div>
              <div className="flex flex-col gap-1">
                <label htmlFor="extraBest" className="text-sm font-medium">Melhores {perGroupValue + 1}.os que também passam</label>
                <select id="extraBest" className={SELECT_CLASS} value={extraValue} onChange={(e) => setExtraBest(e.target.value)}>
                  {Array.from({ length: Math.max(1, extraCount) }, (_, i) => i).map((n) => <option key={n} value={n}>{n}</option>)}
                </select>
              </div>
              <div className="flex flex-col gap-1">
                <label htmlFor="advByes" className="text-sm font-medium">Quem passa direto (se o nº de apurados não for potência de 2)</label>
                <select id="advByes" className={SELECT_CLASS} value={byeMode} onChange={(e) => setByeMode(e.target.value as typeof byeMode)}>
                  {Object.entries(ADVANCE_BYE_LABEL).map(([v, l]) => <option key={v} value={v}>{l}</option>)}
                </select>
              </div>
              {byeMode === 'manual' && (
                <div className="flex flex-col gap-1">
                  <label htmlFor="advByeNames" className="text-sm font-medium">Lugares que passam direto (um por linha, ex.: 1.º Grupo A)</label>
                  <textarea
                    id="advByeNames"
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
              <Button type="button" disabled={busy || perGroupOptions.length === 0} onClick={() => void showBracket()}>Ver quadro da eliminatória</Button>
            </div>
          </Card>

          {advanceError && <Alert>{advanceError}</Alert>}

          {advance && (
            <Card>
              <div className="flex flex-col gap-4" aria-label="Quadro após os grupos">
                <p className="text-sm">
                  {advance.qualified} equipas apuradas, quadro de {advance.size}, {advance.matchCount} jogos.
                  {advance.byes.length > 0 && <> Passam direto: {advance.byes.join(', ')}.</>}
                  {' '}Jogos entre equipas do mesmo grupo na 1.ª ronda: {advance.sameGroupFirstRound}.
                </p>
                <p className="text-xs text-muted-foreground">
                  Exemplo com classificação fictícia (grupos por ordem A, B, C…): na prática, cada lugar é preenchido pela classificação real.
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
