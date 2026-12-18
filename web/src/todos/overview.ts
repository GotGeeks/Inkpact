import type { PageNode } from '../tree/types'
import { daysFrom, isDone } from './todo'

/** The overview's sections (run 2.5), each in the order it is shown. */
export interface TodoSections {
  /** Not done, due before now: the oldest first. */
  overdue: PageNode[]
  /** Not done, due later today: the soonest first. */
  today: PageNode[]
  /** Not done, due after today: the soonest first. */
  upcoming: PageNode[]
  /** Not done, without a due date: in tree order. */
  noDate: PageNode[]
  /** Done: the most recently done first. */
  completed: PageNode[]
}

/** The top-level page a page is in (a notebook), or the page itself when it is at the top. */
export function notebookOf(byId: ReadonlyMap<string, PageNode>, id: string): string {
  let current = byId.get(id)
  const seen = new Set<string>()
  while (current?.parentId && !seen.has(current.id)) {
    seen.add(current.id)
    const parent = byId.get(current.parentId)
    if (!parent) break
    current = parent
  }
  return current?.id ?? id
}

/** The top-level pages with a to-do below them, in tree order: what the overview can be narrowed to. */
export function notebooksWithTodos(pages: readonly PageNode[]): PageNode[] {
  const byId = new Map(pages.map((page) => [page.id, page]))
  const holding = new Set(
    pages.filter((page) => page.isTodo && page.parentId).map((page) => notebookOf(byId, page.id)),
  )
  return pages.filter((page) => page.parentId === null && holding.has(page.id))
}

const time = (iso: string) => Date.parse(iso)

/**
 * The to-dos of the tree in their sections, at `now` and in the browser's time zone; with `notebookId`, only those in
 * that notebook (itself included). The tree is in tree order, which is the order of the to-dos without a date.
 */
export function todoSections(
  pages: readonly PageNode[],
  now: Date,
  notebookId: string | null = null,
): TodoSections {
  const byId = new Map(pages.map((page) => [page.id, page]))
  const sections: TodoSections = { overdue: [], today: [], upcoming: [], noDate: [], completed: [] }
  for (const page of pages) {
    if (!page.isTodo) continue
    if (notebookId !== null && notebookOf(byId, page.id) !== notebookId) continue
    if (isDone(page)) sections.completed.push(page)
    else if (!page.dueAt) sections.noDate.push(page)
    else if (time(page.dueAt) < now.getTime()) sections.overdue.push(page)
    else if (daysFrom(now, new Date(page.dueAt)) === 0) sections.today.push(page)
    else sections.upcoming.push(page)
  }
  const byDue = (a: PageNode, b: PageNode) => time(a.dueAt!) - time(b.dueAt!)
  sections.overdue.sort(byDue)
  sections.today.sort(byDue)
  sections.upcoming.sort(byDue)
  sections.completed.sort((a, b) => time(b.completedAt!) - time(a.completedAt!))
  return sections
}
