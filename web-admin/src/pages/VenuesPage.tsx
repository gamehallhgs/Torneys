import { useEffect, useState, type FormEvent } from 'react'
import { Link, useParams } from 'react-router-dom'
import { useAuth } from '@/auth/auth-context'
import { AppShell } from '@/components/AppShell'
import { Field } from '@/components/Field'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, geo, type GeoDistrict, type Venue, type VenueInput } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

const EMPTY = { name: '', address: '', district: '', municipality: '', latitude: '', longitude: '' }
type Form = typeof EMPTY

const SELECT_CLASS = 'h-9 rounded-md border border-border bg-transparent px-3 text-sm'

/**
 * Locais de jogo do clube. O gestor (13a-2) gere os do seu clube; o admin (13a-3, rota /clubes/:clubId/locais) gere os de qualquer clube
 * e tem de indicar sempre o motivo (fica na auditoria). Com o clube suspenso o gestor só lê.
 */
export default function VenuesPage() {
  const { session } = useAuth()
  const { clubId } = useParams()
  const isAdmin = clubId !== undefined
  const suspended = !isAdmin && session?.account.club?.status === 'suspended'
  const [clubName, setClubName] = useState<string | null>(null)
  const [reason, setReason] = useState('')
  const reasonOk = !isAdmin || reason.trim().length >= 3
  const [venues, setVenues] = useState<Venue[] | null>(null)
  const [districts, setDistricts] = useState<GeoDistrict[]>([])
  const [showArchived, setShowArchived] = useState(false)
  const [tick, setTick] = useState(0)
  const [error, setError] = useState<string | null>(null)
  const [editing, setEditing] = useState<string | 'new' | null>(null)
  const [form, setForm] = useState<Form>(EMPTY)
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [busy, setBusy] = useState(false)
  const [asking, setAsking] = useState<string | null>(null)
  const [askReason, setAskReason] = useState('')
  const [notice, setNotice] = useState<string | null>(null)

  useEffect(() => {
    let stale = false
    geo
      .districts()
      .then((d) => {
        if (!stale) setDistricts(d)
      })
      .catch((e) => {
        if (!stale) setError(`Não foi possível carregar os distritos: ${errorMessage(e)}`)
      })
    return () => {
      stale = true
    }
  }, [])

  useEffect(() => {
    let stale = false
    ;(clubId ? admin.clubVenues(clubId, showArchived) : admin.venues(showArchived))
      .then((r) => {
        if (!stale) setVenues(r.items)
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [showArchived, tick, clubId])

  useEffect(() => {
    if (!clubId) return
    let stale = false
    admin
      .clubs()
      .then((r) => {
        if (!stale) setClubName(r.items.find((c) => c.id === clubId)?.name ?? null)
      })
      .catch(() => undefined)
    return () => {
      stale = true
    }
  }, [clubId])

  const municipalities = districts.find((d) => d.name === form.district)?.municipalities ?? []
  const set = (k: keyof Form) => (e: { target: { value: string } }) =>
    setForm((f) => ({ ...f, [k]: e.target.value, ...(k === 'district' ? { municipality: '' } : {}) }))

  function startNew() {
    setForm(EMPTY)
    setFields({})
    setEditing('new')
  }

  function startEdit(v: Venue) {
    setForm({
      name: v.name,
      address: v.address,
      district: v.district,
      municipality: v.municipality,
      latitude: v.latitude === null ? '' : String(v.latitude),
      longitude: v.longitude === null ? '' : String(v.longitude),
    })
    setFields({})
    setEditing(v.id)
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFields({})
    const input: VenueInput = {
      name: form.name,
      address: form.address,
      district: form.district,
      municipality: form.municipality,
      latitude: form.latitude.trim() === '' ? null : Number(form.latitude.replace(',', '.')),
      longitude: form.longitude.trim() === '' ? null : Number(form.longitude.replace(',', '.')),
    }
    try {
      if (clubId) {
        if (editing === 'new') await admin.adminCreateVenue(clubId, input, reason.trim())
        else if (editing) await admin.adminUpdateVenue(clubId, editing, input, reason.trim())
      } else if (editing === 'new') await admin.createVenue(input)
      else if (editing) await admin.updateVenue(editing, input)
      setEditing(null)
      setReason('')
      setTick((t) => t + 1)
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fields).length > 0) setFields(err.fields)
      else setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  async function toggleArchive(v: Venue) {
    setError(null)
    try {
      if (clubId) {
        if (v.archived) await admin.adminRestoreVenue(clubId, v.id, reason.trim())
        else await admin.adminArchiveVenue(clubId, v.id, reason.trim())
      } else if (v.archived) await admin.restoreVenue(v.id)
      else await admin.archiveVenue(v.id)
      setTick((t) => t + 1)
    } catch (err) {
      setError(errorMessage(err))
    }
  }

  async function sendRestoreRequest(e: FormEvent, v: Venue) {
    e.preventDefault()
    setError(null)
    setNotice(null)
    try {
      await admin.requestVenueRestore(v.id, askReason.trim())
      setAsking(null)
      setAskReason('')
      setNotice('Pedido enviado. Os administradores foram avisados e vais receber um email com a decisão.')
      setTick((t) => t + 1)
    } catch (err) {
      setError(errorMessage(err))
    }
  }

  return (
    <AppShell>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h1 className="text-xl font-semibold">{isAdmin ? `Locais de jogo${clubName ? ` · ${clubName}` : ''}` : 'Locais de jogo'}</h1>
        <Button onClick={startNew} disabled={suspended || editing !== null}>
          Novo local
        </Button>
      </div>
      <p className="text-sm text-muted-foreground">
        {isAdmin
          ? 'Como administrador podes criar, editar, arquivar e recuperar os locais deste clube. O motivo é obrigatório e fica na Auditoria.'
          : 'Os pavilhões e campos do teu clube. Ao criar um torneio escolhes o local predefinido. Não se apagam: arquivam-se e podem recuperar-se.'}
      </p>
      {isAdmin && (
        <>
          <Link className="text-sm underline" to="/clubes">← Clubes</Link>
          <Field label="Motivo (obrigatório para guardar, arquivar ou recuperar)" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={1000} errors={fields.reason} />
        </>
      )}
      {suspended && <Alert>O clube está suspenso: só podes consultar os locais.</Alert>}
      {error && <Alert>{error}</Alert>}
      {notice && <Alert kind="success">{notice}</Alert>}

      {editing !== null && (
        <Card>
          <form onSubmit={submit} className="flex flex-col gap-3" aria-label="Local">
            <h2 className="font-medium">{editing === 'new' ? 'Novo local' : 'Editar local'}</h2>
            <Field label="Nome" value={form.name} onChange={set('name')} maxLength={120} errors={fields.name} />
            <Field label="Morada" value={form.address} onChange={set('address')} maxLength={200} errors={fields.address} />
            <div className="flex flex-col gap-1">
              <label htmlFor="venue-district" className="text-sm font-medium">Distrito</label>
              <select id="venue-district" className={SELECT_CLASS} value={form.district} onChange={set('district')}>
                <option value="">Escolhe…</option>
                {districts.map((d) => (
                  <option key={d.name} value={d.name}>{d.name}</option>
                ))}
              </select>
              {fields.district?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
            </div>
            <div className="flex flex-col gap-1">
              <label htmlFor="venue-municipality" className="text-sm font-medium">Concelho</label>
              <select id="venue-municipality" className={SELECT_CLASS} value={form.municipality} onChange={set('municipality')} disabled={!form.district}>
                <option value="">Escolhe…</option>
                {municipalities.map((m) => (
                  <option key={m} value={m}>{m}</option>
                ))}
              </select>
              {fields.municipality?.map((m) => <p key={m} className="text-sm text-destructive">{m}</p>)}
            </div>
            <div className="grid grid-cols-2 gap-3">
              <Field label="Latitude (opcional)" value={form.latitude} onChange={set('latitude')} inputMode="decimal" errors={fields.latitude} />
              <Field label="Longitude (opcional)" value={form.longitude} onChange={set('longitude')} inputMode="decimal" errors={fields.longitude} />
            </div>
            <div className="flex gap-2">
              <Button type="submit" disabled={busy || !reasonOk}>Guardar</Button>
              <Button type="button" variant="outline" onClick={() => setEditing(null)}>Cancelar</Button>
            </div>
          </form>
        </Card>
      )}

      <label className="flex items-center gap-2 text-sm">
        <input type="checkbox" checked={showArchived} onChange={(e) => setShowArchived(e.target.checked)} />
        Mostrar arquivados
      </label>
      {venues === null && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
      {venues?.length === 0 && <p className="text-sm text-muted-foreground">Ainda não há locais.</p>}
      <ul className="flex flex-col gap-3">
        {venues?.map((v) => {
          // 13a-4: arquivado pelo administrador, o gestor não recupera sozinho: pede.
          const needsRequest = !isAdmin && v.archived && v.archivedByAdmin === true
          const req = v.restoreRequest
          const pending = req?.status === 'pending'
          return (
            <li key={v.id}>
              <Card className="flex flex-col gap-3">
                <div className="flex flex-wrap items-center justify-between gap-3">
                  <div>
                    <p className="font-medium">
                      {v.name}
                      {v.archived && (
                        <span className="ml-2 text-sm text-muted-foreground">
                          ({v.archivedByAdmin ? 'arquivado pelo administrador' : 'arquivado'})
                        </span>
                      )}
                    </p>
                    <p className="text-sm text-muted-foreground">{v.address}, {v.municipality}, {v.district}</p>
                  </div>
                  <div className="flex gap-2">
                    <Button size="sm" variant="outline" disabled={suspended || v.archived || editing !== null} onClick={() => startEdit(v)}>
                      Editar
                    </Button>
                    {needsRequest ? (
                      <Button
                        size="sm"
                        variant="outline"
                        disabled={suspended || pending || asking !== null}
                        onClick={() => { setAsking(v.id); setAskReason(''); setNotice(null) }}
                      >
                        Pedir recuperação
                      </Button>
                    ) : (
                      <Button size="sm" variant="outline" disabled={suspended || !reasonOk} onClick={() => void toggleArchive(v)}>
                        {v.archived ? 'Recuperar' : 'Arquivar'}
                      </Button>
                    )}
                  </div>
                </div>
                {v.archived && v.archivedByAdmin && (
                  <div className="text-sm">
                    {v.archiveReason && <p>Motivo do administrador: «{v.archiveReason}»</p>}
                    {needsRequest && !req && <p className="text-muted-foreground">Para voltar a usar este local, pede a recuperação: um administrador decide.</p>}
                    {req && (
                      <p className="text-muted-foreground">
                        {req.status === 'pending' && 'Pedido de recuperação enviado, à espera de um administrador.'}
                        {req.status === 'rejected' && `Pedido de recuperação rejeitado${req.decisionNote ? `: «${req.decisionNote}»` : '.'} Podes pedir de novo.`}
                        {req.status === 'expired' && 'O pedido de recuperação expirou sem decisão. Podes pedir de novo.'}
                        {req.status === 'cancelled' && 'O pedido de recuperação ficou sem efeito. Podes pedir de novo.'}
                        {req.status === 'executed' && 'Pedido de recuperação aceite.'}
                      </p>
                    )}
                  </div>
                )}
                {asking === v.id && (
                  <form onSubmit={(e) => void sendRestoreRequest(e, v)} className="flex flex-col gap-2 border-t border-border pt-3" aria-label="Pedir recuperação">
                    <Field label="Porque queres recuperar este local?" value={askReason} onChange={(e) => setAskReason(e.target.value)} maxLength={1000} />
                    <div className="flex gap-2">
                      <Button type="submit" disabled={askReason.trim().length < 3}>Enviar pedido</Button>
                      <Button type="button" variant="outline" onClick={() => setAsking(null)}>Cancelar</Button>
                    </div>
                  </form>
                )}
              </Card>
            </li>
          )
        })}
      </ul>
    </AppShell>
  )
}
