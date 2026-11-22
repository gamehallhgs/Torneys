import { cn } from '@/lib/utils'

export function Alert({ kind = 'error', children }: { kind?: 'error' | 'info' | 'success'; children: React.ReactNode }) {
  return (
    <div
      role={kind === 'error' ? 'alert' : 'status'}
      className={cn(
        'rounded-md border px-3 py-2 text-sm',
        kind === 'error' && 'border-destructive/50 text-destructive',
        kind === 'info' && 'border-border text-muted-foreground',
        kind === 'success' && 'border-ring/50 text-foreground',
      )}
    >
      {children}
    </div>
  )
}
