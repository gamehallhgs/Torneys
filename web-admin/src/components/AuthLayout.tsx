import type { ReactNode } from 'react'
import { ThemeToggle } from '@/components/ThemeToggle'
import { Card } from '@/components/ui/card'
import { useTheme } from '@/lib/useTheme'

export function Logo({ className = 'h-14 w-auto' }: { className?: string }) {
  const { resolved } = useTheme()
  return <img src={resolved === 'dark' ? '/logo-on-dark.png' : '/logo.png'} alt="GameHall" className={className} />
}

/** Cartão centrado com o logótipo: usado em todos os ecrãs antes de a sessão estar ativa. */
export function AuthLayout({ title, subtitle, children }: { title: string; subtitle?: string; children: ReactNode }) {
  return (
    <main className="mx-auto flex min-h-screen w-full max-w-md flex-col justify-center gap-6 px-4 py-10">
      <div className="flex items-center justify-between gap-4">
        <Logo />
        <ThemeToggle />
      </div>
      <Card className="flex flex-col gap-4">
        <div>
          <h1 className="text-xl font-semibold">{title}</h1>
          {subtitle && <p className="mt-1 text-sm text-muted-foreground">{subtitle}</p>}
        </div>
        {children}
      </Card>
    </main>
  )
}
