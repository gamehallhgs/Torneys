import { useEffect, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { AppShell } from '@/components/AppShell'
import { FilterPanel, PlaceFilter, ToggleGroup } from '@/components/FilterBar'
import { Field } from '@/components/Field'
import { DateConfirmationsBox } from '@/components/DatesBox'
import { TeamsTable } from '@/components/PublishedTournaments'
import { SuspendBox } from '@/components/SuspendBox'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import {
  admin, formatDate, isInactiveTournament, matchesTournament, NO_TOURNAMENT_FILTERS, TOURNAMENT_STATUS_LABEL, tournamentStatusLabel, type AdminTournament, type TournamentFilters,
} from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'
import { useDistricts } from '@/lib/useDistricts'
import { cn } from '@/lib/utils'

const STATE_OPTIONS = [
  ...Object.entries(TOURNAMENT_STATUS_LABEL).map(([value, label]) => ({ value, label })),
  { value: 'suspended', label: 'Suspensos' },
]

const CAN_SUSPEND = ['registration_open', 'registration_closed', 'ongoing']

function TournamentCard({ t }: { t: AdminTournament }) {
  const [asking, setAsking] = useState<'toggle' | 'cancel' | 'refund' | null>(null)
  const [cancelled, setCancelled] = useState(false)
  const [confirming, setConfirming] = useState(false)
  const [teamsOpen, setTeamsOpen] = useState(false)
  const canAsk = !cancelled && (t.suspended || CAN_SUSPEND.includes(t.status))

  return (
    <Card className={cn('flex flex-col gap-2', isInactiveTournament(t) && 'opacity-60')}>
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h2 className="text-lg font-semibold">{t.name}</h2>
        {t.suspended ? (
          <span className="text-sm text-destructive">Suspenso</span>
        ) : (
          <span className="text-sm text-muted-foreground">{tournamentStatusLabel(t)}</span>
        )}
      </div>
      <p className="text-sm text-muted-foreground">
        {t.organizerName} · {t.startsOn} a {t.endsOn} · {t.teamsRegistered} equipas
      </p>
      <p className="text-sm text-muted-foreground">Inscrições até {formatDate(t.registrationClosesAt)}</p>
      <Link className="text-sm underline" to={`/auditoria?targetType=tournament&targetId=${t.id}`}>
        Ver auditoria
      </Link>
      {t.suspended && (
        <p className="text-sm">
          Suspenso{t.suspendedAt ? ` em ${formatDate(t.suspendedAt)}` : ''}: {t.suspensionReason}
          {t.status !== 'registration_open' ? ` (estado: ${TOURNAMENT_STATUS_LABEL[t.status] ?? t.status})` : ''}
        </p>
      )}
      {canAsk && asking === null && (
        <div className="flex flex-wrap gap-2">
          <Button
            variant="outline"
            size="sm"
            disabled={t.suspended ? t.clubSuspended : !t.hasPayments}
            title={
              t.suspended && t.clubSuspended
                ? 'O clube está suspenso: não se retoma um torneio enquanto o clube estiver suspenso.'
                : !t.suspended && !t.hasPayments
                  ? 'Só se suspende depois do 1.º pagamento. Antes disso, cancela-se.'
                  : undefined
            }
            onClick={() => setAsking('toggle')}
          >
            {t.suspended ? 'Retomar torneio' : 'Suspender torneio'}
          </Button>
          <Button
            variant="outline"
            size="sm"
            disabled={t.hasPayments || t.suspended}
            title={t.hasPayments || t.suspended ? 'Já houve pagamentos: o torneio já não se cancela. Suspende-o e depois reembolsa.' : undefined}
            onClick={() => setAsking('cancel')}
          >
            Cancelar torneio
          </Button>
          <Button
            variant="outline"
            size="sm"
            disabled={!t.suspended}
            title={t.suspended ? undefined : 'Só se pode reembolsar um torneio suspenso.'}
            onClick={() => setAsking('refund')}
          >
            Reembolsar torneio
          </Button>
        </div>
      )}
      {canAsk && asking === 'toggle' && (
        <SuspendBox
          kind={t.suspended ? 'tournament_resume' : 'tournament_suspend'}
          targetId={t.id}
          targetName={t.name}
          askDeadline={t.suspended && t.status === 'registration_open'}
          submitLabel={t.suspended ? 'Retomar' : 'Suspender'}
          onDone={() => undefined}
          onCancel={() => setAsking(null)}
        />
      )}
      <div>
        <Button variant="outline" size="sm" aria-expanded={teamsOpen} aria-label={`Equipas de ${t.name}`} onClick={() => setTeamsOpen(!teamsOpen)}>
          {teamsOpen ? 'Esconder equipas' : 'Ver equipas'}
        </Button>
      </div>
      {teamsOpen && <TeamsTable id={t.id} />}
      {t.hasPayments && (
        <div>
          <Button variant="outline" size="sm" aria-expanded={confirming} aria-label={`Confirmações de datas de ${t.name}`} onClick={() => setConfirming(!confirming)}>
            Confirmações das datas
          </Button>
        </div>
      )}
      {confirming && <DateConfirmationsBox id={t.id} canAdjust />}
      {cancelled && <Alert>Torneio cancelado. Quem tinha equipa foi avisado.</Alert>}
      {canAsk && asking === 'cancel' && (
        <CancelBox tournament={t} onDone={() => { setCancelled(true); setAsking(null) }} onCancel={() => setAsking(null)} />
      )}
      {canAsk && asking === 'refund' && (
        <SuspendBox
          kind="tournament_cancel"
          targetId={t.id}
          targetName={t.name}
          submitLabel="Reembolsar"
          onDone={() => undefined}
          onCancel={() => setAsking(null)}
        />
      )}
    </Card>
  )
}

/** Cancelar um torneio ainda sem pagamentos (o admin cancela logo): pede o motivo e uma confirmação. */
function CancelBox({ tournament, onDone, onCancel }: { tournament: AdminTournament; onDone: () => void; onCancel: () => void }) {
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
      await admin.cancelTournament(tournament.id, reason.trim())
      onDone()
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

export default function TournamentsPage() {
  const [items, setItems] = useState<AdminTournament[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [filters, setFilters] = useState<TournamentFilters>(NO_TOURNAMENT_FILTERS)
  const districts = useDistricts()

  useEffect(() => {
    let stale = false
    admin
      .tournaments()
      .then((r) => {
        if (!stale) setItems(r.items)
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [])

  const shown = (items ?? []).filter((t) => matchesTournament(t, filters))

  return (
    <AppShell>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h1 className="text-xl font-semibold">Torneios</h1>
        <Link className="text-sm underline" to="/rascunhos">Ver rascunhos dos clubes</Link>
      </div>
      {error && <Alert>{error}</Alert>}
      {items === null && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
      {items?.length === 0 && <p className="text-sm text-muted-foreground">Ainda não há torneios publicados.</p>}
      {items && items.length > 0 && (
        <FilterPanel
          shown={shown.length}
          total={items.length}
          active={JSON.stringify(filters) !== JSON.stringify(NO_TOURNAMENT_FILTERS)}
          onClear={() => setFilters(NO_TOURNAMENT_FILTERS)}
        >
          <ToggleGroup label="Estado" options={STATE_OPTIONS} selected={filters.states} onChange={(states) => setFilters((f) => ({ ...f, states }))} />
          <PlaceFilter
            idPrefix="t"
            districts={districts}
            district={filters.district}
            municipality={filters.municipality}
            onChange={(district, municipality) => setFilters((f) => ({ ...f, district, municipality }))}
          />
          <Field label="Pesquisar (nome ou clube)" value={filters.text} onChange={(e) => setFilters((f) => ({ ...f, text: e.target.value }))} />
        </FilterPanel>
      )}
      {items && items.length > 0 && shown.length === 0 && <p className="text-sm text-muted-foreground">Nenhum torneio com estes filtros.</p>}
      {shown.map((t) => <TournamentCard key={t.id} t={t} />)}
    </AppShell>
  )
}
