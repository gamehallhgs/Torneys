import { useEffect, useState, type FormEvent } from 'react'
import { Navigate, useNavigate } from 'react-router-dom'
import { useAuth } from '@/auth/auth-context'
import { AuthLayout } from '@/components/AuthLayout'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { ApiError, errorMessage } from '@/lib/api'
import { METHOD_LABEL, staff, type MfaStatus } from '@/lib/staff'
import { assertPasskey, passkeysSupported, PasskeyCancelled } from '@/lib/webauthn'

const HINT: Record<string, string> = {
  totp: 'Escreve o código de 6 dígitos da tua aplicação de autenticação.',
  email: 'Pede um código e escreve o que recebeste por email.',
  recovery: 'Escreve um dos teus códigos de recuperação (cada um só funciona uma vez).',
}

export default function VerifyPage() {
  const { setSession, refresh, clearLocal, signOut } = useAuth()
  const nav = useNavigate()
  const [status, setStatus] = useState<MfaStatus | null>(null)
  const [method, setMethod] = useState('')
  const [code, setCode] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    staff
      .mfaStatus()
      .then((s) => {
        setStatus(s)
        const usable = s.allowedMethods.filter((m) => m !== 'passkey' || passkeysSupported())
        setMethod(usable[0] ?? '')
      })
      .catch((e) => setError(errorMessage(e)))
  }, [])

  function fail(e: unknown) {
    if (e instanceof ApiError && e.code === 'mfa_session_ended') {
      clearLocal(e.message) // o Gate leva ao login e o login mostra esta mensagem
    } else if (e instanceof ApiError && e.code === 'mfa_setup_incomplete') {
      nav('/configurar-mfa', { replace: true })
    } else if (e instanceof PasskeyCancelled) {
      setNotice(e.message)
    } else {
      setError(errorMessage(e))
    }
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setNotice(null)
    try {
      setSession(await staff.verify(method, code.trim()))
      nav('/', { replace: true })
    } catch (err) {
      fail(err)
    } finally {
      setBusy(false)
    }
  }

  async function passkeyLogin() {
    setBusy(true)
    setError(null)
    setNotice(null)
    try {
      await assertPasskey()
      const s = await refresh()
      nav(s?.state === 'active' ? '/' : '/configurar-mfa', { replace: true })
    } catch (err) {
      fail(err)
    } finally {
      setBusy(false)
    }
  }

  async function sendEmail() {
    setBusy(true)
    setError(null)
    try {
      await staff.sendEmailCode()
      setNotice('Enviámos um código para o teu email.')
    } catch (err) {
      fail(err)
    } finally {
      setBusy(false)
    }
  }

  if (status?.enrollmentRequired) return <Navigate to="/configurar-mfa" replace />

  return (
    <AuthLayout title="Verificação em dois passos" subtitle="Confirma que és mesmo tu para entrares.">
      {!status && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
      {status && (
        <>
          {status.allowedMethods.length > 1 && (
            <div role="tablist" aria-label="Método de verificação" className="flex flex-wrap gap-2">
              {status.allowedMethods
                .filter((m) => m !== 'passkey' || passkeysSupported())
                .map((m) => (
                  <Button
                    key={m}
                    role="tab"
                    aria-selected={method === m}
                    type="button"
                    size="sm"
                    variant={method === m ? 'default' : 'outline'}
                    onClick={() => {
                      setMethod(m)
                      setCode('')
                      setError(null)
                      setNotice(null)
                    }}
                  >
                    {METHOD_LABEL[m] ?? m}
                  </Button>
                ))}
            </div>
          )}

          {method === 'passkey' ? (
            <div className="flex flex-col gap-3">
              <p className="text-sm text-muted-foreground">Usa a impressão digital, o rosto ou o PIN do teu aparelho.</p>
              <Button type="button" disabled={busy} onClick={() => void passkeyLogin()}>
                Usar passkey
              </Button>
            </div>
          ) : method ? (
            <form onSubmit={(e) => void submit(e)} className="flex flex-col gap-3">
              <p className="text-sm text-muted-foreground">{HINT[method]}</p>
              {method === 'email' && (
                <Button type="button" variant="outline" size="sm" disabled={busy} onClick={() => void sendEmail()}>
                  Enviar código por email
                </Button>
              )}
              <Field
                label={method === 'recovery' ? 'Código de recuperação' : 'Código'}
                value={code}
                onChange={(e) => setCode(e.target.value)}
                autoComplete="one-time-code"
                inputMode={method === 'recovery' ? 'text' : 'numeric'}
                autoFocus
              />
              <Button type="submit" disabled={busy || !code.trim()}>
                Verificar
              </Button>
            </form>
          ) : (
            <Alert>Nenhum método de verificação está disponível neste browser.</Alert>
          )}
        </>
      )}
      {notice && <Alert kind="info">{notice}</Alert>}
      {error && <Alert>{error}</Alert>}
      <Button type="button" variant="outline" size="sm" onClick={() => void signOut().then(() => nav('/entrar', { replace: true }))}>
        Cancelar e sair
      </Button>
    </AuthLayout>
  )
}
