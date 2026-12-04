// Cliente mínimo da API do staff. A sessão vai num cookie (o browser trata dele); o token CSRF
// devolvido no login tem de ir no cabeçalho X-CSRF-Token em todos os pedidos de escrita.

export class ApiError extends Error {
  readonly status: number
  readonly code: string | null
  /** Erros por campo (vêm em `errors` nas respostas de validação). */
  readonly fields: Record<string, string[]>

  constructor(status: number, code: string | null, message: string, fields: Record<string, string[]> = {}) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.code = code
    this.fields = fields
  }
}

let csrfToken: string | null = null

export function setCsrfToken(token: string | null) {
  csrfToken = token
}

const WRITE_METHODS = new Set(['POST', 'PUT', 'PATCH', 'DELETE'])

export async function apiFetch<T>(path: string, init: { method?: string; body?: unknown } = {}): Promise<T> {
  const method = (init.method ?? (init.body === undefined ? 'GET' : 'POST')).toUpperCase()
  const headers: Record<string, string> = { Accept: 'application/json' }
  if (init.body !== undefined) headers['Content-Type'] = 'application/json'
  if (WRITE_METHODS.has(method) && csrfToken) headers['X-CSRF-Token'] = csrfToken

  const res = await fetch(path, {
    method,
    headers,
    credentials: 'same-origin',
    body: init.body === undefined ? undefined : JSON.stringify(init.body),
  })

  return handle<T>(res)
}

/** Envia um ficheiro como corpo do pedido (ex.: a capa do torneio). O tipo vem do próprio ficheiro. */
export async function apiUpload<T>(path: string, file: Blob, method = 'PUT'): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json', 'Content-Type': file.type || 'application/octet-stream' }
  if (csrfToken) headers['X-CSRF-Token'] = csrfToken
  const res = await fetch(path, { method, headers, credentials: 'same-origin', body: file })
  return handle<T>(res)
}

async function handle<T>(res: Response): Promise<T> {
  const text = await res.text()
  let json: unknown = null
  if (text) {
    try {
      json = JSON.parse(text)
    } catch {
      json = null
    }
  }

  if (!res.ok) {
    const obj = (json ?? {}) as { code?: unknown; message?: unknown; title?: unknown; errors?: unknown }
    const code = typeof obj.code === 'string' ? obj.code : null
    const message = typeof obj.message === 'string' ? obj.message : typeof obj.title === 'string' ? obj.title : res.statusText
    const fields = obj.errors && typeof obj.errors === 'object' ? (obj.errors as Record<string, string[]>) : {}
    throw new ApiError(res.status, code, message, fields)
  }
  return json as T
}

/** Texto para mostrar ao utilizador a partir de qualquer erro. */
export function errorMessage(e: unknown): string {
  if (e instanceof ApiError) return e.message
  return 'Não foi possível contactar o servidor. Tenta de novo.'
}
