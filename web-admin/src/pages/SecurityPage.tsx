import { useCallback } from 'react'
import { useAuth } from '@/auth/auth-context'
import { AppShell } from '@/components/AppShell'
import { MfaSetup } from '@/components/MfaSetup'
import { Alert } from '@/components/ui/alert'
import { Card } from '@/components/ui/card'
import { useMfaStatus } from '@/lib/useMfaStatus'

export default function SecurityPage() {
  const { refresh } = useAuth()
  const { status, error, reload } = useMfaStatus()

  const changed = useCallback(async () => {
    await refresh()
    reload()
  }, [refresh, reload])

  return (
    <AppShell>
      <Card className="flex flex-col gap-4">
        <h1 className="text-xl font-semibold">Segurança da conta</h1>
        {error && <Alert>{error}</Alert>}
        {status && <MfaSetup status={status} onChanged={changed} />}
      </Card>
    </AppShell>
  )
}
