import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, test, vi } from 'vitest'
import { setCsrfToken } from './lib/api'
import { mockApi, noContent, ok, problem, renderApp, sessionOf, statusOf } from './test-utils'

afterEach(() => {
  vi.unstubAllGlobals()
  setCsrfToken(null)
})

const B = '/api/v1/staff'
const anon = () => problem(401, 'unauthorized', 'Não autenticado.')

async function fillLogin(user: ReturnType<typeof userEvent.setup>) {
  await user.type(await screen.findByLabelText('Email'), 'ana@gamehall.pt')
  await user.type(screen.getByLabelText('Palavra-passe'), 'uma-palavra-passe-longa')
  await user.click(screen.getByRole('button', { name: 'Entrar' }))
}

test('sem sessão, qualquer página leva ao início de sessão', async () => {
  mockApi({ [`GET ${B}/session`]: anon })
  renderApp('/')
  expect(await screen.findByRole('heading', { name: 'Entrar' })).toBeInTheDocument()
})

test('login com passo MFA: TOTP leva ao painel e o token CSRF vai nos pedidos de escrita', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: anon,
    [`POST ${B}/login`]: () => ok(sessionOf('pending_mfa')),
    [`GET ${B}/mfa/status`]: () => ok(statusOf()),
    [`POST ${B}/mfa/verify`]: () => ok(sessionOf('active')),
  })
  const user = userEvent.setup()
  renderApp('/')
  await fillLogin(user)

  expect(await screen.findByRole('heading', { name: 'Verificação em dois passos' })).toBeInTheDocument()
  await user.type(await screen.findByLabelText('Código'), '123456')
  await user.click(screen.getByRole('button', { name: 'Verificar' }))

  expect(await screen.findByText('Olá, Ana')).toBeInTheDocument()
  const verify = api.of(`POST ${B}/mfa/verify`)[0]
  expect(verify.body).toEqual({ method: 'totp', code: '123456' })
  expect(verify.headers['X-CSRF-Token']).toBe('csrf-pending_mfa')
})

test('palavra-passe errada mostra a mensagem da API e fica no login', async () => {
  mockApi({
    [`GET ${B}/session`]: anon,
    [`POST ${B}/login`]: () => problem(401, 'invalid_credentials', 'Email ou palavra-passe incorretos.'),
  })
  const user = userEvent.setup()
  renderApp('/entrar')
  await fillLogin(user)
  expect(await screen.findByRole('alert')).toHaveTextContent('Email ou palavra-passe incorretos.')
  expect(screen.getByRole('heading', { name: 'Entrar' })).toBeInTheDocument()
})

test('só aparecem os métodos que a API permite; código de recuperação vai com method=recovery', async () => {
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('pending_mfa')),
    [`GET ${B}/mfa/status`]: () => ok(statusOf({ allowedMethods: ['totp', 'recovery'] })),
    [`POST ${B}/mfa/verify`]: () => ok(sessionOf('active')),
  })
  const user = userEvent.setup()
  renderApp('/verificar')
  expect(await screen.findByRole('tab', { name: 'Aplicação de autenticação' })).toBeInTheDocument()
  expect(screen.queryByRole('tab', { name: 'Código por email' })).not.toBeInTheDocument()
  await user.click(screen.getByRole('tab', { name: 'Código de recuperação' }))
  await user.type(screen.getByLabelText('Código de recuperação'), 'ABCD-EFGH')
  await user.click(screen.getByRole('button', { name: 'Verificar' }))
  await screen.findByText('Olá, Ana')
  expect(api.of(`POST ${B}/mfa/verify`)[0].body).toEqual({ method: 'recovery', code: 'ABCD-EFGH' })
})

test('demasiadas falhas: a sessão acabou e o utilizador volta ao login com a explicação', async () => {
  mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('pending_mfa')),
    [`GET ${B}/mfa/status`]: () => ok(statusOf()),
    [`POST ${B}/mfa/verify`]: () => problem(401, 'mfa_session_ended', 'Demasiadas tentativas falhadas.'),
  })
  const user = userEvent.setup()
  renderApp('/verificar')
  await user.type(await screen.findByLabelText('Código'), '000000')
  await user.click(screen.getByRole('button', { name: 'Verificar' }))
  expect(await screen.findByRole('heading', { name: 'Entrar' })).toBeInTheDocument()
  expect(screen.getByText('Demasiadas tentativas falhadas.')).toBeInTheDocument()
})

test('primeiro acesso: configurar TOTP, ver os códigos de recuperação e só continuar depois de os guardar', async () => {
  let active = false
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf(active ? 'active' : 'pending_mfa')),
    [`GET ${B}/mfa/status`]: () => ok(statusOf({ enrollmentRequired: !active, totpEnrolled: active, state: active ? 'active' : 'pending_mfa' })),
    [`POST ${B}/mfa/totp/enroll`]: () => ok({ secret: 'JBSWY3DPEHPK3PXP', otpAuthUri: 'otpauth://totp/GameHall:ana?secret=JBSWY3DPEHPK3PXP' }),
    [`POST ${B}/mfa/totp/confirm`]: () => {
      active = true
      return ok({ state: 'active', recoveryCodes: ['AAAA-1111', 'BBBB-2222'], setupComplete: true })
    },
  })
  const user = userEvent.setup()
  renderApp('/configurar-mfa')

  await user.click(await screen.findByRole('button', { name: 'Configurar' }))
  expect(await screen.findByText('JBSWY3DPEHPK3PXP')).toBeInTheDocument()
  await user.type(screen.getByLabelText('Código de 6 dígitos'), '654321')
  await user.click(screen.getByRole('button', { name: 'Confirmar' }))

  expect(await screen.findByText('AAAA-1111')).toBeInTheDocument()
  expect(api.of(`POST ${B}/mfa/totp/confirm`)[0].body).toEqual({ code: '654321' })
  const cont = screen.getByRole('button', { name: 'Continuar' })
  expect(cont).toBeDisabled()
  await user.click(screen.getByLabelText('Guardei os códigos'))
  expect(cont).toBeEnabled()
  await user.click(cont)
  expect(await screen.findByRole('button', { name: 'Continuar para o painel' })).toBeInTheDocument()
})

test('ação sensível: se a API pede nova prova, mostra a caixa, confirma e repete a ação', async () => {
  let reauthed = false
  const api = mockApi({
    [`GET ${B}/session`]: () => ok(sessionOf('active')),
    [`GET ${B}/mfa/status`]: () => ok(statusOf({ state: 'active', allowedMethods: ['totp', 'recovery'] })),
    [`POST ${B}/mfa/recovery-codes/regenerate`]: () =>
      reauthed ? ok({ recoveryCodes: ['NEW1-0001'] }) : problem(403, 'reauth_required', 'Confirma outra vez a tua identidade.'),
    [`POST ${B}/mfa/reauth`]: () => {
      reauthed = true
      return ok({ validUntil: '2030-01-01T00:05:00Z' })
    },
  })
  const user = userEvent.setup()
  renderApp('/seguranca')

  await user.click(await screen.findByRole('button', { name: 'Gerar novos códigos' }))
  const box = await screen.findByRole('form', { name: 'Confirmar identidade' })
  expect(box).toBeInTheDocument()
  await user.type(screen.getByLabelText('Código'), '111222')
  await user.click(screen.getByRole('button', { name: 'Confirmar' }))

  expect(await screen.findByText('NEW1-0001')).toBeInTheDocument()
  expect(api.of(`POST ${B}/mfa/reauth`)[0].body).toEqual({ method: 'totp', code: '111222' })
  expect(api.of(`POST ${B}/mfa/recovery-codes/regenerate`)).toHaveLength(2)
})

test('convite: mostra a quem se destina, valida a repetição e mostra os erros da API por campo', async () => {
  let attempts = 0
  const api = mockApi({
    [`POST ${B}/invitations/inspect`]: () => ok({ email: 'gestor@clube.pt', role: 'manager', clubName: 'Clube Azul' }),
    [`POST ${B}/invitations/accept`]: () => {
      attempts++
      return attempts === 1
        ? problem(400, 'validation_error', 'Alguns campos são inválidos.', { password: ['Esta palavra-passe apareceu em fugas de dados conhecidas. Escolhe outra.'] })
        : noContent()
    },
  })
  const user = userEvent.setup()
  renderApp('/convite?token=abc123')

  expect(await screen.findByText(/Gestor de clube · Clube Azul · gestor@clube.pt/)).toBeInTheDocument()
  expect(api.of(`POST ${B}/invitations/inspect`)[0].body).toEqual({ token: 'abc123' })

  await user.type(screen.getByLabelText('Nome'), 'Rui')
  await user.type(screen.getByLabelText(/^Palavra-passe/), 'password-muito-comprida')
  await user.type(screen.getByLabelText('Repete a palavra-passe'), 'outra-coisa-diferente')
  await user.click(screen.getByRole('button', { name: 'Criar conta' }))
  expect(await screen.findByText('As palavras-passe não coincidem.')).toBeInTheDocument()
  expect(api.of(`POST ${B}/invitations/accept`)).toHaveLength(0)

  await user.clear(screen.getByLabelText('Repete a palavra-passe'))
  await user.type(screen.getByLabelText('Repete a palavra-passe'), 'password-muito-comprida')
  await user.click(screen.getByRole('button', { name: 'Criar conta' }))
  expect(await screen.findByText(/apareceu em fugas de dados/)).toBeInTheDocument()

  await user.click(screen.getByRole('button', { name: 'Criar conta' }))
  await waitFor(() => expect(screen.getByRole('heading', { name: 'Conta criada' })).toBeInTheDocument())
  expect(api.of(`POST ${B}/invitations/accept`)[1].body).toEqual({ token: 'abc123', displayName: 'Rui', password: 'password-muito-comprida' })
})

test('convite sem código na ligação mostra erro e não chama a API', async () => {
  const api = mockApi({ [`GET ${B}/session`]: anon })
  renderApp('/convite')
  expect(await screen.findByRole('alert')).toHaveTextContent('Falta o código do convite')
  expect(api.of(`POST ${B}/invitations/inspect`)).toHaveLength(0)
})
