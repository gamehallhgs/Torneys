import { useEffect, useState } from 'react'
import { AppShell } from '@/components/AppShell'
import { Alert } from '@/components/ui/alert'
import { Card } from '@/components/ui/card'
import { admin, formatDate, formatEuros, type RefundDue } from '@/lib/admin'
import { errorMessage } from '@/lib/api'

/** Reembolsos por fazer (fase 12c-3): só consulta. O dinheiro só mexe na fase dos pagamentos. */
export default function RefundsPage() {
  const [items, setItems] = useState<RefundDue[] | null>(null)
  const [pendingCents, setPendingCents] = useState(0)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let stale = false
    admin
      .refunds()
      .then((r) => {
        if (stale) return
        setItems(r.items)
        setPendingCents(r.pendingCents)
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
      <h1 className="text-xl font-semibold">Reembolsos</h1>
      <p className="text-sm text-muted-foreground">
        Registo do que há a devolver quando um torneio é cancelado. Ainda não se devolve dinheiro por aqui: isso chega com os pagamentos.
      </p>
      {error && <Alert>{error}</Alert>}
      {items === null && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
      {items && items.length === 0 && <p className="text-sm text-muted-foreground">Não há reembolsos por fazer.</p>}
      {items && items.length > 0 && (
        <p className="text-sm">
          Por fazer: <strong>{formatEuros(pendingCents)}</strong>
        </p>
      )}
      {items?.map((r) => (
        <Card key={r.id} className="flex flex-col gap-1">
          <div className="flex flex-wrap items-baseline justify-between gap-2">
            <h2 className="text-lg font-semibold">{r.teamName}</h2>
            <span className="text-sm">{formatEuros(r.amountCents)}</span>
          </div>
          <p className="text-sm text-muted-foreground">
            {r.tournamentName} · {formatDate(r.createdAt)} · {r.status === 'pending' ? 'Por fazer' : 'Feito'}
          </p>
          <p className="text-sm">Motivo: {r.reason}</p>
        </Card>
      ))}
    </AppShell>
  )
}
