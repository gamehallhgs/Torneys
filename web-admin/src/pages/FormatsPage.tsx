import { useState, type FormEvent } from 'react'
import { AppShell } from '@/components/AppShell'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { GroupsForm } from '@/components/GroupsForm'
import { LeagueForm } from '@/components/LeagueForm'
import { ProposalsForm } from '@/components/ProposalsForm'
import { StandingsForm } from '@/components/StandingsForm'
import { TieForm } from '@/components/TieForm'
import { admin, BYE_MODE_LABEL, LEG_LABEL, slotLabel, type KnockoutPreview, type KnockoutPreviewInput } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

const SELECT_CLASS = 'h-9 rounded-md border border-border bg-transparent px-3 text-sm'

const lines = (text: string) =>
  text
    .split('\n')
    .map((l) => l.trim())
    .filter(Boolean)

/**
 * Pré-visualização da eliminatória (14a). Só leitura: nada é gravado. O gestor vê o quadro que sairia com N equipas e,
 * quando o número não é potência de 2, escolhe quem passa direto (por ordem de inscrição, ao acaso ou à mão).
 */
export default function FormatsPage() {
  const [format, setFormat] = useState<'knockout' | 'league' | 'groups' | 'standings' | 'tie' | 'proposals'>('knockout')
  const [count, setCount] = useState('8')
  const [names, setNames] = useState('')
  const [byeMode, setByeMode] = useState<KnockoutPreviewInput['byeMode']>('registration')
  const [byeNames, setByeNames] = useState('')
  const [pairing, setPairing] = useState<KnockoutPreviewInput['pairing']>('registration')
  const [thirdPlace, setThirdPlace] = useState(false)
  const [twoLegs, setTwoLegs] = useState(false)
  const [hosting, setHosting] = useState<'manual' | 'draw'>('manual')
  const [swapTies, setSwapTies] = useState<number[]>([])
  const [seed, setSeed] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [plan, setPlan] = useState<KnockoutPreview | null>(null)

  async function run(swaps: number[], fixedSeed?: number) {
    setBusy(true)
    setError(null)
    setFields({})
    const teams = lines(names)
    const input: KnockoutPreviewInput = {
      ...(teams.length > 0 ? { teams } : { teamCount: Number(count) }),
      byeMode,
      ...(byeMode === 'manual' ? { byeTeams: lines(byeNames) } : {}),
      pairing,
      thirdPlace,
      ...(twoLegs ? { twoLegs: true, hosting, ...(hosting === 'manual' && swaps.length > 0 ? { swapTies: swaps } : {}) } : {}),
      ...(fixedSeed !== undefined ? { seed: fixedSeed } : seed.trim() !== '' ? { seed: Number(seed) } : {}),
    }
    try {
      setPlan(await admin.previewKnockout(input))
      setSwapTies(swaps)
    } catch (err) {
      setPlan(null)
      if (err instanceof ApiError && err.fields) setFields(err.fields)
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  function submit(e: FormEvent) {
    e.preventDefault()
    void run([])
  }

  /** Troca o campo da ida de um confronto, mantendo a mesma semente (o quadro não muda, só o campo). */
  function toggleSwap(tie: number) {
    if (!plan) return
    void run(swapTies.includes(tie) ? swapTies.filter((t) => t !== tie) : [...swapTies, tie], plan.seed)
  }

  return (
    <AppShell>
      <h1 className="text-2xl font-semibold">Formatos</h1>
      <p className="text-sm text-muted-foreground">
        Pré-visualização: mostra os jogos que sairiam com estas equipas. Não grava nada nem cria jogos.
      </p>
      <div className="flex flex-col gap-1">
        <label htmlFor="format" className="text-sm font-medium">Formato</label>
        <select id="format" className={SELECT_CLASS} value={format} onChange={(e) => setFormat(e.target.value as typeof format)}>
          <option value="knockout">Eliminatória</option>
          <option value="league">Liga (todos contra todos)</option>
          <option value="groups">Grupos + eliminatória</option>
          <option value="standings">Classificação e desempates</option>
          <option value="tie">Decisão de um confronto</option>
          <option value="proposals">Propostas por formato</option>
        </select>
      </div>
      {format === 'league' && <LeagueForm />}
      {format === 'groups' && <GroupsForm />}
      {format === 'standings' && <StandingsForm />}
      {format === 'tie' && <TieForm />}
      {format === 'proposals' && <ProposalsForm />}

      {format === 'knockout' && (<>
      <Card>
        <form onSubmit={submit} className="flex flex-col gap-4" aria-label="Pré-visualizar eliminatória">
          <Field
            label="Número de equipas"
            type="number"
            min={2}
            max={128}
            value={count}
            onChange={(e) => setCount(e.target.value)}
            errors={fields.teamCount}
            hint="Ignorado se escreveres os nomes das equipas abaixo."
          />
          <div className="flex flex-col gap-1">
            <label htmlFor="names" className="text-sm font-medium">Nomes das equipas (opcional, um por linha, pela ordem de inscrição)</label>
            <textarea
              id="names"
              rows={4}
              className="rounded-md border border-border bg-transparent px-3 py-2 text-sm"
              value={names}
              onChange={(e) => setNames(e.target.value)}
            />
            {fields.teams?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
          </div>

          <div className="flex flex-col gap-1">
            <label htmlFor="byeMode" className="text-sm font-medium">Quem passa direto (se o número não for potência de 2)</label>
            <select id="byeMode" className={SELECT_CLASS} value={byeMode} onChange={(e) => setByeMode(e.target.value as typeof byeMode)}>
              {Object.entries(BYE_MODE_LABEL).map(([v, l]) => <option key={v} value={v}>{l}</option>)}
            </select>
          </div>
          {byeMode === 'manual' && (
            <div className="flex flex-col gap-1">
              <label htmlFor="byeNames" className="text-sm font-medium">Equipas que passam direto (um nome por linha)</label>
              <textarea
                id="byeNames"
                rows={3}
                className="rounded-md border border-border bg-transparent px-3 py-2 text-sm"
                value={byeNames}
                onChange={(e) => setByeNames(e.target.value)}
              />
            </div>
          )}

          <div className="flex flex-col gap-1">
            <label htmlFor="pairing" className="text-sm font-medium">Emparelhamento da 1.ª ronda</label>
            <select id="pairing" className={SELECT_CLASS} value={pairing} onChange={(e) => setPairing(e.target.value as typeof pairing)}>
              <option value="registration">Por ordem de inscrição (1.º contra o último…)</option>
              <option value="random">Sorteio</option>
            </select>
          </div>
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={twoLegs} onChange={(e) => setTwoLegs(e.target.checked)} />
            Ida e volta (todas as rondas, menos a final e o 3.º lugar)
          </label>
          {twoLegs && (
            <div className="flex flex-col gap-1">
              <label htmlFor="hosting" className="text-sm font-medium">Quem recebe a 1.ª mão</label>
              <select id="hosting" className={SELECT_CLASS} value={hosting} onChange={(e) => setHosting(e.target.value as typeof hosting)}>
                <option value="manual">Manual (a 1.ª equipa do confronto; posso trocar)</option>
                <option value="draw">Sorteio equilibrado por ronda</option>
              </select>
            </div>
          )}
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={thirdPlace} onChange={(e) => setThirdPlace(e.target.checked)} />
            Jogo do 3.º lugar
          </label>
          <Field
            label="Semente do sorteio (opcional)"
            type="number"
            value={seed}
            onChange={(e) => setSeed(e.target.value)}
            hint="Com a mesma semente o sorteio dá sempre o mesmo resultado."
          />
          <Button type="submit" disabled={busy}>{busy ? 'A calcular…' : 'Pré-visualizar'}</Button>
        </form>
      </Card>

      {error && <Alert>{error}</Alert>}

      {plan && (
        <Card>
          <div className="flex flex-col gap-4" aria-label="Quadro">
            <p className="text-sm">
              {plan.teams} equipas, quadro de {plan.size}, {plan.matchCount} jogos. Semente: {plan.seed}.
              {plan.byes.length > 0 && <> Passam direto: {plan.byes.join(', ')}.</>}
            </p>
            {plan.rounds.map((r) => (
              <section key={r.number} aria-label={r.label}>
                <h2 className="mb-1 text-lg font-medium">{r.label}</h2>
                <ul className="flex flex-col gap-1 text-sm">
                  {r.matches.map((m) => (
                    <li key={m.number}>
                      <span className="font-medium">
                        Jogo {m.number}
                        {m.thirdPlace ? ' (3.º lugar)' : m.leg > 0 ? ` (${LEG_LABEL[m.leg]}, confronto ${m.tie})` : ''}:
                      </span>{' '}
                      {slotLabel(m.home, plan.twoLegs)} <span className="text-muted-foreground">contra</span> {slotLabel(m.away, plan.twoLegs)}
                      {m.leg === 1 && hosting === 'manual' && (
                        <>
                          {' '}
                          <button type="button" className="text-xs underline" disabled={busy} onClick={() => toggleSwap(m.tie)}>
                            Trocar campo do confronto {m.tie}
                          </button>
                        </>
                      )}
                    </li>
                  ))}
                </ul>
              </section>
            ))}
          </div>
        </Card>
      )}
      </>)}
    </AppShell>
  )
}
