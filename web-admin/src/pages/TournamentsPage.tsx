import { useEffect, useState } from 'react'
import { AppShell } from '@/components/AppShell'
import { SuspendBox } from '@/components/SuspendBox'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, formatDate, TOURNAMENT_STATUS_LABEL, type AdminTournament } from '@/lib/admin'
import { errorMessage } from '@/lib/api'

const CAN_SUSPEND = ['registration_open', 'registration_closed', 'ongoing']

function TournamentCard({ t }: { t: AdminTournament }) {
  const [asking, setAsking] = useState<'toggle' | 'cancel' | null>(null)
  const canAsk = t.suspended || CAN_SUSPEND.includes(t.status)

  return (
    <Card className="flex flex-col gap-2">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h2 className="text-lg font-semibold">{t.name}</h2>
        {t.suspended ? (
          <span className="text-sm text-destructive">Suspenso</span>
        ) : (
          <span className="text-sm text-muted-foreground">{TOURNAMENT_STATUS_LABEL[t.status] ?? t.status}</span>
        )}
      </div>
      <p className="text-sm text-muted-foreground">
        {t.organizerName} · {t.startsOn} a {t.endsOn} · {t.teamsRegistered} equipas
      </p>
      <p className="text-sm text-muted-foreground">Inscrições até {formatDate(t.registrationClosesAt)}</p>
      {t.suspended && (
        <p className="text-sm">
          Suspenso{t.suspendedAt ? ` em ${formatDate(t.suspendedAt)}` : ''}: {t.suspensionReason}
          {t.status !== 'registration_open' ? ` (estado: ${TOURNAMENT_STATUS_LABEL[t.status] ?? t.status})` : ''}
        </p>
      )}
      {canAsk && asking === null && (
        <div className="flex flex-wrap gap-2">
          <Button variant="outline" size="sm" onClick={() => setAsking('toggle')}>
            {t.suspended ? 'Retomar torneio' : 'Suspender torneio'}
          </Button>
          <Button variant="outline" size="sm" onClick={() => setAsking('cancel')}>
            Cancelar torneio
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
      {canAsk && asking === 'cancel' && (
        <SuspendBox
          kind="tournament_cancel"
          targetId={t.id}
          targetName={t.name}
          submitLabel="Cancelar"
          onDone={() => undefined}
          onCancel={() => setAsking(null)}
        />
      )}
    </Card>
  )
}

export default function TournamentsPage() {
  const [items, setItems] = useState<AdminTournament[] | null>(null)
  const [error, setError] = useState<string | null>(null)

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

  return (
    <AppShell>
      <h1 className="text-xl font-semibold">Torneios</h1>
      {error && <Alert>{error}</Alert>}
      {items === null && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
      {items?.length === 0 && <p className="text-sm text-muted-foreground">Ainda não há torneios publicados.</p>}
      {items?.map((t) => <TournamentCard key={t.id} t={t} />)}
    </AppShell>
  )
}
