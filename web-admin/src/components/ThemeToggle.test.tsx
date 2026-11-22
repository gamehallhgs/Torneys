import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, test } from 'vitest'
import { setThemePref } from '@/lib/theme'
import { ThemeToggle } from './ThemeToggle'

afterEach(() => {
  setThemePref('system')
  localStorage.clear()
})

test('escolher Escuro e Claro muda o atributo do documento e guarda a escolha; Sistema volta ao automático', async () => {
  const user = userEvent.setup()
  render(<ThemeToggle />)
  const root = document.documentElement

  await user.click(screen.getByRole('button', { name: 'Escuro' }))
  expect(root.getAttribute('data-theme')).toBe('dark')
  expect(localStorage.getItem('gh-theme')).toBe('dark')
  expect(screen.getByRole('button', { name: 'Escuro' })).toHaveAttribute('aria-pressed', 'true')

  await user.click(screen.getByRole('button', { name: 'Claro' }))
  expect(root.getAttribute('data-theme')).toBe('light')

  await user.click(screen.getByRole('button', { name: 'Sistema' }))
  expect(root.hasAttribute('data-theme')).toBe(false)
  expect(localStorage.getItem('gh-theme')).toBeNull()
})
