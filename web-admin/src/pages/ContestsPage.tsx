import { useEffect, useState } from 'react'
import { AppShell } from '@/components/AppShell'
import { Field } from '@/components/Field'
import { ReauthBox } from '@/components/ReauthBox'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, formatDate, formatEuros, type ContestStatus, type TeamContest } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'
import { staff } from '@/lib/staff'

const STATUS_LABEL: Record<ContestStatus, string> = {
  pending: 'À espera de proposta',
  proposed: 'À espera de confirmação',
  accepted: 'Aceite',
  rejected: 'Rejeitada',
}

type Filter = 'open' | 'accepted' | 'rejected'

/**
 * Contestações de equipas excluídas (fase 15c-1). A decisão precisa de dois administradores diferentes:
 * um propõe (aceitar ou rejeitar, com resposta escrita) e outro confirma ou contraria. Ambos reautenticam.
 * Aceitar não repõe a equipa: fica fora do torneio e regista-se o reembolso.
 */
export default function ContestsPage() {
  const [filter, setFilter] = useState<Filter>('open')
  const [items, setItems] = useState<TeamContest[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [reload, setReload] = useState(0)

  useEffect(() => {
    let stale = false
    admin
      .teamContests(filter)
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
  }, [filter, reload])

  return (
    <AppShell>
      <h1 className="text-xl font-semibold">Contestações</h1>
      <p className="text-sm text-muted-foreground">
        O líder de uma equipa excluída por violar as regras pode contestar. A decisão é de dois administradores: um propõe e outro confirma.
        Se for aceite, a equipa continua fora do torneio e fica registado o reembolso do que pagou.
      </p>
      <div className="flex flex-wrap gap-2">
        {(['open', 'accepted', 'rejected'] as const).map((f) => (
          <Button key={f} size="sm" variant={filter === f ? 'default' : 'outline'} onClick={() => { setFilter(f); setItems(null) }}>
            {f === 'open' ? 'Por decidir' : f === 'accepted' ? 'Aceites' : 'Rejeitadas'}
          </Button>
        ))}
      </div>
      {notice && <Alert kind="info">{notice}</Alert>}
      {error && <Alert>{error}</Alert>}
      {items === null && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
      {items && items.length === 0 && <p className="text-sm text-muted-foreground">Não há contestações nesta lista.</p>}
      {items?.map((c) => (
        <ContestCard
          key={c.id}
          c={c}
          onDone={(m) => {
            setNotice(m)
            setReload((n) => n + 1)
          }}
        />
      ))}
    </AppShell>
  )
}

function ContestCard({ c, onDone }: { c: TeamContest; onDone: (message: string) => void }) {
  const [decision, setDecision] = useState<'accept' | 'reject'>('accept')
  const [note, setNote] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [reauth, setReauth] = useState<string[] | null>(null)
  const [retry, setRetry] = useState<(() => Promise<unknown>) | null>(null)
  const [done, setDone] = useState('')

  async function act(fn: () => Promise<unknown>, message: string) {
    setBusy(true)
    setError(null)
    try {
      await fn()
      setReauth(null)
      setRetry(null)
      onDone(message)
    } catch (e) {
      if (e instanceof ApiError && e.code === 'reauth_required') {
        try {
          const s = await staff.mfaStatus()
          setReauth(s.allowedMethods)
          setRetry(() => fn)
          setDone(message)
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

  const propose = () =>
    act(() => admin.proposeContest(c.id, decision, note), 'Proposta registada. Falta a confirmação de outro administrador.')
  const confirm = () => act(() => admin.confirmContest(c.id), 'Decisão tomada. Os jogadores da equipa foram avisados.')
  const oppose = () => act(() => admin.opposeContest(c.id, note), 'Proposta contrariada: a contestação voltou a ficar por propor.')

  return (
    <Card className="flex flex-col gap-2">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h2 className="text-lg font-semibold">{c.team.name}</h2>
        <span className="rounded bg-muted px-1.5 py-0.5 text-xs">{STATUS_LABEL[c.status]}</span>
      </div>
      <p className="text-sm text-muted-foreground">
        {c.tournament.name}
        {c.club ? ` · ${c.club}` : ''} · contestada em {formatDate(c.createdAt)}
        {c.leader ? ` por ${c.leader}` : ''}
      </p>
      <p className="text-sm">
        Exclusão do gestor: {c.exclusion.reason ?? '—'}
        {c.exclusion.rule ? ` (regra: ${c.exclusion.rule})` : ''}
      </p>
      <p className="text-sm">Contestação: «{c.message}»</p>
      <p className="text-sm">Reembolso se for aceite: {formatEuros(c.refundCents)}</p>
      {c.proposal && c.status === 'proposed' && (
        <p className="text-sm">
          Proposta de {c.proposal.by ?? 'um administrador'}: <strong>{c.proposal.decision === 'accept' ? 'aceitar' : 'rejeitar'}</strong> — «{c.proposal.note}»
        </p>
      )}
      {c.decision && (
        <p className="text-sm">
          {c.decision.accepted ? 'Aceite' : 'Rejeitada'} em {formatDate(c.decision.at)} — resposta à equipa: «{c.decision.note}»
        </p>
      )}
      {error && <Alert>{error}</Alert>}

      {reauth && retry && (
        <ReauthBox methods={reauth} onDone={() => void act(retry, done)} onCancel={() => { setReauth(null); setRetry(null) }} />
      )}

      {!reauth && c.canPropose && (
        <div className="flex flex-col gap-2 pt-1">
          <label className="flex flex-col gap-1 text-sm">
            Decisão proposta
            <select
              className="h-9 rounded-md border border-border bg-background px-2"
              value={decision}
              onChange={(e) => setDecision(e.target.value as 'accept' | 'reject')}
            >
              <option value="accept">Aceitar a contestação</option>
              <option value="reject">Rejeitar a contestação</option>
            </select>
          </label>
          <Field label="Resposta para a equipa" maxLength={1000} value={note} onChange={(e) => setNote(e.target.value)} />
          <div>
            <Button disabled={busy || note.trim().length === 0} onClick={() => void propose()}>Propor decisão</Button>
          </div>
        </div>
      )}
      {!reauth && c.status === 'proposed' && c.canConfirm && (
        <div className="flex flex-col gap-2 pt-1">
          <Field label="Motivo para contrariar (opcional)" maxLength={1000} value={note} onChange={(e) => setNote(e.target.value)} />
          <div className="flex flex-wrap gap-2">
            <Button disabled={busy} onClick={() => void confirm()}>Confirmar decisão</Button>
            <Button variant="outline" disabled={busy} onClick={() => void oppose()}>Contrariar</Button>
          </div>
        </div>
      )}
      {c.status === 'proposed' && !c.canConfirm && (
        <p className="text-sm text-muted-foreground">Foste tu a propor: falta a confirmação de outro administrador.</p>
      )}
    </Card>
  )
}
