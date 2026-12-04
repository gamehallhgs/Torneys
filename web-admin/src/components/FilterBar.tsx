import type { ReactNode } from 'react'
import { Button } from '@/components/ui/button'
import { cn } from '@/lib/utils'
import type { GeoDistrict } from '@/lib/admin'

const SELECT_CLASS = 'h-9 rounded-md border border-border bg-background px-3 text-sm'

export interface ToggleOption {
  value: string
  label: string
}

/** Botões que se ligam e desligam: vários podem estar ligados ao mesmo tempo (nenhum = sem filtro). */
export function ToggleGroup({
  label, options, selected, onChange,
}: { label: string; options: ToggleOption[]; selected: string[]; onChange: (next: string[]) => void }) {
  const toggle = (v: string) => onChange(selected.includes(v) ? selected.filter((x) => x !== v) : [...selected, v])
  return (
    <fieldset className="flex flex-col gap-1">
      <legend className="text-sm font-medium">{label}</legend>
      <div className="flex flex-wrap gap-2">
        {options.map((o) => {
          const on = selected.includes(o.value)
          return (
            <button
              key={o.value}
              type="button"
              aria-pressed={on}
              onClick={() => toggle(o.value)}
              className={cn(
                'rounded-md border border-border px-3 py-1 text-sm hover:bg-border/40',
                on && 'border-primary bg-primary text-primary-foreground hover:bg-primary',
              )}
            >
              {o.label}
            </button>
          )
        })}
      </div>
    </fieldset>
  )
}

/** Distrito e concelho (o concelho só se escolhe depois do distrito). */
export function PlaceFilter({
  districts, district, municipality, onChange, idPrefix,
}: {
  districts: GeoDistrict[]
  district: string
  municipality: string
  onChange: (district: string, municipality: string) => void
  idPrefix: string
}) {
  if (districts.length === 0) return null
  const municipalities = districts.find((d) => d.name === district)?.municipalities ?? []
  return (
    <div className="flex flex-wrap gap-3">
      <div className="flex flex-col gap-1">
        <label htmlFor={`${idPrefix}-district`} className="text-sm font-medium">Distrito</label>
        <select id={`${idPrefix}-district`} className={SELECT_CLASS} value={district} onChange={(e) => onChange(e.target.value, '')}>
          <option value="">Todos</option>
          {districts.map((d) => (
            <option key={d.name} value={d.name}>{d.name}</option>
          ))}
        </select>
      </div>
      <div className="flex flex-col gap-1">
        <label htmlFor={`${idPrefix}-municipality`} className="text-sm font-medium">Concelho</label>
        <select
          id={`${idPrefix}-municipality`}
          className={SELECT_CLASS}
          value={municipality}
          disabled={!district}
          onChange={(e) => onChange(district, e.target.value)}
        >
          <option value="">Todos</option>
          {municipalities.map((m) => (
            <option key={m} value={m}>{m}</option>
          ))}
        </select>
      </div>
    </div>
  )
}

/** Caixa de filtros com o contador «X de Y» e o botão para limpar. */
export function FilterPanel({
  shown, total, active, onClear, children,
}: { shown: number; total: number; active: boolean; onClear: () => void; children: ReactNode }) {
  return (
    <section aria-label="Filtros" className="flex flex-col gap-3 rounded-lg border border-border p-4">
      {children}
      <div className="flex flex-wrap items-center gap-3">
        <p className="text-sm text-muted-foreground" aria-live="polite">{shown} de {total}</p>
        {active && (
          <Button type="button" variant="outline" size="sm" onClick={onClear}>
            Limpar filtros
          </Button>
        )}
      </div>
    </section>
  )
}
