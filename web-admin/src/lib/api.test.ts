import { afterEach, expect, test, vi } from 'vitest'
import { ApiError, apiFetch, setCsrfToken } from './api'

afterEach(() => {
  vi.unstubAllGlobals()
  setCsrfToken(null)
})

function stub(make: () => Response) {
  const fn = vi.fn(async () => make())
  vi.stubGlobal('fetch', fn)
  return fn
}

test('pedidos de escrita levam o token CSRF e o cookie (same-origin); leituras não', async () => {
  setCsrfToken('tok123')
  const fn = stub(() => new Response('{}', { status: 200 }))
  await apiFetch('/api/v1/staff/logout', { method: 'POST', body: {} })
  await apiFetch('/api/v1/staff/session')
  const [, escrita] = fn.mock.calls[0] as unknown as [string, RequestInit]
  const [, leitura] = fn.mock.calls[1] as unknown as [string, RequestInit]
  expect((escrita.headers as Record<string, string>)['X-CSRF-Token']).toBe('tok123')
  expect(escrita.credentials).toBe('same-origin')
  expect((leitura.headers as Record<string, string>)['X-CSRF-Token']).toBeUndefined()
})

test('erros da API viram ApiError com código e mensagem', async () => {
  stub(() => new Response(JSON.stringify({ code: 'csrf_failed', message: 'Pedido recusado.' }), { status: 403 }))
  const erro = await apiFetch('/api/v1/staff/logout', { method: 'POST', body: {} }).catch((e) => e)
  expect(erro).toBeInstanceOf(ApiError)
  expect(erro).toMatchObject({ status: 403, code: 'csrf_failed', message: 'Pedido recusado.' })
})
