import { describe, expect, it } from 'vitest'
import { dateValue, endOfDay, linkHere } from './links'

describe('dateValue', () => {
  it('writes a day as a date picker holds it, in the browser’s time zone', () => {
    expect(dateValue(new Date(2026, 0, 5, 23, 30))).toBe('2026-01-05')
    expect(dateValue(new Date(2026, 11, 31))).toBe('2026-12-31')
  })
})

describe('endOfDay', () => {
  it('is the last moment of the chosen day in the browser’s time zone', () => {
    expect(endOfDay('2026-12-31')).toBe(new Date(2026, 11, 31, 23, 59, 59, 999).toISOString())
  })

  it('is nothing for an empty or malformed day', () => {
    expect(endOfDay('')).toBeNull()
    expect(endOfDay('31-12-2026')).toBeNull()
    expect(endOfDay('2026-12-31T10:00')).toBeNull()
  })
})

describe('linkHere', () => {
  it('puts the link on this origin and keeps the token in its fragment', () => {
    expect(linkHere('http://inkpact:8080/s#abc-DEF_123', 'https://notes.example.org')).toBe(
      'https://notes.example.org/s#abc-DEF_123',
    )
  })

  it('leaves an address it cannot read as it is', () => {
    expect(linkHere('not an address', 'https://notes.example.org')).toBe('not an address')
  })
})
