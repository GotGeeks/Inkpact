import { hasWords, searchWords } from '../search/matchTitle'
import { isDone } from '../todos/todo'
import type { PageNode, Position, Role, TreeShare } from './types'

/** One line of the sidebar: a page, how deep it is, and what can be done to its branch. */
export interface Row {
  page: PageNode
  /** 1 for the top level, as aria-level counts. */
  level: number
  /** Whether it opens: there are pages in it, or it is a folder, which opens when it is empty too. */
  hasChildren: boolean
  /** Only for a folder with nothing in it. */
  empty?: true
  expanded: boolean
  /** Place among its siblings, 1-based, and how many there are, for aria-posinset and aria-setsize. */
  position: number
  setSize: number
}

/** Whether this is a folder (run 2.10c): it holds other pages, and has no page of its own to open. */
export const isFolder = (page: { kind?: 'folder' } | null | undefined): boolean =>
  page?.kind === 'folder'

/** Whether a page can be opened in the list, and whether it is a folder with nothing in it. */
const branch = (page: PageNode, inside: number) => ({
  hasChildren: inside > 0 || isFolder(page),
  ...(isFolder(page) && inside === 0 ? { empty: true as const } : {}),
})

/** Pages grouped by parent. The server sends the tree in order, so each group is in sibling order. */
export function groupByParent(pages: readonly PageNode[]): Map<string | null, PageNode[]> {
  const groups = new Map<string | null, PageNode[]>()
  for (const page of pages) {
    const siblings = groups.get(page.parentId)
    if (siblings) siblings.push(page)
    else groups.set(page.parentId, [page])
  }
  return groups
}

/** The lines the sidebar shows: every page whose parents are all expanded, parents before children. */
export function visibleRows(pages: readonly PageNode[], expanded: ReadonlySet<string>): Row[] {
  const groups = groupByParent(pages)
  const rows: Row[] = []

  const walk = (parentId: string | null, level: number) => {
    const siblings = groups.get(parentId) ?? []
    siblings.forEach((page, index) => {
      const opens = branch(page, groups.get(page.id)?.length ?? 0)
      const isExpanded = opens.hasChildren && expanded.has(page.id)
      rows.push({
        page,
        level,
        ...opens,
        expanded: isExpanded,
        position: index + 1,
        setSize: siblings.length,
      })
      if (isExpanded) walk(page.id, level + 1)
    })
  }

  walk(null, 1)
  return rows
}

/** The line below the pages of one place that holds its done to-dos. It folds as a branch does. */
export interface CompletedRow {
  /** Its own id among the lines (`completedId`), as it is no page. */
  completed: string
  /** The page whose done to-dos these are; null for the top level. */
  parentId: string | null
  count: number
  level: number
  expanded: boolean
  position: number
  setSize: number
}

export type TreeLine = Row | CompletedRow

export const isCompletedRow = (line: TreeLine): line is CompletedRow => 'completed' in line

/** What a line is known by: the id of its page, or its own. */
export const lineId = (line: TreeLine): string =>
  isCompletedRow(line) ? line.completed : line.page.id

/** The id of the line for the done to-dos in this place. What is open is kept with it, among the open branches. */
export const completedId = (parentId: string | null): string => `completed:${parentId ?? ''}`

/**
 * The lines of the sidebar: as `visibleRows`, with the done to-dos of each place folded away under one line below the rest,
 * so that a long list shows what is left. Both parts keep the order of the tree. `amongDone` says which of them a page is in:
 * one that was just ticked stays where it was for a moment (`useSettling`).
 */
export function treeLines(
  pages: readonly PageNode[],
  expanded: ReadonlySet<string>,
  amongDone: (page: PageNode) => boolean = isDone,
): TreeLine[] {
  const groups = groupByParent(pages)
  const lines: TreeLine[] = []

  const add = (siblings: readonly PageNode[], level: number, setSize: number) => {
    siblings.forEach((page, index) => {
      const opens = branch(page, groups.get(page.id)?.length ?? 0)
      const isExpanded = opens.hasChildren && expanded.has(page.id)
      lines.push({ page, level, ...opens, expanded: isExpanded, position: index + 1, setSize })
      if (isExpanded) walk(page.id, level + 1)
    })
  }
  const walk = (parentId: string | null, level: number) => {
    const siblings = groups.get(parentId) ?? []
    const open = siblings.filter((page) => !amongDone(page))
    const done = siblings.filter(amongDone)
    const setSize = open.length + (done.length > 0 ? 1 : 0)
    add(open, level, setSize)
    if (done.length === 0) return
    const completed = completedId(parentId)
    const isExpanded = expanded.has(completed)
    lines.push({
      completed,
      parentId,
      count: done.length,
      level,
      expanded: isExpanded,
      position: setSize,
      setSize,
    })
    if (isExpanded) add(done, level + 1, done.length)
  }

  walk(null, 1)
  return lines
}

/**
 * The lines whose title has every word of the search in it, each below what it is in, and the ids of those that were found: the
 * other lines are only there to say where. The done to-dos stand at their own place in the order and not under Completed, so
 * that a tick in a list that is filtered moves nothing.
 */
export function filteredLines(
  pages: readonly PageNode[],
  query: string,
): { lines: Row[]; found: Set<string> } {
  const words = searchWords(query)
  const byId = new Map(pages.map((page) => [page.id, page]))
  const shown = new Set<string>()
  const found = new Set<string>()
  for (const page of pages) {
    if (!hasWords(page.title, words)) continue
    found.add(page.id)
    for (let at: PageNode | undefined = page; at && !shown.has(at.id);) {
      shown.add(at.id)
      at = at.parentId === null ? undefined : byId.get(at.parentId)
    }
  }
  const groups = groupByParent(pages.filter((page) => shown.has(page.id)))
  const lines: Row[] = []
  const walk = (parentId: string | null, level: number) => {
    const siblings = groups.get(parentId) ?? []
    siblings.forEach((page, index) => {
      const expanded = groups.has(page.id)
      lines.push({
        page,
        level,
        hasChildren: expanded || isFolder(page),
        expanded,
        position: index + 1,
        setSize: siblings.length,
      })
      walk(page.id, level + 1)
    })
  }
  walk(null, 1)
  return { lines, found }
}

/**
 * For each line, what the dotted lines in front of it need to know: per level, from the second to its own, whether something
 * else in that same place comes further down.
 */
export function guidesOf(lines: readonly TreeLine[]): boolean[][] {
  const goesOn: boolean[] = []
  return lines.map(({ level, position, setSize }) => {
    goesOn.length = level - 1
    goesOn[level - 1] = position < setSize
    return goesOn.slice(1)
  })
}

/** The line a line is inside of: the nearest one above it that is a level higher; null at the top level. */
export function parentLine(lines: readonly TreeLine[], index: number): TreeLine | null {
  const level = lines[index]?.level ?? 1
  for (let above = index - 1; above >= 0; above--) {
    if (lines[above]!.level < level) return lines[above]!
  }
  return null
}

/** The branches to open for a page to be on screen: the pages above it, and Completed where one of them is a done to-do. */
export function branchesTo(pages: readonly PageNode[], id: string): string[] {
  const byId = new Map(pages.map((page) => [page.id, page]))
  const above = ancestorIds(pages, id)
  const folded = [id, ...above]
    .map((each) => byId.get(each))
    .filter((page) => page !== undefined && isDone(page))
    .map((page) => completedId(page!.parentId))
  return [...above, ...folded]
}

/** Every page below this one, at any depth. */
export function descendantIds(pages: readonly PageNode[], id: string): Set<string> {
  const groups = groupByParent(pages)
  const found = new Set<string>()
  const stack = [id]
  while (stack.length > 0) {
    for (const child of groups.get(stack.pop()!) ?? []) {
      found.add(child.id)
      stack.push(child.id)
    }
  }
  return found
}

/** The pages above this one, nearest first. */
export function ancestorIds(pages: readonly PageNode[], id: string): string[] {
  const byId = new Map(pages.map((page) => [page.id, page]))
  const ancestors: string[] = []
  let parent = byId.get(id)?.parentId ?? null
  while (parent !== null && !ancestors.includes(parent)) {
    ancestors.push(parent)
    parent = byId.get(parent)?.parentId ?? null
  }
  return ancestors
}

const rank: Record<Role, number> = { viewer: 1, editor: 2, owner: 3 }

/** Whether a role may change a page: the server's editor bar. No role at all (null) may not. */
export function mayEdit(role: Role | null | undefined): boolean {
  return role === 'owner' || role === 'editor'
}

/**
 * The person's role on a page (run 2.3): their role in the workspace, raised by a share on the page or on a page above it.
 * The server decides in the end (`page_role`); this is the same rule on the tree the client has, so what the tree offers is
 * what the server would take. A share lists only those that count, and gives viewer or editor, never owner.
 */
export function pageRole(
  pages: readonly PageNode[],
  shares: readonly TreeShare[],
  workspaceRole: Role | null,
  id: string,
): Role | null {
  let best = workspaceRole
  if (best === 'owner' || shares.length === 0) return best
  const byId = new Map(pages.map((page) => [page.id, page]))
  const given = new Map(shares.map((share) => [share.pageId, share.role]))
  const seen = new Set<string>()
  for (
    let at: string | null = id;
    at !== null && !seen.has(at);
    at = byId.get(at)?.parentId ?? null
  ) {
    seen.add(at)
    const role = given.get(at)
    if (role && (!best || rank[role] > rank[best])) best = role
  }
  return best
}

/**
 * Where in the siblings (without the moved page) a position puts a page, or -1 when it names a neighbour that is not
 * one of them. The same rules as the server's, so a drop the client allows is one the server accepts.
 */
export function insertIndex(
  siblingIds: readonly string[],
  position: Pick<Position, 'afterId' | 'beforeId'>,
): number {
  const { afterId, beforeId } = position
  if (afterId) {
    const at = siblingIds.indexOf(afterId)
    if (at < 0) return -1
    if (beforeId && siblingIds[at + 1] !== beforeId) return -1
    return at + 1
  }
  if (beforeId) return siblingIds.indexOf(beforeId)
  return siblingIds.length
}

/** True when moving the page there would leave everything as it is. */
export function isNoMove(pages: readonly PageNode[], id: string, position: Position): boolean {
  const page = pages.find((p) => p.id === id)
  if (!page || page.parentId !== position.parentId) return false

  const siblings = (groupByParent(pages).get(position.parentId) ?? []).map((p) => p.id)
  const others = siblings.filter((sibling) => sibling !== id)
  return insertIndex(others, position) === siblings.indexOf(id)
}

export type DropZone = 'before' | 'inside' | 'after'

/**
 * Which part of a row the pointer is over: of a folder the top quarter, the bottom quarter, or the middle; of anything else
 * the top or the bottom half, as nothing goes into it.
 */
export function zoneAt(offsetY: number, height: number, folder: boolean): DropZone {
  const fraction = height > 0 ? offsetY / height : 0.5
  if (!folder) return fraction < 0.5 ? 'before' : 'after'
  return fraction < 0.25 ? 'before' : fraction > 0.75 ? 'after' : 'inside'
}

/**
 * Where dropping `dragged` on `over` puts it, or null when that is not allowed or changes nothing: into something that is no
 * folder, onto itself, into itself (a folder cannot be its own descendant), or where it already is.
 */
export function dropPosition(
  pages: readonly PageNode[],
  dragged: string,
  over: string,
  zone: DropZone,
): Position | null {
  const target = pages.find((p) => p.id === over)
  if (!target || over === dragged || descendantIds(pages, dragged).has(over)) return null
  if (zone === 'inside' && !isFolder(target)) return null
  // A done to-do and one that is not stand in lists of their own: next to each other in one place, nothing would move.
  const moving = pages.find((p) => p.id === dragged)
  if (
    zone !== 'inside' &&
    moving &&
    moving.parentId === target.parentId &&
    isDone(moving) !== isDone(target)
  )
    return null

  const position: Position =
    zone === 'before'
      ? { parentId: target.parentId, beforeId: target.id }
      : zone === 'after'
        ? { parentId: target.parentId, afterId: target.id }
        : { parentId: target.id }
  return isNoMove(pages, dragged, position) ? null : position
}

export type MoveDirection = 'up' | 'down' | 'indent' | 'outdent'

/**
 * The position that a keyboard move leads to, or null when the page cannot go that way: up past the first sibling,
 * down past the last, into a sibling above it that is no folder or that it does not have, out of the top level.
 */
export function keyboardMove(
  pages: readonly PageNode[],
  id: string,
  direction: MoveDirection,
): Position | null {
  const page = pages.find((p) => p.id === id)
  if (!page) return null

  const groups = groupByParent(pages)
  // Only those it stands among on the screen: the done to-dos have a list of their own.
  const siblings = (groups.get(page.parentId) ?? []).filter(
    (sibling) => isDone(sibling) === isDone(page),
  )
  const index = siblings.findIndex((sibling) => sibling.id === id)

  switch (direction) {
    case 'up':
      return index > 0 ? { parentId: page.parentId, beforeId: siblings[index - 1]!.id } : null
    case 'down':
      return index >= 0 && index < siblings.length - 1
        ? { parentId: page.parentId, afterId: siblings[index + 1]!.id }
        : null
    case 'indent': {
      // Becomes the last one in the folder just above.
      const above = siblings[index - 1]
      return isFolder(above) ? { parentId: above!.id } : null
    }
    case 'outdent': {
      const parent = pages.find((p) => p.id === page.parentId)
      return parent ? { parentId: parent.parentId, afterId: parent.id } : null
    }
  }
}

/** What a person can choose as a new place in the Move dialog: every folder except the one moving and those in it. */
export function moveTargets(pages: readonly PageNode[], moving: string): Row[] {
  const blocked = descendantIds(pages, moving)
  blocked.add(moving)
  const folders = pages.filter(isFolder)
  return visibleRows(folders, new Set(folders.map((p) => p.id))).filter(
    (row) => !blocked.has(row.page.id),
  )
}
