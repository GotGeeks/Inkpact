import { describe, expect, it } from 'vitest'
import { initials, nameOf, peerOf, PresenceColours } from './people'

describe('peerOf', () => {
  it('reads who the server says someone is', () => {
    expect(peerOf({ who: { key: 'm', kind: 'person', name: 'Maria' }, cursor: null })).toEqual({
      key: 'm',
      kind: 'person',
      name: 'Maria',
    })
    expect(peerOf({ who: { key: 'x', kind: 'guest' } })).toEqual({
      key: 'x',
      kind: 'guest',
      name: null,
    })
  })

  it.each([
    [undefined],
    [null],
    [{}],
    ['text'],
    [{ who: null }],
    [{ who: { kind: 'person', name: 'No key' } }],
    [{ who: { key: 'm', kind: 'robot' } }],
    [{ user: { name: 'Claimed by a client' } }],
  ])('is nobody for %j', (state) => {
    expect(peerOf(state)).toBeNull()
  })

  it('takes a name that is empty or no text as no name', () => {
    expect(peerOf({ who: { key: 'm', kind: 'person', name: '  ' } })?.name).toBeNull()
    expect(peerOf({ who: { key: 'm', kind: 'person', name: 5 } })?.name).toBeNull()
  })
})

describe('PresenceColours', () => {
  it('gives the first four people different colours, whoever they are', () => {
    for (let run = 0; run < 50; run++) {
      const colours = new PresenceColours()
      const given = [0, 1, 2, 3].map((i) => colours.of(`person-${run}-${i}`))
      expect(new Set(given).size).toBe(4)
    }
  })

  it('shares a colour from the fifth person on, and does not change anyone’s', () => {
    const colours = new PresenceColours()
    const first = ['a', 'b', 'c', 'd'].map((key) => colours.of(key))
    expect([1, 2, 3, 4]).toContain(colours.of('e'))
    expect(['a', 'b', 'c', 'd'].map((key) => colours.of(key))).toEqual(first)
  })

  it('gives a person the same colour on every page where it is free, and frees it when they leave', () => {
    const one = new PresenceColours()
    const colour = one.of('maria')
    expect(new PresenceColours().of('maria')).toBe(colour)

    for (const key of ['b', 'c', 'd']) one.of(key)
    one.keepOnly(new Set(['b', 'c', 'd']))
    expect(one.of('new')).toBe(colour)
  })
})

describe('initials', () => {
  it.each([
    ['Maria', 'M'],
    ['Maria de Vries', 'MV'],
    ['  anna   bakker ', 'AB'],
    ['émile zola', 'ÉZ'],
    ['🦊 Fox', '🦊F'],
  ])('of %s are %s', (name, expected) => {
    expect(initials(name, 'en')).toBe(expected)
  })
})

describe('nameOf', () => {
  const t = (key: string) => key

  it('is the name, "Guest" to a member, and "Someone" to a guest', () => {
    expect(nameOf({ key: 'm', kind: 'person', name: 'Maria' }, false, t)).toBe('Maria')
    expect(nameOf({ key: 'x', kind: 'guest', name: null }, false, t)).toBe('presence.guest')
    expect(nameOf({ key: 'x', kind: 'guest', name: null }, true, t)).toBe('presence.someone')
    expect(nameOf({ key: 'm', kind: 'person', name: null }, true, t)).toBe('presence.someone')
  })
})
