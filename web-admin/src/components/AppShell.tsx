import type { ReactNode } from 'react'
import { NavLink, useNavigate } from 'react-router-dom'
import { useAuth } from '@/auth/auth-context'
import { Logo } from '@/components/AuthLayout'
import { ThemeToggle } from '@/components/ThemeToggle'
import { Button } from '@/components/ui/button'
import { cn } from '@/lib/utils'

/** Cabeçalho com o menu (por papel) e a zona de conta; usado por todos os ecrãs com sessão ativa. */
export function AppShell({ children }: { children: ReactNode }) {
  const { session, signOut } = useAuth()
  const nav = useNavigate()
  if (!session) return null

  const links = [
    { to: '/', label: 'Início', end: true },
    ...(session.account.role === 'admin'
      ? [
          { to: '/clubes', label: 'Clubes', end: false },
          { to: '/torneios', label: 'Torneios', end: false },
          { to: '/reembolsos', label: 'Reembolsos', end: false },
          { to: '/auditoria', label: 'Auditoria', end: false },
          { to: '/pedidos', label: 'Pedidos', end: false },
          { to: '/contestacoes', label: 'Contestações', end: false },
          { to: '/definicoes', label: 'Definições', end: false },
        ]
      : []),
    ...(session.account.role === 'manager'
      ? [
          { to: '/rascunhos', label: 'Torneios', end: false },
          { to: '/locais', label: 'Locais', end: false },
        ]
      : []),
    { to: '/formatos', label: 'Formatos', end: false },
    { to: '/seguranca', label: 'Segurança', end: false },
  ]

  return (
    <div className="mx-auto flex min-h-screen w-full max-w-4xl flex-col gap-6 px-4 py-6">
      <header className="flex flex-wrap items-center justify-between gap-4">
        <div className="flex flex-wrap items-center gap-6">
          <Logo className="h-12 w-auto" />
          <nav aria-label="Menu" className="flex flex-wrap gap-1">
            {links.map((l) => (
              <NavLink
                key={l.to}
                to={l.to}
                end={l.end}
                className={({ isActive }) =>
                  cn('rounded-md px-3 py-1.5 text-sm font-medium hover:bg-border/40', isActive && 'bg-border/60')
                }
              >
                {l.label}
              </NavLink>
            ))}
          </nav>
        </div>
        <div className="flex items-center gap-2">
          <ThemeToggle />
          <Button variant="outline" size="sm" onClick={() => void signOut().then(() => nav('/entrar', { replace: true }))}>
            Terminar sessão
          </Button>
        </div>
      </header>
      <main className="flex flex-col gap-6">{children}</main>
    </div>
  )
}
