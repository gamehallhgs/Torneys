import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react'
import { ApiError, setCsrfToken } from '@/lib/api'
import { staff, type StaffSession } from '@/lib/staff'
import { AuthContext, type AuthValue } from './auth-context'

export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSessionState] = useState<StaffSession | null>(null)
  const [status, setStatus] = useState<AuthValue['status']>('loading')
  const [notice, setNotice] = useState<string | null>(null)

  const setSession = useCallback((s: StaffSession) => {
    setCsrfToken(s.csrfToken)
    setSessionState(s)
    setNotice(null)
    setStatus('in')
  }, [])

  const clearLocal = useCallback((message?: string) => {
    setCsrfToken(null)
    setSessionState(null)
    setNotice(message ?? null)
    setStatus('anon')
  }, [])

  const refresh = useCallback(async () => {
    try {
      const s = await staff.session()
      setSession(s)
      return s
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) {
        clearLocal()
        return null
      }
      throw e
    }
  }, [setSession, clearLocal])

  // No arranque: já existe uma sessão (cookie)? Qualquer falha (401 ou API em baixo) = sem sessão.
  useEffect(() => {
    let stale = false
    staff
      .session()
      .then((s) => !stale && setSession(s))
      .catch(() => !stale && clearLocal())
    return () => {
      stale = true
    }
  }, [setSession, clearLocal])

  const signOut = useCallback(async () => {
    try {
      await staff.logout()
    } catch {
      // se a API não responder, o painel esquece a sessão na mesma; o cookie expira no servidor
    }
    clearLocal()
  }, [clearLocal])

  const value = useMemo(
    () => ({ status, session, notice, setSession, refresh, clearLocal, signOut }),
    [status, session, notice, setSession, refresh, clearLocal, signOut],
  )
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}
