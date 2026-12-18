import { describe, expect, it } from 'vitest'
import { isGuestId, linkBase, linkSyncUrl, tokenOf } from './guest'

const LINK = '5b7e2c1a-0000-4000-8000-0000000000aa'

describe('the guest’s addresses', () => {
  it('puts only an id into an address', () => {
    expect(isGuestId(LINK)).toBe(true)
    expect(isGuestId(LINK.toUpperCase())).toBe(true)
    for (const bad of ['', 'abc', `${LINK}/..`, `../${LINK}`, `${LINK}?x`, 42, null]) {
      expect(isGuestId(bad), String(bad)).toBe(false)
    }
    expect(linkBase(LINK.toUpperCase())).toBe(`/api/links/${LINK}`)
    expect(() => linkBase('../auth/logout')).toThrow()
  })

  it('opens the link’s socket on this host, secure under HTTPS', () => {
    expect(linkSyncUrl({ protocol: 'https:', host: 'notes.example.org' }, LINK)).toBe(
      `wss://notes.example.org/api/links/${LINK}/sync`,
    )
    expect(linkSyncUrl({ protocol: 'http:', host: 'localhost:5173' }, LINK)).toBe(
      `ws://localhost:5173/api/links/${LINK}/sync`,
    )
  })

  it('reads a token from the fragment, and nothing that is not one', () => {
    const token = 'abcdefghijklmnopqrstuvwxyzABCDEFGHIJ0123-_6'
    expect(tokenOf(`#${token}`)).toBe(token)
    expect(tokenOf(token)).toBe(token)
    expect(tokenOf('')).toBeNull()
    expect(tokenOf('#short')).toBeNull()
    expect(tokenOf(`#${token}x`)).toBeNull()
    expect(tokenOf(`#${token.slice(1)}=`)).toBeNull()
  })
})
