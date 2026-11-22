import { useState, type FormEvent } from 'react'
import { Navigate, useNavigate } from 'react-router-dom'
import { useAuth } from '@/auth/auth-context'
import { AuthLayout } from '@/components/AuthLayout'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { errorMessage } from '@/lib/api'
import { staff } from '@/lib/staff'

export default function LoginPage() {
  const { status, session, notice, setSession } = useAuth()
  const nav = useNavigate()
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  if (status === 'in' && session) return <Navigate to={session.state === 'active' ? '/' : '/verificar'} replace />

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      const s = await staff.login(email.trim(), password)
      setSession(s)
      nav(s.state === 'active' ? '/' : '/verificar', { replace: true })
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <AuthLayout title="Entrar" subtitle="Painel de gestão GameHall">
      <form onSubmit={(e) => void submit(e)} className="flex flex-col gap-4">
        {notice && <Alert kind="info">{notice}</Alert>}
        <Field label="Email" type="email" autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} required />
        <Field
          label="Palavra-passe"
          type="password"
          autoComplete="current-password"
          value={password}
          onChange={(e) => setPassword(e.target.value)}
          required
        />
        {error && <Alert>{error}</Alert>}
        <Button type="submit" disabled={busy || !email || !password}>
          {busy ? 'A entrar…' : 'Entrar'}
        </Button>
      </form>
    </AuthLayout>
  )
}
