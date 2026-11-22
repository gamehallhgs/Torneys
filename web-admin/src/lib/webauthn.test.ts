import { expect, test } from 'vitest'
import { fromBase64Url, toBase64Url } from './webauthn'

test('base64url: ida e volta, sem +, / nem =', () => {
  const bytes = new Uint8Array([251, 255, 254, 0, 1, 2, 3, 250])
  const s = toBase64Url(bytes)
  expect(s).not.toMatch(/[+/=]/)
  expect(Array.from(fromBase64Url(s))).toEqual(Array.from(bytes))
})

test('base64url: aceita texto sem padding de vários tamanhos', () => {
  for (const n of [1, 2, 3, 4, 5, 31, 32, 33]) {
    const bytes = Uint8Array.from({ length: n }, (_, i) => (i * 37) % 256)
    expect(Array.from(fromBase64Url(toBase64Url(bytes)))).toEqual(Array.from(bytes))
  }
})
