import { useEffect, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { Field } from '@/components/Field'
import { DateConfirmationsBox, DatesRequestBox } from '@/components/DatesBox'
import { TeamMembers } from '@/components/TeamMembers'
import { PublishedCoverBox } from '@/components/PublishedCoverBox'
import { SuspendBox } from '@/components/SuspendBox'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { FilterPanel, ToggleGroup } from '@/components/FilterBar'
import {
  admin, FORMAT_LABEL, formatDate, isInactiveTournament, matchesPublished, NO_PUBLISHED_FILTERS, SPORT_LABEL, TEAM_STATE_LABEL,
  TOURNAMENT_STATUS_LABEL, tournamentStatusLabel,
  type PublishedFilters, type PublishedTeam, type PublishedTournament,
} from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'
import { cn } from '@/lib/utils'

export function TeamsTable({ id }: { id: string }) {
  const [teams, setTeams] = useState<PublishedTeam[] | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let stale = false
    admin
      .publishedTeams(id)
      .then((r) => {
        if (!stale) setTeams(r.teams)
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [id])

  if (error) return <Alert>{error}</Alert>
  if (teams === null) return <p className="text-sm text-muted-foreground">A carregar equipas…</p>
  if (teams.length === 0) return <p className="text-sm text-muted-foreground">Ainda não há equipas inscritas.</p>
  return (
    <div className="overflow-x-auto">
      <table className="w-full text-left text-sm">
        <thead>
          <tr className="border-b border-border text-muted-foreground">
            <th className="py-1 pr-3 font-medium">Equipa</th>
            <th className="py-1 pr-3 font-medium">Líder</th>
            <th className="py-1 pr-3 font-medium">Jogadores</th>
            <th className="py-1 pr-3 font-medium">Pagos</th>
            <th className="py-1 font-medium">Estado</th>
          </tr>
        </thead>
        <tbody>
          {teams.map((t) => (
            <tr key={t.id} className="border-b border-border/50">
              <td className="py-1 pr-3">
                <span className="mr-2 inline-block size-3 rounded-full align-middle" style={{ backgroundColor: t.colorHex }} aria-hidden />
                {t.name}
                {t.isDemo && <span className="ml-1 text-xs text-muted-foreground">(demo)</span>}
                {t.withdrawn && <span className="ml-2 rounded bg-muted px-1.5 py-0.5 text-xs">Saiu</span>}
                {t.withdrawn && t.withdrawnReason && <span className="block text-xs text-muted-foreground">{t.withdrawnReason}</span>}
                <div className="mt-1"><TeamMembers tournamentId={id} teamId={t.id} teamName={t.name} /></div>
              </td>
              <td className="py-1 pr-3">{t.leaderName ?? '—'}</td>
              <td className="py-1 pr-3">{t.players}</td>
              <td className="py-1 pr-3">{t.paid}</td>
              <td className="py-1">{TEAM_STATE_LABEL[t.state] ?? t.state}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/** Torneios já publicados do clube, com as equipas que se vão inscrevendo (13c-1). */
const STATE_OPTIONS = [
  ...Object.entries(TOURNAMENT_STATUS_LABEL).map(([value, label]) => ({ value, label })),
  { value: 'suspended', label: 'Suspensos' },
]

export function PublishedTournaments({ clubId, reloadKey, onEdit, canAskSuspension = false, canCancel = false, canEditCover = false }: {
  clubId?: string
  reloadKey: number
  /** Só o gestor edita (até ao 1.º pagamento; depois só os campos não bloqueados). */
  onEdit?: (id: string) => void
  /** Só o gestor: pede ao admin a suspensão temporária (ex.: o local ficou indisponível). */
  canAskSuspension?: boolean
  /** Só o gestor: cancela (como apagar) enquanto ninguém pagou. */
  canCancel?: boolean
  /** 14j: só o gestor muda ou remove a capa (torneio não terminado, cancelado nem suspenso). */
  canEditCover?: boolean
}) {
  const [items, setItems] = useState<PublishedTournament[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [open, setOpen] = useState<string | null>(null)
  const [asking, setAsking] = useState<string | null>(null)
  const [dating, setDating] = useState<string | null>(null)
  const [confirming, setConfirming] = useState<string | null>(null)
  const [cancelling, setCancelling] = useState<string | null>(null)
  const [covering, setCovering] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [reload, setReload] = useState(0)
  const [filters, setFilters] = useState<PublishedFilters>(NO_PUBLISHED_FILTERS)

  useEffect(() => {
    let stale = false
    admin
      .publishedTournaments(clubId)
      .then((r) => {
        if (!stale) setItems(r.items)
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [clubId, reloadKey, reload])

  const shown = (items ?? []).filter((t) => matchesPublished(t, filters))

  return (
    <section className="flex flex-col gap-3" aria-label="Torneios publicados">
      <h2 className="text-lg font-semibold">Torneios publicados</h2>
      {error && <Alert>{error}</Alert>}
      {notice && <Alert kind="success">{notice}</Alert>}
      {items?.length === 0 && <p className="text-sm text-muted-foreground">Ainda não há torneios publicados.</p>}
      {items && items.length > 0 && (
        <FilterPanel
          shown={shown.length}
          total={items.length}
          active={JSON.stringify(filters) !== JSON.stringify(NO_PUBLISHED_FILTERS)}
          onClear={() => setFilters(NO_PUBLISHED_FILTERS)}
        >
          <ToggleGroup label="Estado" options={STATE_OPTIONS} selected={filters.states} onChange={(states) => setFilters((f) => ({ ...f, states }))} />
          <div className="flex flex-wrap gap-3">
            <Field label="Realização: de" type="date" value={filters.from} onChange={(e) => setFilters((f) => ({ ...f, from: e.target.value }))} />
            <Field label="Realização: até" type="date" value={filters.to} onChange={(e) => setFilters((f) => ({ ...f, to: e.target.value }))} />
          </div>
          <Field label="Pesquisar (nome)" value={filters.text} onChange={(e) => setFilters((f) => ({ ...f, text: e.target.value }))} />
        </FilterPanel>
      )}
      <ul className="flex flex-col gap-3">
        {shown.map((t) => (
          <li key={t.id}>
            <Card className={cn('flex flex-col gap-2', isInactiveTournament(t) && 'opacity-60')}>
              <div className="flex flex-wrap items-center justify-between gap-3">
                <h3 className="font-semibold">
                  {t.name}
                  <span className="ml-2 text-sm font-normal text-muted-foreground">
                    {tournamentStatusLabel(t)}
                  </span>
                </h3>
                <div className="flex gap-2">
                  {onEdit && ['registration_open', 'registration_closed'].includes(t.status) && !t.suspended && (
                    <Button size="sm" variant="outline" aria-label={`Editar ${t.name}`} onClick={() => onEdit(t.id)}>Editar</Button>
                  )}
                  {canAskSuspension && t.hasPayments && !t.suspended && ['registration_open', 'registration_closed', 'ongoing'].includes(t.status) && asking !== t.id && (
                    <Button size="sm" variant="outline" aria-label={`Pedir suspensão de ${t.name}`} onClick={() => setAsking(t.id)}>Pedir suspensão</Button>
                  )}
                  {canAskSuspension && t.hasPayments && !t.suspended && !t.awaitingDecisionAt && ['registration_open', 'registration_closed'].includes(t.status) && dating !== t.id && (
                    <Button size="sm" variant="outline" aria-label={`Pedir mudança de datas de ${t.name}`} onClick={() => setDating(t.id)}>Mudar datas</Button>
                  )}
                  {t.hasPayments && (
                    <Button size="sm" variant="outline" aria-label={`Ver confirmações de datas de ${t.name}`} aria-expanded={confirming === t.id} onClick={() => setConfirming(confirming === t.id ? null : t.id)}>
                      Confirmações das datas
                    </Button>
                  )}
                  {canEditCover && !t.suspended && !['finished', 'cancelled'].includes(t.status) && (
                    <Button size="sm" variant="outline" aria-label={`Capa de ${t.name}`} aria-expanded={covering === t.id} onClick={() => setCovering(covering === t.id ? null : t.id)}>
                      Capa
                    </Button>
                  )}
                  {canCancel && !t.suspended && !t.hasPayments && ['registration_open', 'registration_closed'].includes(t.status) && cancelling !== t.id && (
                    <Button size="sm" variant="outline" aria-label={`Cancelar ${t.name}`} onClick={() => setCancelling(t.id)}>Cancelar torneio</Button>
                  )}
                  {(t.status === 'registration_closed' || t.status === 'ongoing') && !t.suspended && (
                    <Button asChild size="sm" variant="outline">
                      <Link to={`/torneios/${t.id}/jogos`} aria-label={`Jogos de ${t.name}`}>Jogos</Link>
                    </Button>
                  )}
                  <Button size="sm" variant="outline" aria-expanded={open === t.id} onClick={() => setOpen(open === t.id ? null : t.id)}>
                    {open === t.id ? 'Esconder equipas' : 'Ver equipas'}
                  </Button>
                </div>
              </div>
              <p className="text-sm text-muted-foreground">
                {SPORT_LABEL[t.sport] ?? t.sport} · {FORMAT_LABEL[t.format] ?? t.format}
                {t.clubName ? ` · ${t.clubName}` : ''}
              </p>
              <p className="text-sm">
                Inscrições: {t.registrationOpensAt ? `${formatDate(t.registrationOpensAt)} → ` : 'até '}
                {formatDate(t.registrationClosesAt)}
              </p>
              <p className="text-sm">
                Equipas confirmadas: <strong>{t.teamsConfirmed}</strong> (mínimo {t.minTeams}, máximo {t.maxTeams ?? 'sem limite'}) · vagas livres: <strong>{t.freeSlots ?? 'sem limite'}</strong>
                {t.teamsTotal > t.teamsConfirmed && <> · em formação ou a pagar: {t.teamsTotal - t.teamsConfirmed}</>}
              </p>
              {t.hasPayments && (
                <p className="text-sm text-muted-foreground">Já há pagamentos: os campos bloqueados nas Definições já não se alteram (o resto ainda se edita).</p>
              )}
              {t.awaitingDecisionAt && (
                <DecisionBox
                  tournament={t}
                  manager={canCancel}
                  onDone={(msg) => {
                    setNotice(msg)
                    setReload((n) => n + 1)
                  }}
                />
              )}
              {dating === t.id && <DatesRequestBox id={t.id} name={t.name} onCancel={() => setDating(null)} />}
              {confirming === t.id && <DateConfirmationsBox id={t.id} />}
              {asking === t.id && (
                <SuspendBox
                  kind="tournament_suspend_request"
                  targetId={t.id}
                  targetName={t.name}
                  submitLabel="Pedir suspensão de"
                  onDone={() => undefined}
                  onCancel={() => setAsking(null)}
                />
              )}
              {cancelling === t.id && (
                <CancelBox
                  tournament={t}
                  onCancel={() => setCancelling(null)}
                  onDone={(msg) => {
                    setCancelling(null)
                    setNotice(msg)
                    setReload((n) => n + 1)
                  }}
                />
              )}
              {covering === t.id && (
                <PublishedCoverBox
                  t={t}
                  onChanged={(msg) => {
                    setNotice(msg)
                    setReload((n) => n + 1)
                  }}
                />
              )}
              {open === t.id && <TeamsTable id={t.id} />}
            </Card>
          </li>
        ))}
      </ul>
    </section>
  )
}

/** Cancelar um torneio ainda sem pagamentos: pede o motivo e uma confirmação. Quem tinha equipa recebe um aviso. */
function CancelBox({ tournament, onDone, onCancel }: { tournament: PublishedTournament; onDone: (message: string) => void; onCancel: () => void }) {
  const [reason, setReason] = useState('')
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  async function confirm(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFields({})
    try {
      await admin.cancelPublished(tournament.id, reason.trim())
      onDone(`Torneio «${tournament.name}» cancelado. Quem tinha equipa foi avisado.`)
    } catch (err) {
      if (err instanceof ApiError && err.fields.reason) setFields(err.fields)
      else setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <form onSubmit={confirm} className="flex flex-col gap-2 border-t border-border pt-3" aria-label={`Cancelar torneio ${tournament.name}`}>
      <Alert>
        Cancelar é como apagar o torneio: deixa de aparecer aos jogadores e quem criou ou entrou numa equipa recebe um aviso com o motivo. Só é possível enquanto ninguém pagou.
      </Alert>
      {error && <Alert>{error}</Alert>}
      <Field label="Motivo do cancelamento" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={500} errors={fields.reason} />
      <div className="flex gap-2">
        <Button type="submit" size="sm" disabled={busy || reason.trim().length < 5}>Confirmar cancelamento</Button>
        <Button type="button" size="sm" variant="outline" onClick={onCancel}>Voltar</Button>
      </div>
    </form>
  )
}

/** 13d-1: o prazo passou sem o mínimo de equipas. O gestor prolonga as inscrições ou pede o cancelamento com reembolso. */
function DecisionBox({ tournament, manager, onDone }: { tournament: PublishedTournament; manager: boolean; onDone: (message: string) => void }) {
  const [extending, setExtending] = useState(false)
  const [asking, setAsking] = useState(false)
  const [deadline, setDeadline] = useState('')
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  async function extend(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFields({})
    try {
      await admin.extendRegistration(tournament.id, deadline ? new Date(deadline).toISOString() : '')
      onDone(`Inscrições de «${tournament.name}» prolongadas. Quem já tinha equipa foi avisado.`)
    } catch (err) {
      if (err instanceof ApiError && err.fields.registrationClosesAt) setFields(err.fields)
      else setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="flex flex-col gap-2 border-t border-border pt-3" aria-label={`Decisão sobre ${tournament.name}`}>
      <Alert>
        O prazo das inscrições terminou sem o mínimo de {tournament.minTeams} equipas confirmadas (as equipas que não fecharam foram eliminadas).
        {tournament.decisionDeadline && <> Se não houver decisão, o torneio é cancelado automaticamente em {formatDate(tournament.decisionDeadline)} e os reembolsos a quem já pagou ficam registados.</>}
      </Alert>
      {manager && !extending && !asking && (
        <div className="flex flex-wrap gap-2">
          <Button size="sm" aria-label={`Prolongar inscrições de ${tournament.name}`} onClick={() => setExtending(true)}>Prolongar inscrições</Button>
          {tournament.hasPayments && (
            <Button size="sm" variant="outline" aria-label={`Pedir cancelamento de ${tournament.name}`} onClick={() => setAsking(true)}>
              Pedir cancelamento com reembolso
            </Button>
          )}
        </div>
      )}
      {extending && (
        <form onSubmit={extend} className="flex flex-col gap-2" aria-label={`Prolongar inscrições ${tournament.name}`}>
          <Field label="Novo fim das inscrições" type="datetime-local" value={deadline} onChange={(e) => setDeadline(e.target.value)} errors={fields.registrationClosesAt} />
          <p className="text-xs text-muted-foreground">Até às 23:59 de 2 dias antes do início. As equipas eliminadas não voltam, mas podem inscrever-se de novo.</p>
          {error && <Alert>{error}</Alert>}
          <div className="flex gap-2">
            <Button type="submit" size="sm" disabled={busy}>Prolongar</Button>
            <Button type="button" size="sm" variant="outline" onClick={() => setExtending(false)}>Voltar</Button>
          </div>
        </form>
      )}
      {asking && (
        <SuspendBox
          kind="tournament_cancel_request"
          targetId={tournament.id}
          targetName={tournament.name}
          submitLabel="Pedir cancelamento de"
          onDone={() => undefined}
          onCancel={() => setAsking(false)}
        />
      )}
    </div>
  )
}
