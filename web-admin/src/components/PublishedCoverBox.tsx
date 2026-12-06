import { useEffect, useMemo, useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { admin, type PublishedTournament } from '@/lib/admin'
import { errorMessage } from '@/lib/api'

const MAX_COVER_BYTES = 5 * 1024 * 1024

/**
 * 14j: capa de um torneio já publicado. O gestor escolhe uma imagem (vê a pré-visualização antes de guardar) ou remove a atual.
 * Não avisa os jogadores. Nada acontece até se abrir a caixa.
 */
export function PublishedCoverBox({ t, onChanged }: { t: PublishedTournament; onChanged: (message: string) => void }) {
  const [picked, setPicked] = useState<File | null>(null)
    const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const inputId = `published-cover-${t.id}`

  const preview = useMemo(
    () => (picked && typeof URL.createObjectURL === 'function' ? URL.createObjectURL(picked) : null),
    [picked],
  )
  useEffect(() => () => {
    if (preview && typeof URL.revokeObjectURL === 'function') URL.revokeObjectURL(preview)
  }, [preview])

  function pick(file: File | undefined) {
    setError(null)
    if (!file) return
    if (!['image/jpeg', 'image/png', 'image/webp'].includes(file.type)) {
      setError('Escolhe uma imagem JPG, PNG ou WebP.')
      return
    }
    if (file.size > MAX_COVER_BYTES) {
      setError('A imagem é grande de mais (máximo 5 MB).')
      return
    }
    setPicked(file)
  }

  async function save() {
    if (!picked) return
    setBusy(true)
    setError(null)
    try {
      await admin.setPublishedCover(t.id, picked)
      setPicked(null)
      onChanged(`Capa de «${t.name}» atualizada.`)
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  async function remove() {
    setBusy(true)
    setError(null)
    try {
      await admin.removePublishedCover(t.id)
      onChanged(`Capa de «${t.name}» removida.`)
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="flex flex-col gap-2 border-t border-border pt-3" role="group" aria-label={`Capa de ${t.name}`}>
      {error && <Alert>{error}</Alert>}
      <div className="flex flex-wrap items-center gap-3">
        {t.hasCover && !picked && (
          <img
            src={`/api/v1/staff/club-tournaments/${t.id}/cover?size=thumb&v=${t.coverKey ?? ''}`}
            alt={`Capa atual de ${t.name}`}
            className="h-24 w-40 rounded-md border border-border object-cover"
          />
        )}
        {picked && preview && <img src={preview} alt="Pré-visualização da nova capa" className="h-24 w-40 rounded-md border border-border object-cover" />}
        <div className="flex flex-col gap-1">
          <label htmlFor={inputId} className="text-sm font-medium">{t.hasCover ? 'Escolher outra imagem' : 'Escolher imagem de capa'}</label>
          <input id={inputId} type="file" accept="image/jpeg,image/png,image/webp" disabled={busy} onChange={(e) => pick(e.target.files?.[0])} />
          <p className="text-xs text-muted-foreground">JPG, PNG ou WebP, até 5 MB. Os jogadores não são avisados desta alteração.</p>
        </div>
      </div>
      <div className="flex flex-wrap gap-2">
        {picked && (
          <>
            <Button size="sm" disabled={busy} onClick={() => void save()}>Guardar capa</Button>
            <Button size="sm" variant="outline" disabled={busy} onClick={() => setPicked(null)}>Cancelar</Button>
          </>
        )}
        {t.hasCover && !picked && (
          <Button size="sm" variant="outline" disabled={busy} onClick={() => void remove()}>Remover capa</Button>
        )}
      </div>
    </div>
  )
}
