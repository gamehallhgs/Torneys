import { useState, type FormEvent } from 'react'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { admin, type RequestKind } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

interface Props {
  kind: Extract<RequestKind, 'club_suspend' | 'club_reactivate' | 'tournament_suspend' | 'tournament_resume' | 'tournament_cancel' | 'tournament_suspend_request' | 'tournament_cancel_request'>
  targetId: string
  targetName: string
  /** Só no «retomar»: mostra o campo do novo fim das inscrições. */
  askDeadline?: boolean
  submitLabel: string
  onDone: (message: string) => void
  onCancel: () => void
}

/** Pede ao outro admin que suspenda/reative/retome: abre um pedido (nada muda até ele aprovar). */
export function SuspendBox({ kind, targetId, targetName, askDeadline = false, submitLabel, onDone, onCancel }: Props) {
  const [reason, setReason] = useState('')
  const [deadline, setDeadline] = useState('')
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [sent, setSent] = useState<string | null>(null)

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFields({})
    try {
      await admin.createRequest({
        kind,
        targetId,
        reason: reason.trim(),
        ...(askDeadline && deadline ? { registrationClosesAt: new Date(deadline).toISOString() } : {}),
      })
      const msg = kind === 'tournament_suspend_request' || kind === 'tournament_cancel_request'
        ? `Pedido aberto para «${targetName}». Um administrador vai decidi-lo e recebes um email com a resposta.`
        : `Pedido aberto para «${targetName}». Outro administrador tem de o aprovar em Pedidos.`
      setSent(msg)
      onDone(msg)
    } catch (err) {
      // Erros por campo só se mostram se o campo existir; senão (ou sem campos) vai a mensagem geral.
      const known = err instanceof ApiError ? Object.keys(err.fields).filter((k) => ['reason', 'registrationClosesAt'].includes(k)) : []
      if (err instanceof ApiError && known.length > 0) setFields(err.fields)
      else setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  if (sent) {
    return (
      <div className="flex flex-col gap-2 border-t border-border pt-3">
        <Alert kind="success">{sent}</Alert>
        <div>
          <Button type="button" size="sm" variant="outline" onClick={onCancel}>
            Fechar
          </Button>
        </div>
      </div>
    )
  }

  return (
    <form onSubmit={submit} className="flex flex-col gap-2 border-t border-border pt-3" aria-label={`${submitLabel} ${targetName}`}>
      <Field label="Motivo" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={1000} errors={fields.reason} />
      {askDeadline && (
        <Field
          label="Novo fim das inscrições (se já passou)"
          type="datetime-local"
          value={deadline}
          onChange={(e) => setDeadline(e.target.value)}
          errors={fields.registrationClosesAt}
        />
      )}
      {error && <Alert>{error}</Alert>}
      <div className="flex gap-2">
        <Button type="submit" size="sm" disabled={busy}>
          Pedir
        </Button>
        <Button type="button" size="sm" variant="outline" onClick={onCancel}>
          Voltar
        </Button>
      </div>
    </form>
  )
}
