import { useCallback } from 'react'
import { useNavigate } from 'react-router-dom'
import { useAuth } from '@/auth/auth-context'
import { AuthLayout } from '@/components/AuthLayout'
import { MfaSetup } from '@/components/MfaSetup'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { useMfaStatus } from '@/lib/useMfaStatus'

/** Primeiro acesso: configurar o(s) método(s) de verificação antes de a sessão ficar ativa. */
export default function SetupMfaPage() {
  const { session, refresh, signOut } = useAuth()
  const nav = useNavigate()
  const { status, error, reload } = useMfaStatus()

  const changed = useCallback(async () => {
    await refresh() // a sessão pode ter ficado ativa (e o cookie e o token CSRF mudam)
    reload()
  }, [refresh, reload])

  const active = session?.state === 'active'

  return (
    <AuthLayout title="Configurar verificação em dois passos" subtitle="Protege a tua conta de gestão.">
      {error && <Alert>{error}</Alert>}
      {status && <MfaSetup status={status} onChanged={changed} />}
      {active && (
        <Button type="button" onClick={() => nav('/', { replace: true })}>
          Continuar para o painel
        </Button>
      )}
      <Button type="button" variant="outline" size="sm" onClick={() => void signOut().then(() => nav('/entrar', { replace: true }))}>
        Cancelar e sair
      </Button>
    </AuthLayout>
  )
}
