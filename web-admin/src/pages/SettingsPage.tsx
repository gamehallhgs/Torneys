import { useEffect, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { AppShell } from '@/components/AppShell'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, LOCKABLE_LABEL, type PlatformSettings, type SettingsChanges } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

const sameSet = (a: string[], b: string[]) => a.length === b.length && a.every((x) => b.includes(x))

/** Definições críticas (fase 12d-2): nada muda aqui; «Pedir alteração» abre um pedido que outro administrador tem de aprovar. */
export default function SettingsPage() {
  const [cfg, setCfg] = useState<PlatformSettings | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [tick, setTick] = useState(0)
  const [locked, setLocked] = useState<string[]>([])
  const [hours, setHours] = useState('')
  const [commission, setCommission] = useState('')
  const [maxTournaments, setMaxTournaments] = useState('')
  const [reason, setReason] = useState('')
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [busy, setBusy] = useState(false)
  const [sent, setSent] = useState(false)

  useEffect(() => {
    let stale = false
    admin
      .settings()
      .then((c) => {
        if (stale) return
        setCfg(c)
        setLocked(c.lockedFields)
        setHours(String(c.correctionWindowManagerHours))
        setCommission(String(c.defaultCommissionPercent))
        setMaxTournaments(String(c.maxTournamentsPerClub ?? 3))
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [tick])

  function changes(): SettingsChanges {
    if (!cfg) return {}
    const out: SettingsChanges = {}
    if (!sameSet(locked, cfg.lockedFields)) out.lockedFields = locked
    if (hours.trim() !== '' && Number(hours) !== cfg.correctionWindowManagerHours) out.correctionWindowManagerHours = Number(hours)
    if (commission.trim() !== '' && Number(commission) !== cfg.defaultCommissionPercent) out.defaultCommissionPercent = Number(commission)
    if (maxTournaments.trim() !== '' && Number(maxTournaments) !== (cfg.maxTournamentsPerClub ?? 3)) out.maxTournamentsPerClub = Number(maxTournaments)
    return out
  }

  const pending = changes()
  const hasChanges = Object.keys(pending).length > 0

  function toggle(key: string) {
    setLocked((cur) => (cur.includes(key) ? cur.filter((k) => k !== key) : [...cur, key]))
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFields({})
    try {
      await admin.createRequest({ kind: 'settings_change', reason: reason.trim(), settings: pending })
      setSent(true)
      setReason('')
      setTick((t) => t + 1)
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fields).length > 0) setFields(err.fields)
      else setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <AppShell>
      <h1 className="text-xl font-semibold">Definições</h1>
      <p className="text-sm text-muted-foreground">
        Configuração crítica da plataforma. Os valores só mudam depois de outro administrador aprovar o pedido (em Pedidos). Ficam registados na Auditoria.
      </p>
      {error && <Alert>{error}</Alert>}
      {sent && <Alert kind="success">Pedido aberto. Outro administrador tem de o aprovar em Pedidos.</Alert>}
      {cfg === null && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
      {cfg?.pendingRequestId && (
        <Alert>
          Já existe um pedido de definições por decidir. <Link className="underline" to="/pedidos">Ver em Pedidos</Link>
        </Alert>
      )}
      {cfg && (
        <Card>
          <form onSubmit={submit} className="flex flex-col gap-4" aria-label="Alterar definições">
            <fieldset className="flex flex-col gap-2">
              <legend className="text-sm font-medium">Campos bloqueados a partir do primeiro pagamento</legend>
              {cfg.allLockableFields.map((k) => (
                <label key={k} className="flex items-center gap-2 text-sm">
                  <input type="checkbox" checked={locked.includes(k)} onChange={() => toggle(k)} />
                  {LOCKABLE_LABEL[k] ?? k}
                </label>
              ))}
              {fields.lockedFields?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
            </fieldset>
            <Field
              label="Janela de correção do gestor (horas)"
              type="number"
              min={cfg.limits.correctionWindowHours.min}
              max={cfg.limits.correctionWindowHours.max}
              value={hours}
              onChange={(e) => setHours(e.target.value)}
              errors={fields.correctionWindowManagerHours}
            />
            <Field
              label="Comissão por defeito (%)"
              type="number"
              min={cfg.limits.commissionPercent.min}
              max={cfg.limits.commissionPercent.max}
              value={commission}
              onChange={(e) => setCommission(e.target.value)}
              errors={fields.defaultCommissionPercent}
            />
            <Field
              label="Máximo de torneios em simultâneo por clube"
              type="number"
              min={cfg.limits.maxTournamentsPerClub?.min ?? 1}
              max={cfg.limits.maxTournamentsPerClub?.max ?? 50}
              value={maxTournaments}
              onChange={(e) => setMaxTournaments(e.target.value)}
              errors={fields.maxTournamentsPerClub}
            />
            <p className="-mt-2 text-xs text-muted-foreground">Conta rascunhos e torneios ainda não terminados nem cancelados.</p>
            <Field label="Motivo" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={1000} errors={fields.reason} />
            {fields.settings?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
            <p className="text-sm text-muted-foreground">
              {hasChanges ? `${Object.keys(pending).length} alteração(ões) a pedir.` : 'Altera um valor para poderes pedir.'} As janelas e os campos bloqueados só passam a ser aplicados quando houver torneios dos gestores.
            </p>
            <div>
              <Button type="submit" disabled={busy || !hasChanges || cfg.pendingRequestId !== null}>
                Pedir alteração
              </Button>
            </div>
          </form>
        </Card>
      )}
    </AppShell>
  )
}
