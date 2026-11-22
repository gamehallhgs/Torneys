import { QRCodeSVG } from 'qrcode.react'
import { useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/Field'
import { ReauthBox } from '@/components/ReauthBox'
import { RecoveryCodes } from '@/components/RecoveryCodes'
import { ApiError, errorMessage } from '@/lib/api'
import { staff, type MfaStatus, type TotpEnroll } from '@/lib/staff'
import { passkeysSupported, PasskeyCancelled, registerPasskey } from '@/lib/webauthn'

/**
 * Configuração dos métodos de verificação: aplicação de autenticação (TOTP), passkeys e códigos de recuperação.
 * Serve tanto no primeiro acesso (sessão pendente) como em «Segurança» (sessão ativa).
 */
export function MfaSetup({ status, onChanged }: { status: MfaStatus; onChanged: () => Promise<void> }) {
  const [enroll, setEnroll] = useState<TotpEnroll | null>(null)
  const [code, setCode] = useState('')
  const [label, setLabel] = useState('')
  const [codes, setCodes] = useState<string[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [reauth, setReauth] = useState<(() => void) | null>(null)

  async function attempt(fn: () => Promise<void>) {
    setBusy(true)
    setError(null)
    setNotice(null)
    try {
      await fn()
    } catch (e) {
      if (e instanceof ApiError && e.code === 'reauth_required') {
        setReauth(() => () => void attempt(fn)) // depois da prova, repete a ação
      } else if (e instanceof PasskeyCancelled) {
        setNotice(e.message)
      } else {
        setError(errorMessage(e))
      }
    } finally {
      setBusy(false)
    }
  }

  async function finished(r: { recoveryCodes: string[] | null; setupComplete?: boolean }, what: string) {
    await onChanged()
    if (r.recoveryCodes) setCodes(r.recoveryCodes)
    setNotice(
      r.setupComplete === false
        ? `${what} Falta ainda um método para a tua conta poder entrar.`
        : `${what}`,
    )
  }

  if (codes) return <RecoveryCodes codes={codes} onDone={() => setCodes(null)} />

  if (reauth) {
    return (
      <ReauthBox
        methods={status.allowedMethods}
        onCancel={() => setReauth(null)}
        onDone={() => {
          const again = reauth
          setReauth(null)
          again()
        }}
      />
    )
  }

  const anyMethod = status.totpEnrolled || status.passkeyEnrolled

  return (
    <div className="flex flex-col gap-6">
      {status.enrollmentRequired && (
        <Alert kind="info">A tua conta precisa de pelo menos um método de verificação. Configura a aplicação de autenticação ou uma passkey.</Alert>
      )}
      {error && <Alert>{error}</Alert>}
      {notice && <Alert kind="success">{notice}</Alert>}

      <section className="flex flex-col gap-3" aria-labelledby="sec-totp">
        <h2 id="sec-totp" className="font-medium">
          Aplicação de autenticação
        </h2>
        {status.totpEnrolled ? (
          <p className="text-sm text-muted-foreground">Configurada.</p>
        ) : enroll ? (
          <form
            className="flex flex-col gap-3"
            onSubmit={(e) => {
              e.preventDefault()
              void attempt(async () => {
                const r = await staff.totpConfirm(code.trim())
                setEnroll(null)
                setCode('')
                await finished(r, 'Aplicação de autenticação configurada.')
              })
            }}
          >
            <p className="text-sm text-muted-foreground">
              Lê o QR code com a tua aplicação (por exemplo, Palavras-passe da Apple, Google Authenticator ou Authy) e escreve o código de 6 dígitos que ela mostrar.
            </p>
            <div className="self-start rounded-md bg-white p-3">
              <QRCodeSVG value={enroll.otpAuthUri} size={168} />
            </div>
            <p className="text-sm">
              Se não conseguires ler o QR code, usa esta chave: <code className="break-all font-mono">{enroll.secret}</code>
            </p>
            <Field label="Código de 6 dígitos" value={code} onChange={(e) => setCode(e.target.value)} inputMode="numeric" autoComplete="one-time-code" />
            <div>
              <Button type="submit" disabled={busy || code.trim().length < 6}>
                Confirmar
              </Button>
            </div>
          </form>
        ) : (
          <div>
            <Button type="button" variant="outline" disabled={busy} onClick={() => void attempt(async () => setEnroll(await staff.totpEnroll()))}>
              Configurar
            </Button>
          </div>
        )}
      </section>

      <section className="flex flex-col gap-3" aria-labelledby="sec-passkey">
        <h2 id="sec-passkey" className="font-medium">
          Passkeys
        </h2>
        <p className="text-sm text-muted-foreground">
          {status.passkeyCount > 0 ? `${status.passkeyCount} registada(s).` : 'Ainda não tens nenhuma.'} Entras com impressão digital, rosto ou PIN do aparelho.
        </p>
        {passkeysSupported() ? (
          <form
            className="flex flex-wrap items-end gap-2"
            onSubmit={(e) => {
              e.preventDefault()
              void attempt(async () => {
                const r = await registerPasskey(label.trim() || 'Passkey')
                setLabel('')
                await finished(r, 'Passkey registada.')
              })
            }}
          >
            <div className="min-w-48 flex-1">
              <Field label="Nome (opcional)" value={label} onChange={(e) => setLabel(e.target.value)} maxLength={60} placeholder="Ex.: telemóvel" />
            </div>
            <Button type="submit" variant="outline" disabled={busy}>
              Adicionar passkey
            </Button>
          </form>
        ) : (
          <p className="text-sm text-muted-foreground">Este browser não suporta passkeys.</p>
        )}
      </section>

      {anyMethod && (
        <section className="flex flex-col gap-3" aria-labelledby="sec-recovery">
          <h2 id="sec-recovery" className="font-medium">
            Códigos de recuperação
          </h2>
          <p className="text-sm text-muted-foreground">Restam {status.recoveryCodesLeft}. Gerar novos invalida os anteriores.</p>
          <div>
            <Button
              type="button"
              variant="outline"
              disabled={busy}
              onClick={() =>
                void attempt(async () => {
                  const r = await staff.regenerateRecoveryCodes()
                  await finished({ recoveryCodes: r.recoveryCodes }, 'Novos códigos gerados.')
                })
              }
            >
              Gerar novos códigos
            </Button>
          </div>
        </section>
      )}
    </div>
  )
}
