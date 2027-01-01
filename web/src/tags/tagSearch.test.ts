import { describe, expect, it } from 'vitest'
import { cleanTagName, findTags, hasExactMatch } from './tagSearch'
import type { WorkspaceTag } from './types'

const tags: WorkspaceTag[] = [
  { id: 't1', name: 'Work', pageCount: 3 },
  { id: 't2', name: 'Home', pageCount: 1 },
  { id: 't3', name: 'Workout', pageCount: 2 },
  { id: 't4', name: 'café', pageCount: 1 },
]

describe('findTags', () => {
  it('finds names that contain what was typed, case and accents ignored', () => {
    expect(findTags(tags, 'wo').map((t) => t.name)).toEqual(['Work', 'Workout'])
    expect(findTags(tags, 'CAFE').map((t) => t.name)).toEqual(['café'])
  })

  it('puts names that start with the query before those that only contain it', () => {
    expect(findTags(tags, 'work').map((t) => t.name)).toEqual(['Work', 'Workout'])
  })

  it('gives all of them in their own order with nothing typed', () => {
    expect(findTags(tags, ' ')).toEqual(tags)
  })
})

describe('hasExactMatch', () => {
  it('matches by the server’s rule: case ignored, accents not', () => {
    expect(hasExactMatch(tags, 'work')).toBe(true)
    expect(hasExactMatch(tags, ' CAFÉ ')).toBe(true)
    // The server would make "cafe" next to "café", so the menu must offer to.
    expect(hasExactMatch(tags, 'cafe')).toBe(false)
    expect(hasExactMatch(tags, 'wo')).toBe(false)
    expect(hasExactMatch(tags, '')).toBe(false)
  })

  it('keeps inner spaces, as the import and the server do', () => {
    const imported: WorkspaceTag[] = [{ id: 't9', name: 'to  do', pageCount: 1 }]
    expect(hasExactMatch(imported, 'To  Do')).toBe(true)
    expect(hasExactMatch(imported, 'to do')).toBe(false)
  })
})

describe('cleanTagName', () => {
  it('trims, turns tabs and line breaks into spaces, and drops control characters', () => {
    expect(cleanTagName('  book\u0000\tclub \n')).toBe('book club')
    expect(cleanTagName('to  do')).toBe('to  do')
  })
})
