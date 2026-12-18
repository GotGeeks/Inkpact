import { describe, expect, it } from 'vitest'
import { outline } from '../testing/treeFixtures'
import type { PageNode } from '../tree/types'
import { notebookOf, notebooksWithTodos, todoSections } from './overview'

const at = (day: number, hour: number, minute = 0) =>
  new Date(2026, 11, day, hour, minute).toISOString()
const NOW = new Date(2026, 11, 18, 10, 0)

/** Work holds to-dos at every distance from now; Home one; Loose is a to-do at the top level. */
function library(): PageNode[] {
  const fields: Record<string, Partial<PageNode>> = {
    Late: { isTodo: true, dueAt: at(17, 9) },
    Later: { isTodo: true, dueAt: at(18, 9, 59) },
    Tonight: { isTodo: true, dueAt: at(18, 23, 59) },
    Soon: { isTodo: true, dueAt: at(18, 10, 1) },
    Tomorrow: { isTodo: true, dueAt: at(19, 0, 0) },
    Someday: { isTodo: true },
    Done: { isTodo: true, completedAt: at(10, 8), dueAt: at(1, 8) },
    Recent: { isTodo: true, completedAt: at(17, 8) },
    Milk: { isTodo: true },
    Loose: { isTodo: true },
  }
  return outline([
    'Work',
    '  Late',
    '  Later',
    '  Tonight',
    '  Plans',
    '    Soon',
    '    Tomorrow',
    '  Someday',
    '  Done',
    '  Recent',
    'Home',
    '  Milk',
    'Notes',
    'Loose',
  ]).map((page) => ({ ...page, ...fields[page.id] }))
}

const ids = (pages: PageNode[]) => pages.map((page) => page.id)

describe('todoSections', () => {
  it('puts each to-do in its section, in the section’s order', () => {
    const sections = todoSections(library(), NOW)

    expect(ids(sections.overdue)).toEqual(['Late', 'Later'])
    expect(ids(sections.today)).toEqual(['Soon', 'Tonight'])
    expect(ids(sections.upcoming)).toEqual(['Tomorrow'])
    expect(ids(sections.noDate)).toEqual(['Someday', 'Milk', 'Loose'])
    expect(ids(sections.completed)).toEqual(['Recent', 'Done'])
  })

  it('moves a to-do to Overdue when its time passes, and Today to the next day after midnight', () => {
    expect(ids(todoSections(library(), new Date(2026, 11, 18, 10, 2)).overdue)).toEqual([
      'Late',
      'Later',
      'Soon',
    ])
    const nextDay = todoSections(library(), new Date(2026, 11, 19, 0, 0))
    expect(ids(nextDay.today)).toEqual(['Tomorrow'])
    expect(ids(nextDay.upcoming)).toEqual([])
  })

  it('narrows to one notebook, every level below it', () => {
    const sections = todoSections(library(), NOW, 'Work')

    expect(ids(sections.today)).toEqual(['Soon', 'Tonight'])
    expect(ids(sections.noDate)).toEqual(['Someday'])
    expect(ids(todoSections(library(), NOW, 'Home').noDate)).toEqual(['Milk'])
  })

  it('leaves out every page that is not a to-do', () => {
    const all = Object.values(todoSections(library(), NOW)).flat()
    expect(all.map((page) => page.id)).not.toContain('Work')
    expect(all.map((page) => page.id)).not.toContain('Notes')
  })
})

describe('notebooks', () => {
  it('finds the top-level page a page is in', () => {
    const byId = new Map(library().map((page) => [page.id, page]))
    expect(notebookOf(byId, 'Soon')).toBe('Work')
    expect(notebookOf(byId, 'Work')).toBe('Work')
    expect(notebookOf(byId, 'Loose')).toBe('Loose')
  })

  it('lists the top-level pages with a to-do below them, in tree order', () => {
    expect(ids(notebooksWithTodos(library()))).toEqual(['Work', 'Home'])
  })
})
