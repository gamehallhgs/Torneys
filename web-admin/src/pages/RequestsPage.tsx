import { useEffect, useState, type FormEvent } from 'react'
import { useAuth } from '@/auth/auth-context'
import { AppShell } from '@/components/AppShell'
import { Field } from '@/components/Field'
import { ReauthBox } from '@/components/ReauthBox'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import {
  ACCOUNT_KINDS, admin, formatDate, KIND_LABEL, LOCKABLE_LABEL, STATUS_LABEL, STATUS_ORDER,
  type RequestKind, type RequestStatus, type StaffRequest,
} from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'
import { staff } from '@/lib/staff'

const SELECT_CLASS = 'h-9 rounded-md border border-border bg-background px-2 text-sm'

function NewRequestForm({ onCreated, onCancel }: { onCreated: () => void; onCancel: () => void }) {
  const [kind, setKind] = useState<RequestKind>('mfa_reset')
  const [targetEmail, setTargetEmail] = useState('')
  const [newEmail, setNewEmail] = useState('')
  const [reason, setReason] = useState('')
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const targetLabel = kind === 'manager_transfer' ? 'Email do gestor atual' : kind === 'admin_disable' ? 'Email do administrador' : 'Email da conta'

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFields({})
    try {
      await admin.createRequest({
        kind,
        targetEmail: targetEmail.trim(),
        reason: reason.trim(),
        ...(kind === 'manager_transfer' ? { newEmail: newEmail.trim() } : {}),
      })
      onCreated()
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fields).length > 0) setFields(err.fields)
      else setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card>
      <form onSubmit={submit} className="flex flex-col gap-3" aria-label="Novo pedido">
        <h2 className="text-lg font-semibold">Novo pedido</h2>
        <div className="flex flex-col gap-1">
          <label htmlFor="kind" className="text-sm font-medium">
            O que queres fazer?
          </label>
          <select id="kind" className={SELECT_CLASS} value={kind} onChange={(e) => setKind(e.target.value as RequestKind)}>
            {ACCOUNT_KINDS.map((k) => (
              <option key={k} value={k}>
                {KIND_LABEL[k]}
              </option>
            ))}
          </select>
          {fields.kind?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
          <p className="text-xs text-muted-foreground">
            Suspender, reativar ou cancelar clubes e torneios pede-se em Clubes e em Torneios.
          </p>
        </div>
        <Field label={targetLabel} type="email" value={targetEmail} onChange={(e) => setTargetEmail(e.target.value)} errors={fields.targetEmail} />
        {kind === 'manager_transfer' && (
          <Field label="Email do novo titular" type="email" value={newEmail} onChange={(e) => setNewEmail(e.target.value)} errors={fields.newEmail} />
        )}
        <Field label="Motivo" value={reason} onChange={(e) => setReason(e.target.value)} errors={fields.reason} />
        <p className="text-sm text-muted-foreground">
          Outro administrador tem de aprovar (com confirmação de identidade) em 24 horas. Os outros administradores recebem um email.
        </p>
        {error && <Alert>{error}</Alert>}
        <div className="flex gap-2">
          <Button type="submit" disabled={busy}>
            Abrir pedido
          </Button>
          <Button type="button" variant="outline" onClick={onCancel}>
            Cancelar
          </Button>
        </div>
      </form>
    </Card>
  )
}

function RequestCard({ r, meId, onDone }: { r: StaffRequest; meId: string; onDone: (message: string) => void }) {
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [reauth, setReauth] = useState<string[] | null>(null)
  const [rejecting, setRejecting] = useState(false)
  const [note, setNote] = useState('')
  const mine = r.requestedBy === meId

  async function act(fn: () => Promise<unknown>, done: string) {
    setBusy(true)
    setError(null)
    try {
      await fn()
      setReauth(null)
      onDone(done)
    } catch (e) {
      if (e instanceof ApiError && e.code === 'reauth_required') {
        try {
          const s = await staff.mfaStatus()
          setReauth(s.allowedMethods)
        } catch (e2) {
          setError(errorMessage(e2))
        }
      } else {
        setError(errorMessage(e))
      }
    } finally {
      setBusy(false)
    }
  }

  const approve = () => act(() => admin.approve(r.id), 'Pedido aprovado e executado.')

  return (
    <Card className="flex flex-col gap-2">
      <h2 className="text-lg font-semibold">{KIND_LABEL[r.kind] ?? r.kind}</h2>
      {r.kind === 'settings_change' ? (
        <ul className="list-disc pl-5 text-sm">
          {r.settings?.lockedFields != null && (
            <li>
              Campos bloqueados:{' '}
              <strong>{r.settings.lockedFields.length ? r.settings.lockedFields.map((k) => LOCKABLE_LABEL[k] ?? k).join(', ') : 'nenhum'}</strong>
            </li>
          )}
          {r.settings?.correctionWindowManagerHours != null && (
            <li>
              Janela de correção do gestor: <strong>{r.settings.correctionWindowManagerHours} h</strong>
            </li>
          )}
          {r.settings?.defaultCommissionPercent != null && (
            <li>
              Comissão por defeito: <strong>{r.settings.defaultCommissionPercent} %</strong>
            </li>
          )}
          {r.settings?.maxTournamentsPerClub != null && (
            <li>
              Máximo de torneios em simultâneo por clube: <strong>{r.settings.maxTournamentsPerClub}</strong>
            </li>
          )}
        </ul>
      ) : r.targetClubId || r.targetTournamentId || r.targetVenueId ? (
        <p className="text-sm">
          {r.targetClubId ? 'Clube' : r.targetVenueId ? 'Local' : 'Torneio'}: <strong>{r.targetName ?? '—'}</strong>
        </p>
      ) : (
        <p className="text-sm">
          Conta: <strong>{r.targetName ?? '—'}</strong> ({r.targetEmail ?? '—'})
        </p>
      )}
      {r.registrationClosesAt && (
        <p className="text-sm">
          Novo fim das inscrições: <strong>{formatDate(r.registrationClosesAt)}</strong>
        </p>
      )}
      {r.startsOn && r.endsOn && (
        <p className="text-sm">
          Novas datas: <strong>{r.startsOn}</strong> a <strong>{r.endsOn}</strong>
        </p>
      )}
      {r.newEmail && (
        <p className="text-sm">
          Novo titular: <strong>{r.newEmail}</strong>
        </p>
      )}
      {(r.kind === 'venue_restore' || r.kind === 'tournament_publish' || r.kind === 'tournament_suspend_request' || r.kind === 'tournament_dates_request') && r.status === 'pending' && (
        <p className="text-sm text-muted-foreground">
          Pedido do gestor do clube: basta um administrador decidir, sem confirmar a identidade.
        </p>
      )}
      {r.kind === 'tournament_cancel_request' && r.status === 'pending' && (
        <p className="text-sm text-muted-foreground">
          Pedido do gestor do clube: o torneio não atingiu o mínimo de equipas. Se aprovares, é cancelado e os reembolsos ficam registados. Tens de confirmar a identidade.
        </p>
      )}
      <p className="text-sm text-muted-foreground">
        Pedido por {mine ? 'ti' : r.requestedByName} em {formatDate(r.createdAt)}
        {r.status === 'pending' && <> · expira a {formatDate(r.expiresAt)}</>}
      </p>
      <p className="text-sm">Motivo: {r.reason}</p>
      {r.status !== 'pending' && (
        <p className="text-sm text-muted-foreground">
          {STATUS_LABEL[r.status].replace(/s$/, '')}
          {r.closedAt ? ` em ${formatDate(r.closedAt)}` : ''}
          {r.decisionNote ? ` · «${r.decisionNote}»` : ''}
          {r.failureCode ? ` · sem efeito (${r.failureCode})` : ''}
        </p>
      )}
      {error && <Alert>{error}</Alert>}

      {r.status === 'pending' && reauth && (
        <ReauthBox methods={reauth} onDone={() => void approve()} onCancel={() => setReauth(null)} />
      )}

      {r.status === 'pending' && !reauth && !mine && !rejecting && (
        <div className="flex flex-wrap gap-2 pt-1">
          <Button disabled={busy} onClick={() => void approve()}>
            Aprovar
          </Button>
          <Button variant="outline" disabled={busy} onClick={() => setRejecting(true)}>
            Rejeitar
          </Button>
        </div>
      )}
      {r.status === 'pending' && !reauth && !mine && rejecting && (
        <div className="flex flex-col gap-2 border-t border-border pt-3">
          <Field label="Nota da rejeição (opcional)" value={note} onChange={(e) => setNote(e.target.value)} maxLength={1000} />
          <div className="flex gap-2">
            <Button variant="destructive" disabled={busy} onClick={() => void act(() => admin.reject(r.id, note.trim()), 'Pedido rejeitado.')}>
              Confirmar rejeição
            </Button>
            <Button variant="outline" onClick={() => setRejecting(false)}>
              Voltar
            </Button>
          </div>
        </div>
      )}
      {r.status === 'pending' && mine && (
        <div className="flex flex-col gap-2 pt-1">
          <p className="text-sm text-muted-foreground">Só outro administrador pode aprovar ou rejeitar este pedido.</p>
          <div>
            <Button variant="outline" disabled={busy} onClick={() => void act(() => admin.cancel(r.id), 'Pedido cancelado.')}>
              Cancelar pedido
            </Button>
          </div>
        </div>
      )}
    </Card>
  )
}

export default function RequestsPage() {
  const { session } = useAuth()
  const [status, setStatus] = useState<RequestStatus>('pending')
  const [items, setItems] = useState<StaffRequest[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [creating, setCreating] = useState(false)
  const [tick, setTick] = useState(0)

  useEffect(() => {
    let stale = false
    admin
      .requests(status)
      .then((r) => {
        if (!stale) {
          setItems(r.items)
          setError(null)
        }
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [status, tick])

  if (!session) return null

  function pick(s: RequestStatus) {
    setItems(null)
    setStatus(s)
  }

  function reload(message: string) {
    setNotice(message)
    setItems(null)
    setTick((t) => t + 1)
  }

  return (
    <AppShell>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h1 className="text-xl font-semibold">Pedidos</h1>
        {!creating && <Button onClick={() => setCreating(true)}>Novo pedido</Button>}
      </div>
      {notice && <Alert kind="success">{notice}</Alert>}
      {creating && (
        <NewRequestForm
          onCreated={() => {
            setCreating(false)
            pick('pending')
            reload('Pedido aberto. Os outros administradores foram avisados por email.')
          }}
          onCancel={() => setCreating(false)}
        />
      )}
      <div role="group" aria-label="Estado" className="flex flex-wrap gap-2">
        {STATUS_ORDER.map((s) => (
          <Button key={s} size="sm" variant={s === status ? 'default' : 'outline'} aria-pressed={s === status} onClick={() => pick(s)}>
            {STATUS_LABEL[s]}
          </Button>
        ))}
      </div>
      {error && <Alert>{error}</Alert>}
      {items === null && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
      {items?.length === 0 && <p className="text-sm text-muted-foreground">Não há pedidos neste estado.</p>}
      {items?.map((r) => <RequestCard key={r.id} r={r} meId={session.account.id} onDone={reload} />)}
    </AppShell>
  )
}
