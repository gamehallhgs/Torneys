import { useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'

/** Mostra os códigos de recuperação uma única vez; só deixa continuar depois de o utilizador confirmar que os guardou. */
export function RecoveryCodes({ codes, onDone }: { codes: string[]; onDone: () => void }) {
  const [saved, setSaved] = useState(false)
  return (
    <div className="flex flex-col gap-3">
      <Alert kind="info">
        Guarda estes {codes.length} códigos num sítio seguro. Cada um só funciona uma vez e <strong>não voltam a ser mostrados</strong>.
        Servem para entrares se perderes a aplicação ou a passkey.
      </Alert>
      <ul className="grid grid-cols-2 gap-2 font-mono text-sm" aria-label="Códigos de recuperação">
        {codes.map((c) => (
          <li key={c} className="rounded-md border border-border px-2 py-1">
            {c}
          </li>
        ))}
      </ul>
      <div className="flex flex-wrap gap-2">
        <Button type="button" variant="outline" size="sm" onClick={() => void navigator.clipboard?.writeText(codes.join('\n'))}>
          Copiar
        </Button>
      </div>
      <label className="flex items-center gap-2 text-sm">
        <input type="checkbox" checked={saved} onChange={(e) => setSaved(e.target.checked)} /> Guardei os códigos
      </label>
      <Button type="button" disabled={!saved} onClick={onDone}>
        Continuar
      </Button>
    </div>
  )
}
