import { createContext, useContext } from 'react'
import type { StaffSession } from '@/lib/staff'

export interface AuthValue {
  /** 'loading' só no arranque, enquanto se pergunta à API se já há sessão. */
  status: 'loading' | 'anon' | 'in'
  session: StaffSession | null
  /** Mensagem a mostrar no ecrã de entrada (ex.: «demasiadas tentativas»). */
  notice: string | null
  /** Guarda uma sessão devolvida pela API (e o token CSRF que traz). */
  setSession: (s: StaffSession) => void
  /** Pergunta de novo à API (depois de ações que mudam o estado da sessão). Devolve a sessão ou null. */
  refresh: () => Promise<StaffSession | null>
  /** Esquece a sessão só no painel (a API já a terminou, ou o cookie foi apagado). */
  clearLocal: (notice?: string) => void
  /** Termina a sessão na API e no painel. */
  signOut: () => Promise<void>
}

export const AuthContext = createContext<AuthValue | null>(null)

export function useAuth(): AuthValue {
  const v = useContext(AuthContext)
  if (!v) throw new Error('useAuth fora do AuthProvider')
  return v
}
