import { useSyncExternalStore } from 'react'
import { getThemePref, prefersDark, subscribeSystemTheme, subscribeThemePref, type ThemePref } from './theme'

/** `pref` é o que o utilizador escolheu; `resolved` é o tema que está mesmo a ser mostrado. */
export function useTheme(): { pref: ThemePref; resolved: 'light' | 'dark' } {
  const pref = useSyncExternalStore(subscribeThemePref, getThemePref)
  const systemDark = useSyncExternalStore(subscribeSystemTheme, prefersDark)
  return { pref, resolved: pref === 'system' ? (systemDark ? 'dark' : 'light') : pref }
}
