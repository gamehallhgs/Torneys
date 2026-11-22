import { useEffect, useState, type FormEvent } from 'react'
import { AppShell } from '@/components/AppShell'
import { Field } from '@/components/Field'
import { SuspendBox } from '@/components/SuspendBox'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { admin, formatDate, type ClubSummary, type CreateClubInput } from '@/lib/admin'
import { ApiError, errorMessage } from '@/lib/api'

const EMPTY: CreateClubInput = { name: '', contactEmail: '', district: '', municipality: '', parish: '', managerEmail: '' }

function NewClubForm({ onCreated, onCancel }: { onCreated: (message: string) => void; onCancel: () => void }) {
  const [form, setForm] = useState<CreateClubInput>(EMPTY)
  const [fields, setFields] = useState<Record<string, string[]>>({})
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const set = (k: keyof CreateClubInput) => (e: React.ChangeEvent<HTMLInputElement>) => setForm({ ...form, [k]: e.target.value })

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFields({})
    try {
      const r = await admin.createClub(form)
      onCreated(
        r.emailSent
          ? `Clube «${r.club.name}» criado. O convite foi enviado para ${form.managerEmail.trim()}.`
          : `Clube «${r.club.name}» criado, mas o email do convite não saiu. Usa «Reenviar convite».`,
      )
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fields).length > 0) setFields(err.fields)
      else setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card>
      <form onSubmit={submit} className="flex flex-col gap-3" aria-label="Novo clube">
        <h2 className="text-lg font-semibold">Novo clube</h2>
        <Field label="Nome do clube" value={form.name} onChange={set('name')} errors={fields.name} />
        <Field label="Email de contacto do clube" type="email" value={form.contactEmail} onChange={set('contactEmail')} errors={fields.contactEmail} />
        <div className="grid gap-3 sm:grid-cols-3">
          <Field label="Distrito" value={form.district} onChange={set('district')} errors={fields.district} />
          <Field label="Concelho" value={form.municipality} onChange={set('municipality')} errors={fields.municipality} />
          <Field label="Freguesia" value={form.parish} onChange={set('parish')} errors={fields.parish} />
        </div>
        <Field label="Email do gestor a convidar" type="email" value={form.managerEmail} onChange={set('managerEmail')} errors={fields.managerEmail} />
        <p className="text-sm text-muted-foreground">O gestor recebe um convite válido 72 horas para escolher o nome e a palavra-passe.</p>
        {error && <Alert>{error}</Alert>}
        <div className="flex gap-2">
          <Button type="submit" disabled={busy}>
            Criar clube e convidar gestor
          </Button>
          <Button type="button" variant="outline" onClick={onCancel}>
            Cancelar
          </Button>
        </div>
      </form>
    </Card>
  )
}

function ClubCard({ club, onChanged }: { club: ClubSummary; onChanged: (message: string) => void }) {
  const inv = club.invitation
  const [email, setEmail] = useState(inv?.email ?? '')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [asking, setAsking] = useState(false)
  const canEditEmail = !inv?.forTransfer && !club.manager

  async function resend() {
    setBusy(true)
    setError(null)
    try {
      const r = await admin.resendInvitation(club.id, canEditEmail ? email.trim() : undefined)
      onChanged(
        r.emailSent
          ? `Convite reenviado para ${r.invitation.email}.`
          : `O convite foi criado, mas o email não saiu. Tenta reenviar outra vez.`,
      )
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  const place = [club.parish, club.municipality, club.district].filter(Boolean).join(', ')
  const showResend = inv !== null || club.manager === null

  return (
    <Card className="flex flex-col gap-2">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h2 className="text-lg font-semibold">{club.name}</h2>
        {club.status === 'suspended' && <span className="text-sm text-destructive">Suspenso</span>}
      </div>
      {place && <p className="text-sm text-muted-foreground">{place}</p>}
      {club.contactEmail && <p className="text-sm text-muted-foreground">Contacto: {club.contactEmail}</p>}

      {club.manager && (
        <p className="text-sm">
          Gestor: <strong>{club.manager.displayName}</strong> ({club.manager.email})
        </p>
      )}
      {inv && (
        <p className="text-sm">
          {inv.forTransfer ? 'Transferência por aceitar' : 'Convite por aceitar'}: {inv.email} ·{' '}
          {inv.expired ? <span className="text-destructive">expirou a {formatDate(inv.expiresAt)}</span> : <>válido até {formatDate(inv.expiresAt)}</>}
        </p>
      )}
      {!club.manager && !inv && <p className="text-sm text-muted-foreground">Sem gestor nem convite.</p>}

      {showResend && (
        <div className="mt-1 flex flex-col gap-2 border-t border-border pt-3">
          {canEditEmail && (
            <Field label={`Email do gestor (${club.name})`} type="email" value={email} onChange={(e) => setEmail(e.target.value)} />
          )}
          {error && <Alert>{error}</Alert>}
          <div>
            <Button variant="outline" size="sm" disabled={busy || (canEditEmail && !email.trim())} onClick={() => void resend()}>
              {inv ? 'Reenviar convite' : 'Convidar gestor'}
            </Button>
          </div>
        </div>
      )}
      {!asking && (
        <div>
          <Button variant="outline" size="sm" onClick={() => setAsking(true)}>
            {club.status === 'suspended' ? 'Reativar clube' : 'Suspender clube'}
          </Button>
        </div>
      )}
      {asking && (
        <SuspendBox
          kind={club.status === 'suspended' ? 'club_reactivate' : 'club_suspend'}
          targetId={club.id}
          targetName={club.name}
          submitLabel={club.status === 'suspended' ? 'Reativar' : 'Suspender'}
          onDone={() => undefined}
          onCancel={() => setAsking(false)}
        />
      )}
    </Card>
  )
}

export default function ClubsPage() {
  const [clubs, setClubs] = useState<ClubSummary[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [creating, setCreating] = useState(false)
  const [tick, setTick] = useState(0)

  useEffect(() => {
    let stale = false
    admin
      .clubs()
      .then((r) => {
        if (!stale) {
          setClubs(r.items)
          setError(null)
        }
      })
      .catch((e) => {
        if (!stale) setError(errorMessage(e))
      })
    return () => {
      stale = true
    }
  }, [tick])

  function changed(message: string) {
    setNotice(message)
    setCreating(false)
    setTick((t) => t + 1)
  }

  return (
    <AppShell>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h1 className="text-xl font-semibold">Clubes</h1>
        {!creating && <Button onClick={() => setCreating(true)}>Novo clube</Button>}
      </div>
      {notice && <Alert kind="success">{notice}</Alert>}
      {error && <Alert>{error}</Alert>}
      {creating && <NewClubForm onCreated={changed} onCancel={() => setCreating(false)} />}
      {clubs === null && !error && <p className="text-sm text-muted-foreground">A carregar…</p>}
      {clubs?.length === 0 && <p className="text-sm text-muted-foreground">Ainda não há clubes. Cria o primeiro.</p>}
      {clubs?.map((c) => <ClubCard key={c.id} club={c} onChanged={changed} />)}
    </AppShell>
  )
}
