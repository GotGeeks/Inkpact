import { describe, expect, it } from 'vitest'
import {
  ancestorIds,
  branchesTo,
  descendantIds,
  dropPosition,
  filteredLines,
  guidesOf,
  insertIndex,
  isNoMove,
  keyboardMove,
  lineId,
  mayEdit,
  moveTargets,
  pageRole,
  parentLine,
  treeLines,
  visibleRows,
  zoneAt,
} from './treeModel'
import { outline } from '../testing/treeFixtures'
import type { PageNode } from './types'

const sample = outline(['A/', '  A1/', '    A1a', '  A2', 'B', 'C/', '  C1'])

describe('visibleRows', () => {
  it('shows only the top level when nothing is expanded', () => {
    expect(visibleRows(sample, new Set()).map((r) => r.page.id)).toEqual(['A', 'B', 'C'])
  })

  it('shows the children of what is expanded, parents first, at the right depth', () => {
    const rows = visibleRows(sample, new Set(['A', 'A1']))

    expect(rows.map((r) => [r.page.id, r.level])).toEqual([
      ['A', 1],
      ['A1', 2],
      ['A1a', 3],
      ['A2', 2],
      ['B', 1],
      ['C', 1],
    ])
  })

  it('does not show a branch whose parent is collapsed, even if it was expanded itself', () => {
    expect(visibleRows(sample, new Set(['A1'])).map((r) => r.page.id)).toEqual(['A', 'B', 'C'])
  })

  it('says whether a row has children and whether it is open', () => {
    const rows = visibleRows(sample, new Set(['A']))

    expect(rows.find((r) => r.page.id === 'A')).toMatchObject({ hasChildren: true, expanded: true })
    expect(rows.find((r) => r.page.id === 'A1')).toMatchObject({
      hasChildren: true,
      expanded: false,
    })
    expect(rows.find((r) => r.page.id === 'A2')).toMatchObject({
      hasChildren: false,
      expanded: false,
    })
  })

  it('does not call a page without children expanded, whatever the set says', () => {
    expect(visibleRows(sample, new Set(['B'])).find((r) => r.page.id === 'B')!.expanded).toBe(false)
  })

  it('counts siblings for the screen reader', () => {
    const rows = visibleRows(sample, new Set(['A']))

    expect(rows.filter((r) => r.level === 1).map((r) => [r.position, r.setSize])).toEqual([
      [1, 3],
      [2, 3],
      [3, 3],
    ])
    expect(rows.filter((r) => r.level === 2).map((r) => [r.position, r.setSize])).toEqual([
      [1, 2],
      [2, 2],
    ])
  })

  it('shows nothing for no pages', () => {
    expect(visibleRows([], new Set())).toEqual([])
  })
})

describe('guidesOf', () => {
  const guides = (pages: PageNode[], ...open: string[]) => {
    const lines = treeLines(pages, new Set(open))
    return Object.fromEntries(guidesOf(lines).map((each, i) => [lineId(lines[i]!), each]))
  }

  it('says for each level whether more of it comes below, and nothing for the top level', () => {
    expect(guides(sample, 'A', 'A1', 'C')).toEqual({
      A: [],
      A1: [true],
      // The line of A goes past it to A2; that of A1 ends here.
      A1a: [true, false],
      A2: [false],
      B: [],
      C: [],
      C1: [false],
    })
  })

  it('goes on to Completed, and has the done to-dos hang from that', () => {
    const pages = outline(['A/', '  A1', '  A2', '  A3']).map((page) =>
      page.id === 'A2' || page.id === 'A3'
        ? { ...page, isTodo: true, completedAt: '2027-01-01T10:00:00Z' }
        : page,
    )
    expect(guides(pages, 'A', 'completed:A')).toEqual({
      A: [],
      A1: [true],
      'completed:A': [false],
      A2: [false, true],
      A3: [false, false],
    })
  })
})

describe('descendantIds and ancestorIds', () => {
  it('finds everything below a page, at any depth', () => {
    expect([...descendantIds(sample, 'A')].sort()).toEqual(['A1', 'A1a', 'A2'])
    expect([...descendantIds(sample, 'A1a')]).toEqual([])
  })

  it('finds the pages above, nearest first', () => {
    expect(ancestorIds(sample, 'A1a')).toEqual(['A1', 'A'])
    expect(ancestorIds(sample, 'A')).toEqual([])
    expect(ancestorIds(sample, 'unknown')).toEqual([])
  })

  it('does not loop on a broken tree', () => {
    const broken: PageNode[] = [
      { id: 'x', parentId: 'y', title: 'x', sortKey: 'a', version: 1, updatedAt: '' },
      { id: 'y', parentId: 'x', title: 'y', sortKey: 'a', version: 1, updatedAt: '' },
    ]

    expect(ancestorIds(broken, 'x').length).toBeLessThanOrEqual(2)
  })
})

describe('insertIndex', () => {
  const siblings = ['a', 'b', 'c']

  it.each([
    [{}, 3],
    [{ afterId: 'a' }, 1],
    [{ afterId: 'c' }, 3],
    [{ beforeId: 'a' }, 0],
    [{ beforeId: 'c' }, 2],
    [{ afterId: 'a', beforeId: 'b' }, 1],
    [{ afterId: 'b', beforeId: 'c' }, 2],
  ])('puts %j at %i', (position, expected) => {
    expect(insertIndex(siblings, position)).toBe(expected)
  })

  it.each([
    [{ afterId: 'zzz' }],
    [{ beforeId: 'zzz' }],
    [{ afterId: 'a', beforeId: 'c' }], // not next to each other
    [{ afterId: 'b', beforeId: 'a' }], // the wrong way round
  ])('refuses %j', (position) => {
    expect(insertIndex(siblings, position)).toBe(-1)
  })
})

describe('isNoMove', () => {
  it('is true for where a page already is', () => {
    expect(isNoMove(sample, 'B', { parentId: null, afterId: 'A' })).toBe(true)
    expect(isNoMove(sample, 'B', { parentId: null, beforeId: 'C' })).toBe(true)
    expect(isNoMove(sample, 'C', { parentId: null })).toBe(true) // last at the top level
    expect(isNoMove(sample, 'A2', { parentId: 'A' })).toBe(true) // last child of A
  })

  it('is false for any other place', () => {
    expect(isNoMove(sample, 'B', { parentId: null, afterId: 'C' })).toBe(false)
    expect(isNoMove(sample, 'A', { parentId: null })).toBe(false)
    expect(isNoMove(sample, 'B', { parentId: 'A' })).toBe(false) // another parent
    expect(isNoMove(sample, 'unknown', { parentId: null })).toBe(false)
  })
})

describe('zoneAt', () => {
  it.each([
    [0, 'before'],
    [4, 'before'],
    [12, 'inside'],
    [20, 'inside'],
    [31, 'after'],
    [40, 'after'],
  ])('at %d px of a folder’s row of 40 px is %s', (offset, zone) => {
    expect(zoneAt(offset, 40, true)).toBe(zone)
  })

  it('is before or after a page, never inside it', () => {
    expect([0, 12, 19, 20, 28, 40].map((offset) => zoneAt(offset, 40, false))).toEqual([
      'before',
      'before',
      'before',
      'after',
      'after',
      'after',
    ])
  })

  it('is the middle of a folder’s row with no height', () => {
    expect(zoneAt(0, 0, true)).toBe('inside')
  })
})

describe('dropPosition', () => {
  it('names the row below as the neighbour for the top part, and the row above for the bottom part', () => {
    expect(dropPosition(sample, 'C', 'B', 'before')).toEqual({ parentId: null, beforeId: 'B' })
    expect(dropPosition(sample, 'C', 'A', 'after')).toEqual({ parentId: null, afterId: 'A' })
  })

  it('puts it last in a folder for the middle part, and in nothing else', () => {
    expect(dropPosition(sample, 'B', 'C', 'inside')).toEqual({ parentId: 'C' })
    expect(dropPosition(sample, 'C', 'B', 'inside')).toBeNull()
    expect(dropPosition(sample, 'C1', 'A2', 'inside')).toBeNull()
  })

  it('works at a deeper level', () => {
    expect(dropPosition(sample, 'B', 'A1', 'after')).toEqual({ parentId: 'A', afterId: 'A1' })
    expect(dropPosition(sample, 'A2', 'A1a', 'before')).toEqual({ parentId: 'A1', beforeId: 'A1a' })
  })

  it.each(['before', 'inside', 'after'] as const)('refuses a drop on itself (%s)', (zone) => {
    expect(dropPosition(sample, 'A', 'A', zone)).toBeNull()
  })

  it.each(['before', 'inside', 'after'] as const)(
    'refuses a drop on something below it (%s)',
    (zone) => {
      expect(dropPosition(sample, 'A', 'A1', zone)).toBeNull()
      expect(dropPosition(sample, 'A', 'A1a', zone)).toBeNull()
    },
  )

  it('refuses a drop that changes nothing', () => {
    expect(dropPosition(sample, 'B', 'A', 'after')).toBeNull()
    expect(dropPosition(sample, 'B', 'C', 'before')).toBeNull()
    expect(dropPosition(sample, 'A2', 'A', 'inside')).toBeNull()
  })

  it('refuses a drop on a page that does not exist', () => {
    expect(dropPosition(sample, 'A', 'ghost', 'inside')).toBeNull()
  })

  it('allows a drop next to a descendant of another branch, and next to the parent of the dragged page', () => {
    expect(dropPosition(sample, 'A1a', 'A', 'after')).toEqual({ parentId: null, afterId: 'A' })
    expect(dropPosition(sample, 'A1a', 'A2', 'before')).toEqual({ parentId: 'A', beforeId: 'A2' })
  })
})

describe('keyboardMove', () => {
  it('moves up before the previous sibling, and not past the first', () => {
    expect(keyboardMove(sample, 'C', 'up')).toEqual({ parentId: null, beforeId: 'B' })
    expect(keyboardMove(sample, 'A2', 'up')).toEqual({ parentId: 'A', beforeId: 'A1' })
    expect(keyboardMove(sample, 'A', 'up')).toBeNull()
    expect(keyboardMove(sample, 'A1', 'up')).toBeNull()
  })

  it('moves down after the next sibling, and not past the last', () => {
    expect(keyboardMove(sample, 'A', 'down')).toEqual({ parentId: null, afterId: 'B' })
    expect(keyboardMove(sample, 'A1', 'down')).toEqual({ parentId: 'A', afterId: 'A2' })
    expect(keyboardMove(sample, 'C', 'down')).toBeNull()
    expect(keyboardMove(sample, 'A2', 'down')).toBeNull()
  })

  it('indents into the folder just above as the last one in it, and not into a page or without one', () => {
    expect(keyboardMove(sample, 'B', 'indent')).toEqual({ parentId: 'A' })
    expect(keyboardMove(sample, 'A2', 'indent')).toEqual({ parentId: 'A1' })
    expect(keyboardMove(sample, 'C', 'indent')).toBeNull()
    expect(keyboardMove(sample, 'A', 'indent')).toBeNull()
    expect(keyboardMove(sample, 'A1', 'indent')).toBeNull()
  })

  it('outdents to just after its parent, and not out of the top level', () => {
    expect(keyboardMove(sample, 'A1', 'outdent')).toEqual({ parentId: null, afterId: 'A' })
    expect(keyboardMove(sample, 'A1a', 'outdent')).toEqual({ parentId: 'A', afterId: 'A1' })
    expect(keyboardMove(sample, 'A', 'outdent')).toBeNull()
  })

  it('does nothing for a page that does not exist', () => {
    for (const direction of ['up', 'down', 'indent', 'outdent'] as const) {
      expect(keyboardMove(sample, 'ghost', direction)).toBeNull()
    }
  })

  it('never offers a move that the drop rules would call no move', () => {
    for (const page of sample) {
      for (const direction of ['up', 'down', 'indent', 'outdent'] as const) {
        const position = keyboardMove(sample, page.id, direction)
        if (position)
          expect(isNoMove(sample, page.id, position), `${page.id} ${direction}`).toBe(false)
      }
    }
  })

  it('never offers a position the server would refuse', () => {
    for (const page of sample) {
      for (const direction of ['up', 'down', 'indent', 'outdent'] as const) {
        const position = keyboardMove(sample, page.id, direction)
        if (!position) continue
        const siblings = sample
          .filter((p) => p.parentId === position.parentId && p.id !== page.id)
          .map((p) => p.id)
        expect(insertIndex(siblings, position), `${page.id} ${direction}`).toBeGreaterThanOrEqual(0)
        expect(descendantIds(sample, page.id).has(position.parentId ?? '')).toBe(false)
        expect(position.parentId).not.toBe(page.id)
      }
    }
  })
})

describe('moveTargets', () => {
  it('lists every folder, expanded and indented, and no page', () => {
    expect(moveTargets(sample, 'B').map((r) => [r.page.id, r.level])).toEqual([
      ['A', 1],
      ['A1', 2],
      ['C', 1],
    ])
  })

  it('leaves out the folder that moves and those in it', () => {
    expect(moveTargets(sample, 'A1').map((r) => r.page.id)).toEqual(['A', 'C'])
    expect(moveTargets(sample, 'A').map((r) => r.page.id)).toEqual(['C'])
  })
})

describe('pageRole (run 2.3)', () => {
  const pages = outline(['Home', '  Kitchen', '    Pantry', '  Garden', 'Other'])

  it('is the workspace role when there are no shares', () => {
    expect(pageRole(pages, [], 'viewer', 'Pantry')).toBe('viewer')
    expect(pageRole(pages, [], 'owner', 'Pantry')).toBe('owner')
    expect(pageRole(pages, [], null, 'Pantry')).toBeNull()
  })

  it('is raised by a share on the page or on a page above it, and only below it', () => {
    const shares = [{ pageId: 'Kitchen', role: 'editor' as const }]

    expect(pageRole(pages, shares, 'viewer', 'Kitchen')).toBe('editor')
    expect(pageRole(pages, shares, 'viewer', 'Pantry')).toBe('editor')
    expect(pageRole(pages, shares, 'viewer', 'Home')).toBe('viewer')
    expect(pageRole(pages, shares, 'viewer', 'Garden')).toBe('viewer')
    expect(pageRole(pages, shares, null, 'Other')).toBeNull()
  })

  it('never lowers a role: a viewer share gives nothing to an editor, nor an owner anything', () => {
    const shares = [{ pageId: 'Kitchen', role: 'viewer' as const }]

    expect(pageRole(pages, shares, 'editor', 'Pantry')).toBe('editor')
    expect(pageRole(pages, shares, 'owner', 'Pantry')).toBe('owner')
    expect(pageRole(pages, shares, null, 'Pantry')).toBe('viewer')
  })

  it('takes the highest of several shares on the way up', () => {
    const shares = [
      { pageId: 'Home', role: 'viewer' as const },
      { pageId: 'Kitchen', role: 'editor' as const },
    ]

    expect(pageRole(pages, shares, null, 'Pantry')).toBe('editor')
    expect(pageRole(pages, shares, null, 'Garden')).toBe('viewer')
  })

  it('has no role on a page that is not in the tree, and stops at a loop', () => {
    expect(pageRole(pages, [{ pageId: 'Kitchen', role: 'editor' }], null, 'Unknown')).toBeNull()
    const loop = [
      { ...outline(['A'])[0]!, parentId: 'B' },
      { ...outline(['B'])[0]!, parentId: 'A' },
    ]
    expect(pageRole(loop, [{ pageId: 'Z', role: 'editor' }], null, 'A')).toBeNull()
  })
})

describe('mayEdit', () => {
  it('is for an editor or an owner, and not for a viewer or no role', () => {
    expect([mayEdit('owner'), mayEdit('editor')]).toEqual([true, true])
    expect([mayEdit('viewer'), mayEdit(null), mayEdit(undefined)]).toEqual([false, false, false])
  })
})

describe('the done to-dos (run 2.10c)', () => {
  const done = (ids: string[], all: PageNode[]) =>
    all.map((page) =>
      ids.includes(page.id)
        ? { ...page, isTodo: true, completedAt: '2026-12-01T10:00:00Z' }
        : { ...page, isTodo: true },
    )
  const list = done(['1', '3', '3a'], outline(['L/', '  1', '  2', '  3', '    3a', '  4', 'M']))
  const shown = (...open: string[]) => treeLines(list, new Set(open)).map(lineId)

  it('stand in one line below the rest of their place, which opens as a branch', () => {
    expect(shown('L')).toEqual(['L', '2', '4', 'completed:L', 'M'])
    expect(shown('L', 'completed:L')).toEqual(['L', '2', '4', 'completed:L', '1', '3', 'M'])
    expect(shown('L', 'completed:L', '3', 'completed:3')).toEqual([
      'L',
      '2',
      '4',
      'completed:L',
      '1',
      '3',
      'completed:3',
      '3a',
      'M',
    ])
  })

  it('are the same lines as before when nothing is done', () => {
    const open = new Set(['A', 'A1'])
    expect(treeLines(sample, open)).toEqual(visibleRows(sample, open))
  })

  it('are inside the line, one level down', () => {
    const lines = treeLines(list, new Set(['L', 'completed:L']))
    const parentOf = (id: string) => {
      const parent = parentLine(
        lines,
        lines.findIndex((line) => lineId(line) === id),
      )
      return parent && lineId(parent)
    }
    expect(['L', '2', 'completed:L', '1'].map(parentOf)).toEqual([null, 'L', 'L', 'completed:L'])
  })

  it('are brought on the screen with every branch around them', () => {
    expect(branchesTo(list, '3a').sort()).toEqual(['3', 'L', 'completed:3', 'completed:L'])
    expect(branchesTo(list, '2')).toEqual(['L'])
  })

  it('are passed over when one that is not done moves with the keyboard', () => {
    expect(keyboardMove(list, '4', 'up')).toEqual({ parentId: 'L', beforeId: '2' })
    expect(keyboardMove(list, '2', 'up')).toBeNull()
    expect(keyboardMove(list, '3', 'up')).toEqual({ parentId: 'L', beforeId: '1' })
  })

  it('do not take one that is not done beside them in the same place, where nothing would move', () => {
    expect(dropPosition(list, '2', '3', 'before')).toBeNull()
    expect(dropPosition(list, 'M', '3', 'before')).toEqual({ parentId: 'L', beforeId: '3' })
  })
})

describe('folders', () => {
  const list = outline(['F/', '  a', 'E/', 'P'])

  it('open when they are empty too, and say so', () => {
    const lines = treeLines(list, new Set(['F', 'E', 'P']))
    expect(
      lines.map(
        (line) => 'page' in line && [line.page.id, line.hasChildren, line.expanded, line.empty],
      ),
    ).toEqual([
      ['F', true, true, undefined],
      ['a', false, false, undefined],
      ['E', true, true, true],
      ['P', false, false, undefined],
    ])
  })
})

describe('the filter', () => {
  const list = outline([
    'Home/',
    '  Shopping/',
    '    Mílk',
    '    Bread',
    '  Garden',
    'Milk run',
  ]).map((page) =>
    page.id === 'Mílk' ? { ...page, isTodo: true, completedAt: '2026-12-01T10:00:00Z' } : page,
  )
  const ids = (query: string) =>
    filteredLines(list, query).lines.map((line) => [line.page.id, line.level])

  it('keeps what has the text in its title, below what it is in, whatever the case and the accents', () => {
    expect(ids(' milk ')).toEqual([
      ['Home', 1],
      ['Shopping', 2],
      ['Mílk', 3],
      ['Milk run', 1],
    ])
    expect(filteredLines(list, 'milk').found.size).toBe(2)
  })

  it('looks for each word by itself, in any order', () => {
    expect(ids('run  mil')).toEqual([['Milk run', 1]])
    expect(filteredLines(list, 'milk bread').found.size).toBe(0)
  })

  it('gives each line its place among those that are left', () => {
    const [home, shopping, milk] = filteredLines(list, 'milk').lines
    expect(home).toMatchObject({ position: 1, setSize: 2, expanded: true, hasChildren: true })
    expect(shopping).toMatchObject({ position: 1, setSize: 1, expanded: true })
    expect(milk).toMatchObject({ expanded: false, hasChildren: false })
  })

  it('does not add what is in a page that is found itself', () => {
    expect(ids('shopping')).toEqual([
      ['Home', 1],
      ['Shopping', 2],
    ])
    expect(filteredLines(list, 'nothing')).toEqual({ lines: [], found: new Set() })
  })
})
