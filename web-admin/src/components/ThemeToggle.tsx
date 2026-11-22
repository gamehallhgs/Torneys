import { Monitor, Moon, Sun } from 'lucide-react'
import { setThemePref, type ThemePref } from '@/lib/theme'
import { useTheme } from '@/lib/useTheme'
import { cn } from '@/lib/utils'

const OPTIONS: { value: ThemePref; label: string; Icon: typeof Sun }[] = [
  { value: 'system', label: 'Sistema', Icon: Monitor },
  { value: 'light', label: 'Claro', Icon: Sun },
  { value: 'dark', label: 'Escuro', Icon: Moon },
]

/** Três botões: seguir o sistema, claro ou escuro. */
export function ThemeToggle({ className }: { className?: string }) {
  const { pref } = useTheme()
  return (
    <div role="group" aria-label="Tema" className={cn('inline-flex rounded-md border border-border p-0.5', className)}>
      {OPTIONS.map(({ value, label, Icon }) => (
        <button
          key={value}
          type="button"
          title={label}
          aria-label={label}
          aria-pressed={pref === value}
          onClick={() => setThemePref(value)}
          className={cn(
            'inline-flex h-7 w-7 items-center justify-center rounded text-muted-foreground transition-colors hover:text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring',
            pref === value && 'bg-primary text-primary-foreground hover:text-primary-foreground',
          )}
        >
          <Icon className="h-4 w-4" aria-hidden="true" />
        </button>
      ))}
    </div>
  )
}
