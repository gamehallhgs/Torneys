// Preferência de tema do painel: «sistema» (segue o do aparelho), «claro» ou «escuro».
// Guardada no browser (localStorage, pode falhar em janelas privadas: nesse caso vale só nesta sessão).
export type ThemePref = 'system' | 'light' | 'dark'

const KEY = 'gh-theme'
const listeners = new Set<() => void>()

function read(): ThemePref {
  try {
    const v = localStorage.getItem(KEY)
    return v === 'light' || v === 'dark' ? v : 'system'
  } catch {
    return 'system'
  }
}

let pref: ThemePref = read()

export function applyTheme(): void {
  const el = document.documentElement
  if (pref === 'system') el.removeAttribute('data-theme')
  else el.setAttribute('data-theme', pref)
}

export function setThemePref(next: ThemePref): void {
  pref = next
  try {
    if (next === 'system') localStorage.removeItem(KEY)
    else localStorage.setItem(KEY, next)
  } catch {
    // sem armazenamento: a escolha vale só até recarregar
  }
  applyTheme()
  listeners.forEach((l) => l())
}

export const getThemePref = (): ThemePref => pref

export function subscribeThemePref(cb: () => void): () => void {
  listeners.add(cb)
  return () => listeners.delete(cb)
}

export const prefersDark = (): boolean => window.matchMedia?.('(prefers-color-scheme: dark)').matches ?? false

export function subscribeSystemTheme(cb: () => void): () => void {
  const mq = window.matchMedia?.('(prefers-color-scheme: dark)')
  mq?.addEventListener('change', cb)
  return () => mq?.removeEventListener('change', cb)
}
