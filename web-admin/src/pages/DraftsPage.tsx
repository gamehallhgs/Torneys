import { useEffect, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useAuth } from '@/auth/auth-context'
import { AppShell } from '@/components/AppShell'
import { Field } from '@/components/Field'
import { PublishedTournaments } from '@/components/PublishedTournaments'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import {
  admin, DEFAULT_TIEBREAKERS, FORMAT_LABEL, fromLocalInput, GENDER_LABEL, MIN_PLAYERS, SPORT_LABEL, TIEBREAKER_LABEL, toLocalInput,
  type DraftInput, type TournamentDraft, type Venue,
} from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

const SELECT_CLASS = 'h-9 rounded-md border border-border bg-transparent px-3 text-sm'

interface Form {
  name: string
  description: string
  sport: string
  format: string
  hasThirdPlace: boolean
  tiebreakers: string[]
  gender: string
  minAge: string
  maxAge: string
  minTeams: string
  maxTeams: string
  minPlayers: string
  maxPlayers: string
  fee: string
  startsOn: string
  endsOn: string
  opensAt: string
  closesAt: string
  venueId: string
  extraVenueIds: string[]
  rules: string[]
}

const EMPTY: Form = {
  name: '', description: '', sport: 'football7', format: 'groups_knockout', hasThirdPlace: false, tiebreakers: [...DEFAULT_TIEBREAKERS],
  gender: 'mixed', minAge: '16', maxAge: '', minTeams: '4', maxTeams: '8', minPlayers: '7', maxPlayers: '12', fee: '0',
  startsOn: '', endsOn: '', opensAt: '', closesAt: '', venueId: '', extraVenueIds: [], rules: [],
}

const int = (v: string) => (v.trim() === '' ? null : Number.parseInt(v, 10))
const euros = (cents: number) => (cents / 100).toLocaleString('pt-PT', { style: 'currency', currency: 'EUR' })

function toForm(d: TournamentDraft): Form {
  return {
    name: d.name, description: d.description ?? '', sport: d.sport, format: d.format, hasThirdPlace: d.hasThirdPlace,
    tiebreakers: d.tiebreakers, gender: d.gender, minAge: String(d.minAge), maxAge: d.maxAge === null ? '' : String(d.maxAge),
    minTeams: String(d.minTeams), maxTeams: d.maxTeams === null ? '' : String(d.maxTeams), minPlayers: String(d.minPlayersPerTeam), maxPlayers: String(d.maxPlayersPerTeam),
    fee: String(d.entryFeeCents / 100), startsOn: d.startsOn, endsOn: d.endsOn, opensAt: toLocalInput(d.registrationOpensAt),
    closesAt: toLocalInput(d.registrationClosesAt), venueId: d.venueId ?? '', extraVenueIds: d.extraVenueIds ?? [], rules: d.rules,
  }
}

function toInput(f: Form): DraftInput {
  const fee = Number.parseFloat(f.fee.replace(',', '.'))
  return {
    name: f.name, description: f.description.trim() === '' ? null : f.description, sport: f.sport, format: f.format,
    hasThirdPlace: f.hasThirdPlace, tiebreakers: f.tiebreakers, gender: f.gender, minAge: int(f.minAge), maxAge: int(f.maxAge),
    minTeams: int(f.minTeams), maxTeams: int(f.maxTeams), minPlayersPerTeam: int(f.minPlayers), maxPlayersPerTeam: int(f.maxPlayers),
    entryFeeCents: Number.isFinite(fee) ? Math.round(fee * 100) : null, startsOn: f.startsOn, endsOn: f.endsOn,
    registrationOpensAt: fromLocalInput(f.opensAt), registrationClosesAt: fromLocalInput(f.closesAt), venueId: f.venueId,
    extraVenueIds: f.extraVenueIds.filter((id) => id !== f.venueId),
    rules: f.rules.map((r) => r.trim()).filter((r) => r !== ''),
  }
}

function Select({ id, label, value, onChange, options, errors, disabled }: {
  id: string; label: string; value: string; onChange: (v: string) => void; options: [string, string][]; errors?: string[]; disabled?: boolean
}) {
  return (
    <div className="flex flex-col gap-1">
      <label htmlFor={id} className="text-sm font-medium">{label}</label>
      <select id={id} className={SELECT_CLASS} value={value} disabled={disabled} onChange={(e) => onChange(e.target.value)}>
        {options.map(([v, l]) => <option key={v} value={v}>{l}</option>)}
      </select>
      {errors?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
    </div>
  )
}

const MAX_COVER_BYTES = 5 * 1024 * 1024

/** Capa do rascunho: miniatura, enviar/trocar e remover (só o gestor; o admin só vê). */
function CoverBox({ d, canEdit, onChanged }: { d: TournamentDraft; canEdit: boolean; onChanged: () => void }) {
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const inputId = `cover-${d.id}`

  async function pick(file: File | undefined) {
    if (!file) return
    setError(null)
    if (!['image/jpeg', 'image/png', 'image/webp'].includes(file.type)) {
      setError('Escolhe uma imagem JPG, PNG ou WebP.')
      return
    }
    if (file.size > MAX_COVER_BYTES) {
      setError('A imagem é grande de mais (máximo 5 MB).')
      return
    }
    setBusy(true)
    try {
      await admin.setDraftCover(d.id, file)
      onChanged()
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
      await admin.removeDraftCover(d.id)
      onChanged()
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  if (!d.hasCover && !canEdit) return null
  return (
    <div className="flex flex-wrap items-center gap-3">
      {d.hasCover && (
        <img
          src={`/api/v1/staff/tournament-drafts/${d.id}/cover?size=thumb&v=${d.coverKey ?? ''}`}
          alt={`Capa de ${d.name}`}
          className="h-24 w-40 rounded-md border border-border object-cover"
        />
      )}
      {canEdit && (
        <div className="flex flex-col gap-1">
          <label htmlFor={inputId} className="text-sm font-medium">{d.hasCover ? 'Trocar a imagem de capa' : 'Imagem de capa (opcional)'}</label>
          <input id={inputId} type="file" accept="image/jpeg,image/png,image/webp" disabled={busy} onChange={(e) => void pick(e.target.files?.[0])} />
          <p className="text-xs text-muted-foreground">JPG, PNG ou WebP, até 5 MB. É redimensionada e perde os dados da câmara (localização).</p>
          {d.hasCover && <Button type="button" size="sm" variant="outline" disabled={busy} onClick={() => void remove()}>Remover imagem</Button>}
        </div>
      )}
      {error && <p className="text-sm text-destructive">{error}</p>}
    </div>
  )
}

function Summary({ d, showClub }: { d: TournamentDraft; showClub: boolean }) {
  return (
    <div className="text-sm text-muted-foreground">
      {showClub && <p>Clube: {d.clubName}</p>}
      <p>{SPORT_LABEL[d.sport] ?? d.sport} · {FORMAT_LABEL[d.format] ?? d.format} · {GENDER_LABEL[d.gender] ?? d.gender} · {d.minTeams} a {d.maxTeams ?? '∞'} equipas · {euros(d.entryFeeCents)} por equipa</p>
      <p>{d.startsOn} a {d.endsOn} · Local: {d.locationName}{d.municipality ? `, ${d.municipality}` : ''}</p>
      <p>{d.rules.length} regra{d.rules.length === 1 ? '' : 's'}{d.commissionPercent !== null ? ` · Comissão ${d.commissionPercent} %` : ''}</p>
    </div>
  )
}

/**
 * Rascunhos de torneio (13b). O gestor cria, edita e apaga os do seu clube; o admin só os consulta (todos os clubes).
 * Publicar e os bloqueios do primeiro pagamento ficam para a 13c.
 */
export default function DraftsPage() {
  const { session } = useAuth()
  const isManager = session?.account.role === 'manager'
  const suspended = isManager && session?.account.club?.status === 'suspended'
  const [drafts, setDrafts] = useState<TournamentDraft[] | null>(null)
  const [venues, setVenues] = useState<Venue[]>([])
  const [tick, setTick] = useState(0)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [editing, setEditing] = useState<string | 'new' | null>(null)
  const [tieUnlocked, setTieUnlocked] = useState(false)
  // Edição de um torneio JÁ PUBLICADO (13c-2): campos bloqueados pelo 1.º pagamento e abertura das inscrições já passada.
  const [published, setPublished] = useState<{ name: string; locked: string[]; hasPayments: boolean; opened: boolean } | null>(null)
  const [form, setForm] = useState<Form>(EMPTY)
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [busy, setBusy] = useState(false)
  const [confirmDelete, setConfirmDelete] = useState<string | null>(null)

  useEffect(() => {
    let stale = false
    admin
      .drafts()
      .then((r) => {
        if (!stale) setDrafts(r.items)
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [tick])

  useEffect(() => {
    if (!isManager) return
    let stale = false
    admin
      .venues(false)
      .then((r) => {
        if (!stale) setVenues(r.items)
      })
      .catch(() => undefined)
    return () => {
      stale = true
    }
  }, [isManager])

  const set = <K extends keyof Form>(k: K, v: Form[K]) => setForm((f) => ({ ...f, [k]: v }))
  const text = (k: keyof Form) => (e: { target: { value: string } }) => set(k, e.target.value as never)
  // Campos bloqueados pelo 1.º pagamento (nomes dos campos do pedido) e a abertura já passada.
  const locked = (k: string) => published?.locked.includes(k) ?? false

  function startNew() {
    setForm({ ...EMPTY, venueId: venues[0]?.id ?? '' })
    setFields({})
    setEditing('new')
  }

  function startEdit(d: TournamentDraft) {
    setForm(toForm(d))
    setFields({})
    setPublished(null)
    setEditing(d.id)
  }

  async function startEditPublished(id: string) {
    setError(null)
    setNotice(null)
    try {
      const r = await admin.publishedTournament(id)
      if (!r.canEdit) {
        setError('Este torneio já não se pode editar.')
        return
      }
      setForm(toForm(r.tournament))
      setFields({})
      setPublished({
        name: r.tournament.name,
        locked: r.lockedFields,
        hasPayments: r.hasPayments,
        opened: r.tournament.registrationOpensAt !== null && new Date(r.tournament.registrationOpensAt).getTime() <= Date.now(),
      })
      setEditing(id)
    } catch (err) {
      setError(errorMessage(err))
    }
  }

  function stopEditing() {
    setEditing(null)
    setPublished(null)
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFields({})
    try {
      const input = toInput(form)
      if (editing === 'new') await admin.createDraft(input)
      else if (editing && published) {
        const r = await admin.updatePublished(editing, input)
        setNotice(
          r.changed.length === 0
            ? 'Não havia alterações.'
            : r.notified
              ? 'Torneio atualizado. Os jogadores com equipa foram avisados da alteração.'
              : 'Torneio atualizado (a alteração não afeta a participação: ninguém foi avisado).',
        )
      } else if (editing) await admin.updateDraft(editing, input)
      stopEditing()
      setTick((t) => t + 1)
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fields).length > 0) {
        setFields(err.fields)
        if (err.status === 409) setError(err.message)
      } else setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  async function publish(id: string) {
    setError(null)
    setNotice(null)
    setBusy(true)
    try {
      const r = await admin.publishDraft(id)
      setNotice(
        r.published
          ? 'Torneio publicado: os jogadores já o veem e inscrevem-se a partir da data de abertura.'
          : 'Pedido enviado: um administrador tem de aprovar a publicação do primeiro torneio do clube (decide em 24 horas).',
      )
      setTick((t) => t + 1)
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  async function remove(id: string) {
    setError(null)
    try {
      await admin.deleteDraft(id)
      setConfirmDelete(null)
      setTick((t) => t + 1)
    } catch (err) {
      setError(errorMessage(err))
    }
  }

  const moveRule = (i: number, d: -1 | 1) =>
    setForm((f) => {
      const rules = [...f.rules]
      const j = i + d
      if (j < 0 || j >= rules.length) return f
      ;[rules[i], rules[j]] = [rules[j], rules[i]]
      return { ...f, rules }
    })

  const moveTie = (i: number, d: -1 | 1) =>
    setForm((f) => {
      const t = [...f.tiebreakers]
      const j = i + d
      if (j < 0 || j >= t.length) return f
      ;[t[i], t[j]] = [t[j], t[i]]
      return { ...f, tiebreakers: t }
    })

  const tieIsDefault = form.tiebreakers.length === DEFAULT_TIEBREAKERS.length && form.tiebreakers.every((k, i) => k === DEFAULT_TIEBREAKERS[i])
  const tieEditable = tieUnlocked || !tieIsDefault

  const toggleTie = (k: string) =>
    set('tiebreakers', form.tiebreakers.includes(k) ? form.tiebreakers.filter((x) => x !== k) : [...form.tiebreakers, k])

  return (
    <AppShell>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h1 className="text-xl font-semibold">{isManager ? 'Torneios do clube' : 'Rascunhos de torneios'}</h1>
        {isManager && (
          <Button onClick={startNew} disabled={suspended || editing !== null || venues.length === 0}>
            Novo rascunho
          </Button>
        )}
      </div>
      <p className="text-sm text-muted-foreground">
        {isManager
          ? 'Os rascunhos só tu os vês: os jogadores só veem o torneio depois de publicado. A comissão vem das Definições da plataforma.'
          : 'Rascunhos de todos os clubes, só para consulta.'}
      </p>
      {!isManager && <Link className="text-sm underline" to="/torneios">← Torneios</Link>}
      {isManager && venues.length === 0 && (
        <Alert kind="info">Cria primeiro um local em <Link className="underline" to="/locais">Locais</Link>: cada torneio usa um.</Alert>
      )}
      {suspended && <Alert>O clube está suspenso: só podes consultar os rascunhos.</Alert>}
      {error && <Alert>{error}</Alert>}
      {notice && <Alert kind="info">{notice}</Alert>}

      {editing !== null && (
        <Card>
          <form onSubmit={submit} className="flex flex-col gap-3" aria-label="Rascunho">
            <h2 className="font-medium">{editing === 'new' ? 'Novo rascunho' : published ? `Editar torneio publicado: ${published.name}` : 'Editar rascunho'}</h2>
            {published && (
              <Alert kind="info">
                {published.hasPayments
                  ? 'Já há pagamentos: os campos desativados estão bloqueados pelas Definições da plataforma. O resto ainda se edita.'
                  : 'Ainda não há pagamentos: podes editar tudo (o que já está inscrito tem de continuar coerente).'}
                {' '}Alterações de datas, preço, local, regras, idade, género, modalidade ou formato avisam os jogadores com equipa.
              </Alert>
            )}
            <Field label="Nome" value={form.name} onChange={text('name')} maxLength={120} errors={fields.name} />
            <Field label="Descrição (opcional)" value={form.description} onChange={text('description')} maxLength={2000} errors={fields.description} />
            <div className="grid gap-3 sm:grid-cols-3">
              <Select id="d-sport" label="Modalidade" value={form.sport} disabled={locked('sport')} onChange={(v) => setForm((f) => ({ ...f, sport: v, minPlayers: String(Math.max(Number.parseInt(f.minPlayers, 10) || 0, MIN_PLAYERS[v] ?? 1)) }))} options={Object.entries(SPORT_LABEL)} errors={fields.sport} />
              <Select id="d-format" label="Formato" value={form.format} disabled={locked('format')} onChange={(v) => setForm((f) => ({ ...f, format: v, hasThirdPlace: v === 'league' ? false : f.hasThirdPlace }))} options={Object.entries(FORMAT_LABEL)} errors={fields.format} />
              <Select id="d-gender" label="Género" value={form.gender} disabled={locked('gender')} onChange={(v) => set('gender', v)} options={Object.entries(GENDER_LABEL)} errors={fields.gender} />
            </div>
            <label className="flex items-center gap-2 text-sm">
              <input type="checkbox" checked={form.hasThirdPlace} disabled={form.format === 'league' || locked('hasThirdPlace')} onChange={(e) => set('hasThirdPlace', e.target.checked)} />
              Jogo do 3.º e 4.º lugar{form.format === 'league' ? ' (não existe na liga)' : ''}
            </label>
            {fields.hasThirdPlace?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
            <fieldset className="flex flex-col gap-2">
              <legend className="text-sm font-medium">Critérios de desempate (pela ordem em que contam)</legend>
              {!tieEditable && (
                <>
                  <ol className="flex flex-col gap-1" aria-label="Ordem fixa dos critérios">
                    {form.tiebreakers.map((k, i) => (
                      <li key={k} className="flex items-center gap-2 text-sm">
                        <span className="w-6 text-muted-foreground">{i + 1}.</span>
                        <span>{TIEBREAKER_LABEL[k] ?? k}</span>
                      </li>
                    ))}
                  </ol>
                  <p className="text-xs text-muted-foreground">
                    Ordem fixa por definição. Os critérios «fora de casa» só contam se o campo neutro estiver desligado. Se continuar tudo igual, o gestor decide.
                  </p>
                  <div>
                    <Button type="button" size="sm" variant="outline" disabled={locked('tiebreakers')} onClick={() => setTieUnlocked(true)}>
                      Personalizar a ordem dos critérios
                    </Button>
                  </div>
                </>
              )}
              {tieEditable && (
                <>
                  {form.tiebreakers.length === 0 && <p className="text-sm text-muted-foreground">Nenhum critério escolhido: adiciona pelo menos um.</p>}
                  <ol className="flex flex-col gap-1">
                    {form.tiebreakers.map((k, i) => (
                      <li key={k} className="flex items-center gap-2">
                        <span className="w-6 text-sm text-muted-foreground">{i + 1}.</span>
                        <span className="flex-1 text-sm">{TIEBREAKER_LABEL[k] ?? k}</span>
                        <Button type="button" size="sm" variant="outline" aria-label={`Subir critério ${TIEBREAKER_LABEL[k]}`} disabled={i === 0 || locked('tiebreakers')} onClick={() => moveTie(i, -1)}>↑</Button>
                        <Button type="button" size="sm" variant="outline" aria-label={`Descer critério ${TIEBREAKER_LABEL[k]}`} disabled={i === form.tiebreakers.length - 1 || locked('tiebreakers')} onClick={() => moveTie(i, 1)}>↓</Button>
                        <Button type="button" size="sm" variant="outline" aria-label={`Remover critério ${TIEBREAKER_LABEL[k]}`} disabled={locked('tiebreakers')} onClick={() => toggleTie(k)}>Remover</Button>
                      </li>
                    ))}
                  </ol>
                  <div className="flex flex-wrap gap-2">
                    {Object.entries(TIEBREAKER_LABEL)
                      .filter(([k]) => !form.tiebreakers.includes(k))
                      .map(([k, l]) => (
                        <Button key={k} type="button" size="sm" variant="outline" aria-label={`Adicionar critério ${l}`} disabled={locked('tiebreakers')} onClick={() => toggleTie(k)}>
                          + {l}
                        </Button>
                      ))}
                  </div>
                  <div>
                    <Button type="button" size="sm" variant="outline" disabled={locked('tiebreakers')} onClick={() => { set('tiebreakers', [...DEFAULT_TIEBREAKERS]); setTieUnlocked(false) }}>
                      Repor a ordem fixa
                    </Button>
                  </div>
                </>
              )}
              {fields.tiebreakers?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
            </fieldset>
            <div className="grid gap-3 sm:grid-cols-4">
              <Field label="Idade mínima" disabled={locked('minAge')} inputMode="numeric" value={form.minAge} onChange={text('minAge')} errors={fields.minAge} />
              <Field label="Idade máxima (opcional)" disabled={locked('maxAge')} inputMode="numeric" value={form.maxAge} onChange={text('maxAge')} errors={fields.maxAge} />
              <Field label="Mínimo de equipas" disabled={locked('minTeams')} hint="O torneio só avança se houver pelo menos este número." inputMode="numeric" value={form.minTeams} onChange={text('minTeams')} errors={fields.minTeams} />
              <Field label="Máximo de equipas (opcional)" disabled={locked('maxTeams')} hint="Vazio = sem limite." inputMode="numeric" value={form.maxTeams} onChange={text('maxTeams')} errors={fields.maxTeams} />
              <Field label="Preço por equipa (€)" disabled={locked('entryFeeCents')} inputMode="decimal" value={form.fee} onChange={text('fee')} errors={fields.entryFeeCents} />
              <Field label="Mínimo de jogadores por equipa" disabled={locked('minPlayersPerTeam')} hint={`Mínimo em ${SPORT_LABEL[form.sport] ?? form.sport}: ${MIN_PLAYERS[form.sport] ?? 1}`} inputMode="numeric" value={form.minPlayers} onChange={text('minPlayers')} errors={fields.minPlayersPerTeam} />
              <Field label="Máximo de jogadores por equipa" disabled={locked('maxPlayersPerTeam')} inputMode="numeric" value={form.maxPlayers} onChange={text('maxPlayers')} errors={fields.maxPlayersPerTeam} />
            </div>
            <div className="grid gap-3 sm:grid-cols-2">
              <Field label="Início do torneio" disabled={published?.hasPayments === true} hint={published?.hasPayments ? 'Já há pagamentos: só se altera por pedido ao administrador.' : undefined} type="date" value={form.startsOn} onChange={text('startsOn')} errors={fields.startsOn} />
              <Field label="Fim do torneio" disabled={published?.hasPayments === true} hint={published?.hasPayments ? 'Já há pagamentos: só se altera por pedido ao administrador.' : undefined} type="date" value={form.endsOn} onChange={text('endsOn')} errors={fields.endsOn} />
              <Field label="Abertura das inscrições (opcional)" disabled={published?.opened ?? false} hint={published?.opened ? 'As inscrições já abriram: a abertura já não se altera.' : undefined} type="datetime-local" min={toLocalInput(new Date().toISOString())} value={form.opensAt} onChange={text('opensAt')} errors={fields.registrationOpensAt} />
              <Field label="Fecho das inscrições" hint={published?.hasPayments ? 'Já há pagamentos: só se pode adiar, não antecipar. Máximo: 23:59 de 2 dias antes do início.' : 'Máximo: 23:59 de 2 dias antes do início do torneio.'} type="datetime-local" min={toLocalInput(new Date().toISOString())} value={form.closesAt} onChange={text('closesAt')} errors={fields.registrationClosesAt} />
            </div>
            <div className="flex flex-col gap-1">
              <label htmlFor="d-venue" className="text-sm font-medium">Local</label>
              <select id="d-venue" className={SELECT_CLASS} value={form.venueId} disabled={locked('venueId')} onChange={text('venueId')}>
                <option value="">Escolhe…</option>
                {venues.map((v) => <option key={v.id} value={v.id}>{v.name} ({v.municipality})</option>)}
              </select>
              <p className="text-xs text-muted-foreground">O nome, a morada, o distrito e o concelho do torneio vêm do local escolhido.</p>
              {fields.venueId?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
            </div>
            <fieldset className="flex flex-col gap-1" disabled={locked('extraVenueIds')}>
              <legend className="text-sm font-medium">Outros locais (opcional)</legend>
              <p className="text-xs text-muted-foreground">Se o torneio também se joga noutros locais do clube, marca-os aqui.</p>
              {venues.filter((v) => v.id !== form.venueId).length === 0 && (
                <p className="text-sm text-muted-foreground">Não há mais locais ativos.</p>
              )}
              {venues.filter((v) => v.id !== form.venueId).map((v) => (
                <label key={v.id} className="flex items-center gap-2 text-sm">
                  <input
                    type="checkbox"
                    checked={form.extraVenueIds.includes(v.id)}
                    onChange={(e) => setForm((f) => ({
                      ...f,
                      extraVenueIds: e.target.checked ? [...f.extraVenueIds, v.id] : f.extraVenueIds.filter((x) => x !== v.id),
                    }))}
                  />
                  {v.name} ({v.municipality})
                </label>
              ))}
              {fields.extraVenueIds?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
            </fieldset>
            <fieldset className="flex flex-col gap-2">
              <legend className="text-sm font-medium">Regras do torneio</legend>
              <ol className="flex flex-col gap-2">
                {form.rules.map((r, i) => (
                  <li key={i} className="flex items-center gap-2">
                    <span className="w-6 text-sm text-muted-foreground">{i + 1}.</span>
                    <input
                      aria-label={`Regra ${i + 1}`}
                      className="h-9 flex-1 rounded-md border border-border bg-transparent px-3 text-sm"
                      value={r}
                      maxLength={500}
                      disabled={locked('rules')}
                      onChange={(e) => set('rules', form.rules.map((x, j) => (j === i ? e.target.value : x)))}
                    />
                    <Button type="button" size="sm" variant="outline" aria-label={`Subir regra ${i + 1}`} disabled={i === 0 || locked('rules')} onClick={() => moveRule(i, -1)}>↑</Button>
                    <Button type="button" size="sm" variant="outline" aria-label={`Descer regra ${i + 1}`} disabled={i === form.rules.length - 1 || locked('rules')} onClick={() => moveRule(i, 1)}>↓</Button>
                    <Button type="button" size="sm" variant="outline" aria-label={`Remover regra ${i + 1}`} disabled={locked('rules')} onClick={() => set('rules', form.rules.filter((_, j) => j !== i))}>Remover</Button>
                  </li>
                ))}
              </ol>
              {fields.rules?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
              <div>
                <Button type="button" size="sm" variant="outline" disabled={locked('rules')} onClick={() => set('rules', [...form.rules, ''])}>Adicionar regra</Button>
              </div>
            </fieldset>
            <div className="flex gap-2">
              <Button type="submit" disabled={busy}>{published ? 'Guardar alterações' : 'Guardar rascunho'}</Button>
              <Button type="button" variant="outline" onClick={stopEditing}>Cancelar</Button>
            </div>
          </form>
        </Card>
      )}

      {drafts === null && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
      {drafts?.length === 0 && <p className="text-sm text-muted-foreground">Ainda não há rascunhos.</p>}
      <ul className="flex flex-col gap-3">
        {drafts?.map((d) => (
          <li key={d.id}>
            <Card className="flex flex-col gap-2">
              <div className="flex flex-wrap items-center justify-between gap-3">
                <h2 className="text-lg font-semibold">
                  {d.name}
                  <span className="ml-2 text-sm font-normal text-muted-foreground">(rascunho)</span>
                </h2>
                {isManager && (
                  <div className="flex gap-2">
                    <Button size="sm" variant="outline" disabled={suspended || editing !== null} onClick={() => startEdit(d)}>Editar</Button>
                    <Button size="sm" variant="outline" disabled={suspended} onClick={() => setConfirmDelete(d.id)}>Apagar</Button>
                    <Button size="sm" disabled={suspended || busy || editing !== null || d.publishPending} onClick={() => void publish(d.id)}>Publicar</Button>
                  </div>
                )}
              </div>
              <Summary d={d} showClub={!isManager} />
              {d.publishPending && <p className="text-sm text-muted-foreground">Pedido de publicação pendente: aguarda a decisão de um administrador.</p>}
              {isManager && d.needsApproval && !d.publishPending && (
                <p className="text-xs text-muted-foreground">O primeiro torneio do clube precisa da aprovação de um administrador; os seguintes publicam-se logo.</p>
              )}
              <CoverBox d={d} canEdit={isManager && !suspended && editing === null} onChanged={() => setTick((t) => t + 1)} />
              {confirmDelete === d.id && (
                <div className="flex flex-wrap items-center gap-2 border-t border-border pt-3">
                  <p className="text-sm">Apagar este rascunho? Não se pode desfazer.</p>
                  <Button size="sm" variant="destructive" onClick={() => void remove(d.id)}>Confirmar</Button>
                  <Button size="sm" variant="outline" onClick={() => setConfirmDelete(null)}>Voltar</Button>
                </div>
              )}
            </Card>
          </li>
        ))}
      </ul>
      {/* O admin só vê aqui rascunhos; os torneios publicados (incl. cancelados e terminados) vê-os na página Torneios. */}
      {isManager && (
        <PublishedTournaments
          reloadKey={tick}
          canAskSuspension={!suspended}
          canCancel={!suspended}
          canEditCover={!suspended}
          onEdit={!suspended && editing === null ? (id) => void startEditPublished(id) : undefined}
        />
      )}
    </AppShell>
  )
}
