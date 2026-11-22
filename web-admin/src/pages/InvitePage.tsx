import { useEffect, useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { AuthLayout } from '@/components/AuthLayout'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { ApiError, errorMessage } from '@/lib/api'
import { ROLE_LABEL, staff, type InvitationInfo } from '@/lib/staff'

export default function InvitePage() {
  const [params] = useSearchParams()
  const token = params.get('token') ?? ''
  const [info, setInfo] = useState<InvitationInfo | null>(null)
  const [loadError, setLoadError] = useState<string | null>(token ? null : 'Falta o código do convite na ligação.')
  const [name, setName] = useState('')
  const [password, setPassword] = useState('')
  const [confirm, setConfirm] = useState('')
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [done, setDone] = useState(false)

  useEffect(() => {
    if (!token) return
    staff.inspectInvitation(token).then(setInfo).catch((e) => setLoadError(errorMessage(e)))
  }, [token])

  async function submit(e: FormEvent) {
    e.preventDefault()
    setError(null)
    setFields({})
    if (password !== confirm) {
      setFields({ confirm: ['As palavras-passe não coincidem.'] })
      return
    }
    setBusy(true)
    try {
      await staff.acceptInvitation(token, name.trim(), password)
      setDone(true)
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fields).length > 0) setFields(err.fields)
      else setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  if (done) {
    return (
      <AuthLayout title="Conta criada">
        <Alert kind="success">A tua conta está pronta. Entra com o teu email e a palavra-passe que escolheste.</Alert>
        <Button asChild>
          <Link to="/entrar">Ir para o início de sessão</Link>
        </Button>
      </AuthLayout>
    )
  }

  if (loadError) {
    return (
      <AuthLayout title="Convite">
        <Alert>{loadError}</Alert>
      </AuthLayout>
    )
  }

  if (!info) {
    return (
      <AuthLayout title="Convite">
        <p className="text-sm text-muted-foreground">A verificar o convite…</p>
      </AuthLayout>
    )
  }

  return (
    <AuthLayout
      title="Criar a tua conta"
      subtitle={`${ROLE_LABEL[info.role] ?? info.role}${info.clubName ? ` · ${info.clubName}` : ''} · ${info.email}`}
    >
      <form onSubmit={(e) => void submit(e)} className="flex flex-col gap-4">
        <Field label="Nome" value={name} onChange={(e) => setName(e.target.value)} errors={fields.displayName} maxLength={100} required />
        <Field
          label="Palavra-passe (mínimo 14 caracteres)"
          type="password"
          autoComplete="new-password"
          value={password}
          onChange={(e) => setPassword(e.target.value)}
          errors={fields.password}
          required
        />
        <Field
          label="Repete a palavra-passe"
          type="password"
          autoComplete="new-password"
          value={confirm}
          onChange={(e) => setConfirm(e.target.value)}
          errors={fields.confirm}
          required
        />
        {error && <Alert>{error}</Alert>}
        <Button type="submit" disabled={busy || !name.trim() || !password}>
          Criar conta
        </Button>
      </form>
    </AuthLayout>
  )
}
