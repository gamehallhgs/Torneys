import { useAuth } from '@/auth/auth-context'
import { AppShell } from '@/components/AppShell'
import { Card } from '@/components/ui/card'
import { ROLE_LABEL } from '@/lib/staff'

export default function HomePage() {
  const { session } = useAuth()
  if (!session) return null
  const a = session.account

  return (
    <AppShell>
      <Card className="flex flex-col gap-2">
        <h1 className="text-xl font-semibold">Olá, {a.displayName}</h1>
        <p className="text-sm text-muted-foreground">
          {ROLE_LABEL[a.role] ?? a.role}
          {a.club ? ` · ${a.club.name}` : ''}
        </p>
        {a.club?.status === 'suspended' && (
          <p className="text-sm text-destructive">O clube está suspenso: a tua conta está em modo só de leitura.</p>
        )}
        <p className="text-sm text-muted-foreground">
          Os ecrãs de gestão de torneios e jogos chegam nas próximas fases. A sessão termina após {session.idleTimeoutMinutes} minutos sem atividade.
        </p>
      </Card>
    </AppShell>
  )
}
