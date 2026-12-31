import { describe, expect, it } from 'vitest'
import { createTypeAhead, typesLetter } from './typeAhead'

const titles = ['Bread', 'Apples', 'Butter', 'Élan', 'Burgers']

function typing() {
  let time = 1000
  const next = createTypeAhead(() => time)
  return { next, wait: (ms: number) => (time += ms) }
}

describe('typing the start of a title', () => {
  it('goes round the rows that start with a letter, one for each press', () => {
    const { next } = typing()
    expect(next('b', titles, 0)).toBe(2)
    expect(next('b', titles, 2)).toBe(4)
    expect(next('b', titles, 4)).toBe(0)
  })

  it('takes letters typed quickly as one word, and stays where that is right already', () => {
    const { next, wait } = typing()
    expect(next('b', titles, 0)).toBe(2)
    wait(200)
    expect(next('u', titles, 2)).toBe(2)
    wait(200)
    expect(next('r', titles, 2)).toBe(4)
  })

  it('starts again after a pause', () => {
    const { next, wait } = typing()
    next('b', titles, 0)
    wait(1000)
    expect(next('a', titles, 2)).toBe(1)
  })

  it('does not mind case and accents, and says when there is none', () => {
    const { next, wait } = typing()
    expect(next('E', titles, 0)).toBe(3)
    wait(1000)
    expect(next('x', titles, 0)).toBe(-1)
    expect(next('x', [], 0)).toBe(-1)
  })

  it('counts only keys that type something, without a modifier', () => {
    const key = (name: string, extra: KeyboardEventInit = {}) =>
      typesLetter(new KeyboardEvent('keydown', { key: name, ...extra }))
    expect(key('b')).toBe(true)
    expect(key('B', { shiftKey: true })).toBe(true)
    expect(key(' ')).toBe(false)
    expect(key('Enter')).toBe(false)
    expect(key('b', { ctrlKey: true })).toBe(false)
    expect(key('b', { altKey: true })).toBe(false)
    expect(key('b', { metaKey: true })).toBe(false)
  })
})
