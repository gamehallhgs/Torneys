import { render } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { vi } from 'vitest'
import { AppRoutes } from './App'
import { AuthProvider } from './auth/AuthProvider'
import type { MfaStatus, StaffSession } from './lib/staff'

export const account = { id: 'u1', email: 'ana@gamehall.pt', displayName: 'Ana', role: 'admin', club: null }

export const sessionOf = (state: 'pending_mfa' | 'active'): StaffSession => ({
  state,
  csrfToken: `csrf-${state}`,
  account,
  expiresAt: '2030-01-01T00:00:00Z',
  idleTimeoutMinutes: 30,
})

export const statusOf = (over: Partial<MfaStatus> = {}): MfaStatus => ({
  state: 'pending_mfa',
  totpEnrolled: true,
  totpPending: false,
  enrollmentRequired: false,
  allowedMethods: ['totp', 'recovery'],
  recoveryCodesLeft: 10,
  reauthValidUntil: null,
  passkeyEnrolled: false,
  passkeyCount: 0,
  ...over,
})

export const problem = (status: number, code: string, title: string, errors?: Record<string, string[]>) =>
  new Response(JSON.stringify({ status, title, code, errors }), { status })
export const ok = (body: unknown) => new Response(JSON.stringify(body), { status: 200 })
export const noContent = () => new Response(null, { status: 204 })

type Handler = (body: unknown, headers: Record<string, string>) => Response | Promise<Response>
export interface Call { key: string; body: unknown; headers: Record<string, string> }

/** Falso servidor: cada chave é «MÉTODO /caminho». Um pedido sem handler faz o teste falhar. */
export function mockApi(handlers: Record<string, Handler>) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init: RequestInit = {}) => {
      const key = `${(init.method ?? 'GET').toUpperCase()} ${url}`
      const headers = (init.headers ?? {}) as Record<string, string>
      const body = typeof init.body === 'string' ? JSON.parse(init.body) : init.body ?? undefined
      calls.push({ key, body, headers })
      const h = handlers[key]
      if (!h) throw new Error(`Pedido sem handler: ${key}`)
      return h(body, headers)
    }),
  )
  return { calls, of: (key: string) => calls.filter((c) => c.key === key) }
}

export function renderApp(path = '/') {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <AuthProvider>
        <AppRoutes />
      </AuthProvider>
    </MemoryRouter>,
  )
}
