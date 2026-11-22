import { useState, type FormEvent } from 'react'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/Field'
import { errorMessage } from '@/lib/api'
import { METHOD_LABEL, staff } from '@/lib/staff'
import { assertPasskey, passkeysSupported, PasskeyCancelled } from '@/lib/webauthn'

/** Pede uma prova recente (TOTP, código de recuperação ou passkey) antes de uma ação sensível. */
export function ReauthBox({ methods, onDone, onCancel }: { methods: string[]; onDone: () => void; onCancel: () => void }) {
  const codeMethods = methods.filter((m) => m === 'totp' || m === 'recovery' || m === 'email')
  const [method, setMethod] = useState<string>(codeMethods[0] ?? 'totp')
  const [code, setCode] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const canPasskey = methods.includes('passkey') && passkeysSupported()

  async function run(fn: () => Promise<unknown>) {
    setBusy(true)
    setError(null)
    try {
      await fn()
      onDone()
    } catch (e) {
      setError(e instanceof PasskeyCancelled ? e.message : errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  async function sendEmail() {
    setBusy(true)
    setError(null)
    try {
      await staff.sendEmailCode()
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  function submit(e: FormEvent) {
    e.preventDefault()
    void run(() => staff.reauth(method, code.trim()))
  }

  return (
    <form onSubmit={submit} className="flex flex-col gap-3 rounded-md border border-border p-3" aria-label="Confirmar identidade">
      <p className="text-sm font-medium">Confirma a tua identidade para continuares</p>
      {codeMethods.length > 1 && (
        <select
          aria-label="Método"
          className="h-9 rounded-md border border-border bg-background px-2 text-sm"
          value={method}
          onChange={(e) => setMethod(e.target.value)}
        >
          {codeMethods.map((m) => (
            <option key={m} value={m}>
              {METHOD_LABEL[m] ?? m}
            </option>
          ))}
        </select>
      )}
      {method === 'email' && (
        <Button type="button" variant="outline" size="sm" disabled={busy} onClick={() => void sendEmail()}>
          Enviar código por email
        </Button>
      )}
      <Field label="Código" value={code} onChange={(e) => setCode(e.target.value)} autoComplete="one-time-code" inputMode="text" />
      {error && <Alert>{error}</Alert>}
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={busy || !code.trim()}>
          Confirmar
        </Button>
        {canPasskey && (
          <Button type="button" variant="outline" disabled={busy} onClick={() => void run(assertPasskey)}>
            Usar passkey
          </Button>
        )}
        <Button type="button" variant="outline" onClick={onCancel}>
          Cancelar
        </Button>
      </div>
    </form>
  )
}
