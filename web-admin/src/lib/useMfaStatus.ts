import { useCallback, useEffect, useState } from 'react'
import { errorMessage } from './api'
import { staff, type MfaStatus } from './staff'

/** Estado do MFA da sessão atual; `reload` volta a perguntar à API. */
export function useMfaStatus() {
  const [status, setStatus] = useState<MfaStatus | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [tick, setTick] = useState(0)

  useEffect(() => {
    let stale = false
    staff
      .mfaStatus()
      .then((s) => {
        if (!stale) {
          setStatus(s)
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

  const reload = useCallback(() => setTick((t) => t + 1), [])
  return { status, error, reload }
}
