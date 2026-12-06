import { useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { admin, formatDate, GENDER_LABEL, type TeamMembersResult } from '@/lib/admin'
import { errorMessage } from '@/lib/api'

/** 15a: «Ver jogadores» — carrega a lista só quando se pede (cada consulta fica registada na auditoria). */
export function TeamMembers({ tournamentId, teamId, teamName }: { tournamentId: string; teamId: string; teamName: string }) {
  const [open, setOpen] = useState(false)
  const [data, setData] = useState<TeamMembersResult | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  async function show() {
    setBusy(true)
    setError(null)
    try {
      setData(await admin.teamMembers(tournamentId, teamId))
      setOpen(true)
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="flex flex-col gap-2">
      {!open && (
        <div>
          <Button size="sm" variant="outline" disabled={busy} aria-label={`Ver jogadores de ${teamName}`} onClick={show}>Ver jogadores</Button>
        </div>
      )}
      {error && <Alert>{error}</Alert>}
      {open && data && (
        <div className="flex flex-col gap-1 rounded-md border border-border p-3" aria-label={`Jogadores de ${teamName}`}>
          <div className="flex items-center justify-between gap-2">
            <p className="text-sm font-medium">
              Jogadores de {data.team.name}
              {data.team.withdrawn && <span className="ml-2 rounded bg-muted px-1.5 py-0.5 text-xs">Saiu</span>}
            </p>
            <Button size="sm" variant="outline" onClick={() => setOpen(false)}>Fechar</Button>
          </div>
          {data.team.withdrawn && data.team.withdrawnReason && (
            <p className="text-xs text-muted-foreground">Motivo: {data.team.withdrawnReason}</p>
          )}
          <div className="overflow-x-auto">
            <table className="w-full text-left text-sm">
              <thead>
                <tr className="border-b border-border text-muted-foreground">
                  <th className="py-1 pr-3 font-medium">Nome</th>
                  <th className="py-1 pr-3 font-medium">Idade</th>
                  <th className="py-1 pr-3 font-medium">Género</th>
                  <th className="py-1 pr-3 font-medium">Papel</th>
                  <th className="py-1 pr-3 font-medium">Pagou</th>
                  <th className="py-1 font-medium">Entrou em</th>
                </tr>
              </thead>
              <tbody>
                {data.members.map((m, i) => (
                  <tr key={`${m.name}-${i}`} className="border-b border-border/50">
                    <td className="py-1 pr-3">{m.name}</td>
                    <td className="py-1 pr-3">{m.age ?? '—'}</td>
                    <td className="py-1 pr-3">{m.gender ? (GENDER_LABEL[m.gender] ?? m.gender) : '—'}</td>
                    <td className="py-1 pr-3">{m.isLeader ? 'Líder' : 'Jogador'}</td>
                    <td className="py-1 pr-3">{m.paid ? 'Sim' : 'Não'}</td>
                    <td className="py-1">{m.joinedAt ? formatDate(m.joinedAt) : '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </div>
  )
}
