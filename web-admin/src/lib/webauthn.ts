import { staff, type PasskeyFinish, type ReauthResult, type StaffSession } from './staff'

export function toBase64Url(data: ArrayBuffer | Uint8Array): string {
  const bytes = data instanceof Uint8Array ? data : new Uint8Array(data)
  let bin = ''
  for (const b of bytes) bin += String.fromCharCode(b)
  return btoa(bin).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')
}

export function fromBase64Url(s: string): Uint8Array<ArrayBuffer> {
  const b64 = s.replace(/-/g, '+').replace(/_/g, '/')
  const padded = b64 + '='.repeat((4 - (b64.length % 4)) % 4)
  return Uint8Array.from(atob(padded), (c) => c.charCodeAt(0))
}

export function passkeysSupported(): boolean {
  return typeof window !== 'undefined' && 'PublicKeyCredential' in window && !!navigator.credentials
}

interface CredDescriptorJson { id: string; type: string; transports?: string[] }

/** O utilizador cancelou ou o browser recusou (não é um erro do servidor). */
export class PasskeyCancelled extends Error {
  constructor() {
    super('A passkey foi cancelada ou o browser recusou o pedido.')
    this.name = 'PasskeyCancelled'
  }
}

const descriptors = (list: unknown) =>
  ((list as CredDescriptorJson[] | undefined) ?? []).map((c) => ({ ...c, id: fromBase64Url(c.id) }))

export async function registerPasskey(label: string): Promise<PasskeyFinish> {
  const o = (await staff.passkeyRegisterOptions()) as Record<string, unknown> & { challenge: string; user: { id: string } }
  const publicKey = {
    ...o,
    challenge: fromBase64Url(o.challenge),
    user: { ...o.user, id: fromBase64Url(o.user.id) },
    excludeCredentials: descriptors(o.excludeCredentials),
  } as unknown as PublicKeyCredentialCreationOptions

  let cred: PublicKeyCredential | null
  try {
    cred = (await navigator.credentials.create({ publicKey })) as PublicKeyCredential | null
  } catch {
    throw new PasskeyCancelled()
  }
  if (!cred) throw new PasskeyCancelled()

  const r = cred.response as AuthenticatorAttestationResponse
  const credential = {
    id: cred.id,
    rawId: toBase64Url(cred.rawId),
    type: cred.type,
    extensions: cred.getClientExtensionResults(),
    response: {
      attestationObject: toBase64Url(r.attestationObject),
      clientDataJSON: toBase64Url(r.clientDataJSON),
      transports: r.getTransports ? r.getTransports() : [],
    },
  }
  return staff.passkeyRegisterFinish(label, credential)
}

/** Prova a identidade com uma passkey. Devolve a sessão (se ativou) ou a janela de reautenticação. */
export async function assertPasskey(): Promise<StaffSession | ReauthResult> {
  const o = (await staff.passkeyOptions()) as Record<string, unknown> & { challenge: string }
  const publicKey = {
    ...o,
    challenge: fromBase64Url(o.challenge),
    allowCredentials: descriptors(o.allowCredentials),
  } as unknown as PublicKeyCredentialRequestOptions

  let cred: PublicKeyCredential | null
  try {
    cred = (await navigator.credentials.get({ publicKey })) as PublicKeyCredential | null
  } catch {
    throw new PasskeyCancelled()
  }
  if (!cred) throw new PasskeyCancelled()

  const r = cred.response as AuthenticatorAssertionResponse
  return staff.passkeyVerify({
    id: cred.id,
    rawId: toBase64Url(cred.rawId),
    type: cred.type,
    extensions: cred.getClientExtensionResults(),
    response: {
      authenticatorData: toBase64Url(r.authenticatorData),
      clientDataJSON: toBase64Url(r.clientDataJSON),
      signature: toBase64Url(r.signature),
      userHandle: r.userHandle ? toBase64Url(r.userHandle) : null,
    },
  })
}
