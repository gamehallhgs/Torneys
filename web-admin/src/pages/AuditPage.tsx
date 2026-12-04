import { useEffect, useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { AppShell } from '@/components/AppShell'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, formatDate, type AuditEntry, type AuditFilters } from '@/lib/admin'
import { errorMessage } from '@/lib/api'

const SELECT_CLASS = 'h-10 rounded-md border border-border bg-background px-3 text-sm'

/** Dia local (AAAA-MM-DD) → instante ISO do início desse dia; `plusDays` para o fim exclusivo. */
function dayToIso(day: string, plusDays = 0): string | undefined {
  if (!day) return undefined
  const d = new Date(`${day}T00:00:00`)
  if (Number.isNaN(d.getTime())) return undefined
  d.setDate(d.getDate() + plusDays)
  return d.toISOString()
}

function Json({ label, value }: { label: string; value: unknown }) {
  if (value === null || value === undefined) return null
  return (
    <details className="text-sm">
      <summary className="cursor-pointer text-muted-foreground">{label}</summary>
      <pre className="mt-1 overflow-x-auto rounded-md bg-muted p-2 text-xs">{JSON.stringify(value, null, 2)}</pre>
    </details>
  )
}

function Entry({ e }: { e: AuditEntry }) {
  return (
    <Card className="flex flex-col gap-1">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h2 className="font-mono text-base font-semibold">{e.action}</h2>
        <span className="text-sm text-muted-foreground">{formatDate(e.at)}</span>
      </div>
      <p className="text-sm text-muted-foreground">
        {e.actorEmail ?? 'Sistema'} ({e.actorRole}) · {e.targetType}
        {e.targetId ? ` ${e.targetId}` : ''}
        {e.clubName ? ` · ${e.clubName}` : ''}
      </p>
      {e.reason && <p className="text-sm">Motivo: {e.reason}</p>}
      <Json label="Antes" value={e.before} />
      <Json label="Depois" value={e.after} />
    </Card>
  )
}

export default function AuditPage() {
  const [params] = useSearchParams()
  // Os atalhos (Clubes, Torneios) abrem esta página já com o alvo preenchido.
  const [action, setAction] = useState('')
  const [actor, setActor] = useState('')
  const [targetType, setTargetType] = useState(params.get('targetType') ?? '')
  const [targetId, setTargetId] = useState(params.get('targetId') ?? '')
  const [clubId, setClubId] = useState(params.get('clubId') ?? '')
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const [actions, setActions] = useState<string[]>([])

  const [applied, setApplied] = useState<AuditFilters>({
    targetType: params.get('targetType') ?? undefined,
    targetId: params.get('targetId') ?? undefined,
    clubId: params.get('clubId') ?? undefined,
  })
  const [items, setItems] = useState<AuditEntry[] | null>(null)
  const [next, setNext] = useState<number | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    admin.auditActions().then((r) => setActions(r.items)).catch(() => setActions([]))
  }, [])

  // Nova pesquisa: recomeça do mais recente.
  useEffect(() => {
    let stale = false
    admin
      .audit(applied)
      .then((r) => {
        if (stale) return
        setItems(r.items)
        setNext(r.nextBefore)
        setError(null)
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [applied])

  async function loadMore(beforeId: number) {
    setBusy(true)
    try {
      const r = await admin.audit(applied, beforeId)
      setItems((prev) => [...(prev ?? []), ...r.items])
      setNext(r.nextBefore)
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  function search(e: FormEvent) {
    e.preventDefault()
    setApplied({
      action: action || undefined,
      actor: actor.trim() || undefined,
      targetType: targetType.trim() || undefined,
      targetId: targetId.trim() || undefined,
      clubId: clubId || undefined,
      from: dayToIso(from),
      to: dayToIso(to, 1),
    })
  }

  function clear() {
    setAction('')
    setActor('')
    setTargetType('')
    setTargetId('')
    setClubId('')
    setFrom('')
    setTo('')
    setApplied({})
  }

  async function exportCsv() {
    setError(null)
    try {
      const blob = await admin.auditCsv(applied)
      const url = URL.createObjectURL(blob)
      const a = document.createElement('a')
      a.href = url
      a.download = `auditoria-${new Date().toISOString().slice(0, 10)}.csv`
      a.click()
      URL.revokeObjectURL(url)
    } catch (e) {
      setError(errorMessage(e))
    }
  }

  return (
    <AppShell>
      <h1 className="text-xl font-semibold">Auditoria</h1>
      <p className="text-sm text-muted-foreground">
        Tudo o que o staff altera fica aqui, do mais recente para o mais antigo. Só se lê; nada se apaga. Exportar também fica registado.
      </p>
      {clubId && (
        <Alert kind="info">
          A mostrar só a atividade de um clube{items?.find((i) => i.clubName)?.clubName ? `: ${items.find((i) => i.clubName)?.clubName}` : ''} (contas, convites, locais, rascunhos, pedidos e suspensões).{' '}
          <button
            type="button"
            className="underline"
            onClick={() => {
              setClubId('')
              setApplied((a) => ({ ...a, clubId: undefined }))
            }}
          >
            Ver todos os clubes
          </button>
        </Alert>
      )}
      <Card>
        <form onSubmit={search} className="flex flex-col gap-3" aria-label="Filtros da auditoria">
          <div className="flex flex-col gap-1">
            <label htmlFor="audit-action" className="text-sm font-medium">
              Ação
            </label>
            <select id="audit-action" className={SELECT_CLASS} value={action} onChange={(e) => setAction(e.target.value)}>
              <option value="">Todas</option>
              {actions.map((a) => (
                <option key={a} value={a}>
                  {a}
                </option>
              ))}
            </select>
          </div>
          <Field label="Quem (parte do email)" value={actor} onChange={(e) => setActor(e.target.value)} />
          <div className="grid gap-3 sm:grid-cols-2">
            <Field label="Tipo de alvo (ex.: tournament, club)" value={targetType} onChange={(e) => setTargetType(e.target.value)} />
            <Field label="Id do alvo" value={targetId} onChange={(e) => setTargetId(e.target.value)} />
            <Field label="Desde" type="date" value={from} onChange={(e) => setFrom(e.target.value)} />
            <Field label="Até (inclusive)" type="date" value={to} onChange={(e) => setTo(e.target.value)} />
          </div>
          <div className="flex flex-wrap gap-2">
            <Button type="submit" size="sm">
              Pesquisar
            </Button>
            <Button type="button" size="sm" variant="outline" onClick={clear}>
              Limpar
            </Button>
            <Button type="button" size="sm" variant="outline" onClick={exportCsv}>
              Exportar CSV
            </Button>
          </div>
        </form>
      </Card>
      {error && <Alert>{error}</Alert>}
      {items === null && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
      {items?.length === 0 && <p className="text-sm text-muted-foreground">Nada encontrado com estes filtros.</p>}
      {items?.map((e) => <Entry key={e.id} e={e} />)}
      {next !== null && (
        <div>
          <Button variant="outline" size="sm" disabled={busy} onClick={() => void loadMore(next)}>
            Carregar mais
          </Button>
        </div>
      )}
    </AppShell>
  )
}
