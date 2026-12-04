import { useEffect, useState, type FormEvent } from 'react'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { admin, DATE_CONFIRMATION_LABEL, formatDate, type DateConfirmation } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

/**
 * 13d-2: o gestor pede ao admin para mudar o início/fim de um torneio que já teve pagamentos. Abre um pedido (um admin
 * decide, sem reautenticação). Aprovado, o líder de cada equipa que pagou confirma se continua.
 */
export function DatesRequestBox({ id, name, onCancel }: { id: string; name: string; onCancel: () => void }) {
  const [startsOn, setStartsOn] = useState('')
  const [endsOn, setEndsOn] = useState('')
  const [reason, setReason] = useState('')
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [error, setError] = useState<string | null>(null)
  const [sent, setSent] = useState(false)
  const [busy, setBusy] = useState(false)

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFields({})
    try {
      await admin.createRequest({ kind: 'tournament_dates_request', targetId: id, reason: reason.trim(), startsOn, endsOn })
      setSent(true)
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fields).length > 0) setFields(err.fields)
      else setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  if (sent) {
    return (
      <div className="flex flex-col gap-2 border-t border-border pt-3">
        <Alert kind="success">
          Pedido aberto para «{name}». Um administrador vai decidi-lo e recebes um email com a resposta. Se for aprovado, as equipas que já pagaram têm de confirmar que continuam.
        </Alert>
        <div>
          <Button type="button" size="sm" variant="outline" onClick={onCancel}>Fechar</Button>
        </div>
      </div>
    )
  }

  return (
    <form onSubmit={submit} className="flex flex-col gap-2 border-t border-border pt-3" aria-label={`Mudar as datas de ${name}`}>
      <p className="text-sm text-muted-foreground">
        Já houve pagamentos: as novas datas precisam da aprovação de um administrador. O início tem de ser no futuro e pelo menos 2 dias depois do fim das inscrições.
      </p>
      <div className="flex flex-wrap gap-3">
        <Field label="Novo início" type="date" value={startsOn} onChange={(e) => setStartsOn(e.target.value)} errors={fields.startsOn} />
        <Field label="Novo fim" type="date" value={endsOn} onChange={(e) => setEndsOn(e.target.value)} errors={fields.endsOn} />
      </div>
      <Field label="Motivo" value={reason} onChange={(e) => setReason(e.target.value)} errors={fields.reason} />
      {error && <Alert>{error}</Alert>}
      <div className="flex gap-2">
        <Button type="submit" size="sm" disabled={busy}>Pedir</Button>
        <Button type="button" size="sm" variant="outline" onClick={onCancel}>Voltar</Button>
      </div>
    </form>
  )
}

/** Quem já respondeu à mudança de datas. O admin pode dar mais (ou menos) tempo às equipas por responder. */
export function DateConfirmationsBox({ id, canAdjust = false }: { id: string; canAdjust?: boolean }) {
  const [items, setItems] = useState<DateConfirmation[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [hours, setHours] = useState('48')
  const [notice, setNotice] = useState<string | null>(null)
  const [reload, setReload] = useState(0)

  useEffect(() => {
    let stale = false
    admin
      .dateConfirmations(id)
      .then((r) => {
        if (!stale) setItems(r.items)
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [id, reload])

  async function adjust(e: FormEvent) {
    e.preventDefault()
    setError(null)
    setNotice(null)
    try {
      await admin.setConfirmationDeadline(id, Number(hours))
      setNotice(`Prazo atualizado: as equipas por responder têm mais ${hours} h a contar de agora.`)
      setReload((n) => n + 1)
    } catch (err) {
      setError(errorMessage(err))
    }
  }

  const pending = (items ?? []).some((i) => i.status === 'pending')
  return (
    <div className="flex flex-col gap-2 border-t border-border pt-3" aria-label="Confirmações das novas datas">
      {error && <Alert>{error}</Alert>}
      {notice && <Alert kind="success">{notice}</Alert>}
      {items?.length === 0 && <p className="text-sm text-muted-foreground">Não há confirmações pedidas a equipas.</p>}
      {items && items.length > 0 && (
        <ul className="flex flex-col gap-1 text-sm">
          {items.map((i) => (
            <li key={i.id}>
              <strong>{i.teamName}</strong> — {DATE_CONFIRMATION_LABEL[i.status]}
              {i.status === 'pending' && <> (até {formatDate(i.deadlineAt)})</>} · novas datas {i.newStartsOn} a {i.newEndsOn}
            </li>
          ))}
        </ul>
      )}
      {canAdjust && pending && (
        <form onSubmit={adjust} className="flex flex-wrap items-end gap-2" aria-label="Ajustar o prazo">
          <Field label="Horas a dar (a contar de agora)" type="number" min={1} max={168} value={hours} onChange={(e) => setHours(e.target.value)} />
          <Button type="submit" size="sm">Ajustar prazo</Button>
        </form>
      )}
    </div>
  )
}
