import { defineStore } from 'pinia'
import { computed, ref, toRaw } from 'vue'
import { ApiError, api } from '../api'
import { onTabVisible } from '../composables/onTabVisible'
import { branchesTo, isFolder, mayEdit, pageRole } from '../tree/treeModel'
import type {
  PageChange,
  PageDetail,
  PageNode,
  Position,
  Role,
  TreeResponse,
  TodoFields,
  TreeShare,
  WorkspaceSummary,
} from '../tree/types'
import { withReminder, withTodoFields, withTodoFieldsOf } from '../todos/todo'
import { useAuthStore } from './auth'
import { useNotificationsStore } from './notifications'

const chosenKey = (userId: string) => `inkpact.workspace.${userId}`

/** The workspace this account last chose on this device, or null. */
function readChosen(userId: string | null): string | null {
  if (!userId) return null
  try {
    return localStorage.getItem(chosenKey(userId))
  } catch {
    // Storage can be blocked: the person's own workspace opens.
    return null
  }
}

function rememberChosen(userId: string | null, workspaceId: string) {
  if (!userId) return
  try {
    localStorage.setItem(chosenKey(userId), workspaceId)
  } catch {
    // Not remembered, which is fine.
  }
}

/** How many workspaces one person can own: the server's `WorkspaceEndpoints.MaxOwned`, for its message. */
export const MAX_OWNED_WORKSPACES = 50

/** As times, not as text: the server leaves out a fraction of zero, so the strings do not sort. */
const byAge = (a: WorkspaceSummary, b: WorkspaceSummary) =>
  Date.parse(a.createdAt) - Date.parse(b.createdAt)

/**
 * The person's own workspace: the oldest one they own (setup's, or the one made with their account), else the first of
 * those they are in, else one they only have shares in.
 */
export function ownWorkspace(list: WorkspaceSummary[]): WorkspaceSummary | null {
  const owned = list.filter((item) => item.role === 'owner').sort(byAge)
  return owned[0] ?? list.find((item) => !item.shared) ?? list[0] ?? null
}

/** The list as the switcher shows it: the person's workspaces by name, then the oldest first; those shared with them after. */
function sorted(list: WorkspaceSummary[]): WorkspaceSummary[] {
  return [...list].sort(
    (a, b) =>
      Number(!!a.shared) - Number(!!b.shared) || a.name.localeCompare(b.name) || byAge(a, b),
  )
}

const expandedKey = (workspaceId: string) => `inkpact.tree.expanded.${workspaceId}`

function readExpanded(workspaceId: string): Set<string> {
  try {
    const stored = JSON.parse(localStorage.getItem(expandedKey(workspaceId)) ?? '[]') as unknown
    return new Set(
      Array.isArray(stored) ? stored.filter((id): id is string => typeof id === 'string') : [],
    )
  } catch {
    // Storage can be blocked or hold something else: start collapsed.
    return new Set()
  }
}

/**
 * The workspaces the person is in, and the page tree of the one that is open (run 2.1: one at a time; the choice is
 * remembered per account on this device). Every store that reads `workspace` reads again when it changes.
 *
 * The page tree of the workspace the person is in. Every change goes to the server and the tree is read again
 * afterwards, so what is on screen is always what the server decided, also when two people (or two tabs) change
 * things at once. Errors are posted as notices, never thrown into the components.
 */
export const useTreeStore = defineStore('tree', () => {
  const workspace = ref<WorkspaceSummary | null>(null)
  const workspaces = ref<WorkspaceSummary[]>([])
  const pages = ref<PageNode[]>([])
  const trash = ref<PageNode[]>([])
  /** The person's shares on pages of this tree (run 2.3): empty for an editor or owner of the workspace. */
  const shares = ref<TreeShare[]>([])
  /**
   * The role the server last gave for a page that is open, which is read again whenever access changes (run 2.2): it is
   * what the page view goes by, since a share can change while the page is open and the tree is read a moment later.
   */
  const openRoles = ref<Record<string, Role>>({})
  const treeVersion = ref(0)
  const loaded = ref(false)
  /** Whether `pages` and `trash` are those of the open workspace: not while they are read, or when that did not work. */
  const treeRead = ref(false)
  const expanded = ref<Set<string>>(new Set())
  const notifications = useNotificationsStore()
  let loadGeneration = 0
  /** Changes to pages made here: how many were started, and how many are on their way. */
  let changesStarted = 0
  let changesPending = 0
  let readsPending = 0
  let stopWatching: (() => void) | null = null
  /** The newest version of the open tree that the server told of (`treeChanged`); 0 for none. */
  let announced = 0
  /** How often a fresh read was asked for, and up to which of them the tree was read. */
  let asked = 0
  let answered = 0
  /** When the tree may be read for that again, and how many reads failed in a row. */
  let nextReadAt = 0
  let failures = 0
  let readTimer: ReturnType<typeof setTimeout> | null = null
  /** The workspaces that the person is leaving or deleting here, so that nothing tells them that it is gone. */
  const givenUp = new Set<string>()
  /** Raised by every workspace made or renamed here, so a list read before it cannot undo it. */
  let listChanges = 0
  /**
   * The ids of the workspaces the person is in, as the server last listed them, sorted; null until it has. Changes only
   * when the ids do: a workspace made or renamed here, or a name or role changed, leaves it alone. What the device keeps
   * of workspaces left goes by it (run 2.1), so it never trusts a list this tab added to itself.
   */
  const listedIds = ref<readonly string[] | null>(null)

  function takeListed(list: WorkspaceSummary[]) {
    const ids = list.map((item) => item.id).sort()
    const known = listedIds.value
    if (known && known.length === ids.length && known.every((id, i) => id === ids[i])) return
    listedIds.value = ids
  }

  /** Whether the person may change the workspace: its top level, its imports, its tags. A share does not give that. */
  const canEdit = computed(() => mayEdit(workspace.value?.role))
  /** The person's role on a page of the tree: the workspace role, raised by a share on it or above it (run 2.3). */
  function roleOf(id: string): Role | null {
    return pageRole(pages.value, shares.value, workspace.value?.role ?? null, id)
  }
  /** Whether the page and what it holds can be changed: renamed, added to. */
  function canEditPage(id: string): boolean {
    return mayEdit(roleOf(id))
  }
  /**
   * Whether pages can be put in this place, or taken out of it, or moved or trashed under it: under a page, an editor's role
   * on that page; at the top level (null), the workspace role. What a shared notebook's row asks for moving or trashing it.
   */
  function canChangePlace(parentId: string | null): boolean {
    return parentId === null ? canEdit.value : canEditPage(parentId)
  }
  /** Remembers the role the server gave for an open page. */
  function noteOpenRole(pageId: string, role: Role) {
    if (openRoles.value[pageId] !== role) openRoles.value = { ...openRoles.value, [pageId]: role }
  }
  const byId = computed(() => new Map(pages.value.map((page) => [page.id, page])))

  const userId = () => {
    const auth = useAuthStore()
    return auth.user?.id ?? auth.offlineUserId ?? null
  }

  /**
   * Finds the workspaces, opens the one chosen last on this device (or the person's own) and reads its tree. Safe to
   * call again; only the first call does anything.
   */
  async function init() {
    if (loaded.value) return
    const list = sorted(await api<WorkspaceSummary[]>('GET', '/api/workspaces'))
    workspaces.value = list
    takeListed(list)
    const chosen = readChosen(userId())
    const first = list.find((item) => item.id === chosen) ?? ownWorkspace(list)
    if (!first) return
    show(first)
    await load()
    loaded.value = true
    catchUp()
  }

  /** Puts a workspace on screen with an empty tree; its own is read next. */
  function show(next: WorkspaceSummary) {
    loadGeneration++
    workspace.value = next
    pages.value = []
    trash.value = []
    shares.value = []
    treeRead.value = false
    treeVersion.value = 0
    forgetAnnounced()
    expanded.value = readExpanded(next.id)
  }

  /**
   * Opens another workspace the person is in, remembers the choice, and reads its tree. False when the person is not in
   * it (also after reading the list again: they may have joined it since).
   */
  async function select(id: string): Promise<boolean> {
    if (workspace.value?.id === id) return true
    let next = workspaces.value.find((item) => item.id === id)
    if (!next) {
      // A list that cannot be read now opens nothing: the caller goes on in the workspace that is open.
      if (
        !(await refreshWorkspaces().then(
          () => true,
          () => false,
        ))
      )
        return false
      next = workspaces.value.find((item) => item.id === id)
    }
    if (!next) return false
    show(next)
    rememberChosen(userId(), id)
    loaded.value = true
    // The workspace is open either way; a tree that cannot be read now is read again by the next change or reload.
    await load().catch((error: unknown) => {
      notifications.post({
        type: 'error',
        code: error instanceof ApiError ? error.code : 'unknown',
      })
    })
    return true
  }

  /** The list version a read of the workspaces starts at, for `updateWorkspaces`. */
  const listVersion = () => listChanges

  /**
   * Takes a fresh list of the person's workspaces, and the open one's name and role from it. A list read before a workspace
   * was made or renamed here (`readAt`, from `listVersion`) would undo that: only the open one's role is taken from it.
   * When the open one is no longer listed (run 2.1: the person was removed from it, or left it; run 2.9c: it was deleted),
   * their own one opens, and a notice says so unless they did it themselves here.
   */
  function updateWorkspaces(list: WorkspaceSummary[], readAt = listChanges) {
    const current = list.find((item) => item.id === workspace.value?.id)
    if (readAt !== listChanges) {
      if (current && workspace.value) workspace.value = { ...workspace.value, role: current.role }
      return
    }
    takeListed(list)
    const open = workspace.value
    applyList(list)
    if (open && workspace.value?.id !== open.id && !givenUp.delete(open.id))
      notifications.post({ type: 'workspaceGone', name: open.name })
  }

  /** Shows a list of the workspaces; when the open one is not in it, the person's own one opens. */
  function applyList(list: WorkspaceSummary[]) {
    const current = list.find((item) => item.id === workspace.value?.id)
    workspaces.value = sorted(list)
    if (current) workspace.value = current
    else if (workspace.value) {
      const own = ownWorkspace(list)
      if (own) void select(own.id)
    }
  }

  async function refreshWorkspaces() {
    const readAt = listChanges
    updateWorkspaces(await api<WorkspaceSummary[]>('GET', '/api/workspaces'), readAt)
  }

  /** Makes a workspace, which the person owns, and lists it; `select` opens it. Throws the server's refusal for the form. */
  async function createWorkspace(name: string): Promise<WorkspaceSummary> {
    const created = await api<WorkspaceSummary>('POST', '/api/workspaces', { name })
    listChanges++
    workspaces.value = sorted([...workspaces.value, created])
    return created
  }

  /** Renames the open workspace (its owner only). Throws the server's refusal for the form to show. */
  async function renameWorkspace(name: string): Promise<WorkspaceSummary | null> {
    const id = workspace.value?.id
    if (!id) return null
    const renamed = await api<WorkspaceSummary>('PATCH', `/api/workspaces/${id}`, { name })
    listChanges++
    applyList(workspaces.value.map((item) => (item.id === id ? renamed : item)))
    return renamed
  }

  /**
   * Leaves or deletes a workspace with `call`, and opens the person's own one instead. A workspace that turns out to be gone
   * already (404) is what they wanted too; any other refusal is thrown for the question to show.
   */
  async function giveUpWorkspace(id: string, call: () => Promise<unknown>) {
    givenUp.add(id)
    try {
      await call()
    } catch (error) {
      if (!(error instanceof ApiError && error.status === 404)) {
        givenUp.delete(id)
        throw error
      }
    }
    // Off the list here, also when it cannot be read now; a list read before this may still have it.
    listChanges++
    applyList(workspaces.value.filter((item) => item.id !== id))
    givenUp.delete(id)
    await refreshWorkspaces().catch(() => undefined)
  }

  /** Reads the open workspace's tree and trash. `wanted` is asked once they are read: false leaves the screen as it is. */
  async function load(wanted: () => boolean = () => true): Promise<boolean> {
    const startedAt = Date.now()
    try {
      const shown = await read(wanted)
      failures = 0
      // A large tree takes long to read, and is not read over and over while an import fills it.
      nextReadAt = Date.now() + Math.min(Math.max((Date.now() - startedAt) * 4, 300), 10_000)
      return shown
    } catch (error) {
      nextReadAt = Date.now() + Math.min(1000 * 2 ** failures++, 30_000)
      throw error
    } finally {
      catchUp()
    }
  }

  async function read(wanted: () => boolean): Promise<boolean> {
    if (!workspace.value) return false
    const id = workspace.value.id
    const mine = ++loadGeneration
    const askedBefore = asked
    const announcedBefore = announced
    readsPending++
    const [tree, trashed] = await Promise.all([
      api<TreeResponse>('GET', `/api/workspaces/${id}/pages`),
      api<PageNode[]>('GET', `/api/workspaces/${id}/trash`),
    ]).finally(() => readsPending--)
    if (mine !== loadGeneration || workspace.value?.id !== id || !wanted()) return false
    // This is what was asked for before it started. Of a version told of before that it cannot be short, unless the server
    // has an older database now (a restored backup), and then that version is no longer one to wait for.
    answered = askedBefore
    if (announced === announcedBefore) announced = 0
    if (tree.treeVersion < treeVersion.value) return false
    pages.value = tree.pages
    shares.value = tree.shares ?? []
    treeVersion.value = tree.treeVersion
    trash.value = trashed
    treeRead.value = true
    return true
  }

  /**
   * Reads the tree again in the background, for what other people and other devices changed. Never over a change made here:
   * one on its way reads the tree itself when it is done, and one that starts meanwhile already shows on the screen. A tree
   * that cannot be read now is read again the next time, and a read that is under way will do.
   */
  async function refresh(): Promise<boolean> {
    if (!loaded.value || changesPending > 0 || readsPending > 0) return false
    const startedAt = changesStarted
    return load(() => startedAt === changesStarted).catch(() => false)
  }

  /** Whether the server has a newer tree than the one on the screen, or a fresh read was asked for and not done yet. */
  const isBehind = () => announced > treeVersion.value || answered < asked

  /**
   * The server says that a tree has this version now (0: the person can no longer see it). Another workspace's is read when
   * it is opened. A change made here is told of as well, and has read the tree itself by then.
   */
  function treeChanged(workspaceId: string, version: number) {
    if (workspace.value?.id !== workspaceId) return
    if (version === 0) asked++
    else announced = Math.max(announced, version)
    catchUp()
  }

  /** Reads the tree again as soon as that can be done, and keeps trying: someone came back, or the connection did. */
  function readAgain() {
    asked++
    nextReadAt = 0
    failures = 0
    stopReadTimer()
    catchUp()
  }

  /**
   * Brings a tree that is behind up to date. Unlike `refresh` it does not give up: what is in the way (a change made here, a
   * read that started too early, a server that cannot be reached) calls this again when it is done, or the timer does.
   */
  function catchUp() {
    if (readTimer || !isBehind()) return
    if (!loaded.value || !workspace.value || changesPending > 0 || readsPending > 0) return
    const wait = nextReadAt - Date.now()
    if (wait > 0) {
      readTimer = setTimeout(() => {
        readTimer = null
        catchUp()
      }, wait)
      return
    }
    const startedAt = changesStarted
    load(() => startedAt === changesStarted).catch((error: unknown) => {
      // The workspace is gone, or the session: asking again changes nothing.
      if (error instanceof ApiError && [401, 403, 404].includes(error.status)) forgetAnnounced()
    })
  }

  function stopReadTimer() {
    if (readTimer) clearTimeout(readTimer)
    readTimer = null
  }

  function forgetAnnounced() {
    stopReadTimer()
    announced = 0
    answered = asked
    nextReadAt = 0
    failures = 0
  }

  /** Reads the tree again whenever the tab comes back into view, as the favorites do. */
  function watchFocus() {
    stopWatching ??= onTabVisible(readAgain)
  }

  /** Runs a change to pages, which a refresh in the background leaves alone. */
  async function changing<T>(run: () => Promise<T>): Promise<T> {
    changesStarted++
    changesPending++
    try {
      return await run()
    } finally {
      changesPending--
      catchUp()
    }
  }

  function persistExpanded() {
    if (!workspace.value) return
    try {
      localStorage.setItem(expandedKey(workspace.value.id), JSON.stringify([...expanded.value]))
    } catch {
      // Not remembered, which is fine.
    }
  }

  function setExpanded(id: string, open: boolean) {
    const next = new Set(expanded.value)
    if (open) next.add(id)
    else next.delete(id)
    expanded.value = next
    persistExpanded()
  }

  // ---- the selected folder (run 2.10c) ----------------------------------------------------------------------------------

  const folderId = ref<string | null>(null)
  /** The folder that the person pressed last: what they add goes into it. Not kept, and none once it is gone from the tree. */
  const selectedFolder = computed(() => {
    const page = folderId.value ? byId.value.get(folderId.value) : undefined
    return page && isFolder(page) ? page : null
  })
  function selectFolder(id: string | null) {
    folderId.value = id
  }

  /** The page made last: opening that one is no reason to let go of the folder it was made in. */
  let lastMade: string | null = null
  /** A page is on the screen: the folder that was selected is not what the person is at any more. */
  function pageOpened(id: string) {
    if (id !== lastMade) selectFolder(null)
  }

  /** A folder that an address, a favourite or a search result led to: the list brings it into view, and takes it off here. */
  const folderToShow = ref<string | null>(null)
  function showFolder(id: string) {
    reveal(id)
    setExpanded(id, true)
    selectFolder(id)
    folderToShow.value = id
  }

  /** Opens every branch above a page, so that it is on screen. */
  function reveal(id: string) {
    const above = branchesTo(pages.value, id).filter((branch) => !expanded.value.has(branch))
    if (above.length === 0) return
    expanded.value = new Set([...expanded.value, ...above])
    persistExpanded()
  }

  /**
   * Runs a change. Returns what the server answered, or null after telling the person why it did not work. Once the server
   * has made the change it is returned, also when reading the tree again fails: the caller must not try it a second time.
   */
  function change(call: () => Promise<PageChange>): Promise<PageChange | null> {
    return changing(() => changeNow(call))
  }

  async function changeNow(call: () => Promise<PageChange>): Promise<PageChange | null> {
    let result: PageChange
    try {
      result = await call()
    } catch (error) {
      tellFailure(error)
      // Whatever went wrong, the screen may no longer match the server: read it again.
      await load().catch(() => undefined)
      return null
    }
    // A tree that cannot be read now is read again by the next change or reload.
    await load().catch(() => undefined)
    return result
  }

  /** Tells the person why a change did not work. */
  function tellFailure(error: unknown) {
    notifications.post({
      type: 'error',
      code: error instanceof ApiError ? error.code : 'unknown',
      retryAfterSeconds: error instanceof ApiError ? error.retryAfterSeconds : undefined,
    })
  }

  function positionBody(position: Position) {
    return {
      parentId: position.parentId,
      afterId: position.afterId ?? null,
      beforeId: position.beforeId ?? null,
    }
  }

  /** Makes a page; with `isTodo`, a to-do (run 2.5). */
  async function create(
    title: string,
    position: Position = { parentId: null },
    options: { isTodo?: boolean; folder?: boolean } = {},
  ) {
    const workspaceId = workspace.value?.id
    if (!workspaceId) return null
    const result = await change(() =>
      api<PageChange>('POST', `/api/workspaces/${workspaceId}/pages`, {
        title,
        ...positionBody(position),
        ...(options.isTodo ? { isTodo: true } : {}),
        ...(options.folder ? { kind: 'folder' } : {}),
      }),
    )
    if (result) lastMade = result.page.id
    if (result && position.parentId) setExpanded(position.parentId, true)
    return result
  }

  async function rename(id: string, title: string) {
    return change(() =>
      api<PageChange>('PATCH', `/api/pages/${id}`, {
        title,
        expectedVersion: byId.value.get(id)?.version,
      }),
    )
  }

  /** Gives a page an icon, or with null takes it away (issue 54). By the rules of a title: the last one wins. */
  async function setIcon(id: string, icon: string | null) {
    return change(() =>
      api<PageChange>('PATCH', `/api/pages/${id}/icon`, {
        icon,
        expectedVersion: byId.value.get(id)?.version,
      }),
    )
  }

  async function move(id: string, position: Position) {
    const result = await change(() =>
      api<PageChange>('POST', `/api/pages/${id}/move`, {
        ...positionBody(position),
        expectedVersion: byId.value.get(id)?.version,
      }),
    )
    if (result && position.parentId) setExpanded(position.parentId, true)
    return result
  }

  /** Puts a page in the trash and tells the person, with a way to take it back. */
  async function trashPage(id: string) {
    const title = byId.value.get(id)?.title ?? ''
    const result = await change(() =>
      api<PageChange>('POST', `/api/pages/${id}/trash`, {
        expectedVersion: byId.value.get(id)?.version,
      }),
    )
    if (result) notifications.post({ type: 'trashed', pageId: id, title })
    return result
  }

  async function restore(id: string) {
    const title =
      trash.value.find((page) => page.id === id)?.title ?? byId.value.get(id)?.title ?? ''
    const result = await change(() => api<PageChange>('POST', `/api/pages/${id}/restore`, {}))
    if (result)
      notifications.post({
        type: 'restored',
        pageId: id,
        title,
        toTopLevel: result.restoredTo === 'root',
      })
    return result
  }

  /** Deletes a page in the trash for good, with everything below it (run 2.9b; the workspace's owner only). */
  function deleteForGood(id: string): Promise<number | null> {
    return deleting(`/api/pages/${encodeURIComponent(id)}`)
  }

  /** Deletes everything in the open workspace's trash for good (run 2.9b; its owner only). */
  async function emptyTrash(): Promise<number | null> {
    const workspaceId = workspace.value?.id
    if (!workspaceId) return null
    return deleting(`/api/workspaces/${encodeURIComponent(workspaceId)}/trash`)
  }

  /** Runs one of the two, reads the trash again and tells how many pages went, or why they did not. */
  function deleting(path: string): Promise<number | null> {
    return changing(async () => {
      let deleted: number | null = null
      try {
        deleted = (await api<{ deleted: number }>('DELETE', path)).deleted
        notifications.post({ type: 'deletedForGood', count: deleted })
      } catch (error) {
        tellFailure(error)
      }
      await load().catch(() => undefined)
      return deleted
    })
  }

  /** Puts another object in the tree for a page, so the lists computed from it follow. */
  function replacePage(next: PageNode) {
    pages.value = pages.value.map((page) => (page.id === next.id ? next : page))
  }

  /**
   * The to-do changes of one page that are on their way (run 2.5): sent one after another, so that a tick and an untick in
   * quick succession reach the server in the order they were made, and the tree is read again once, after the last.
   * `base` is the page before the first of them, `shown` what the tree shows now, `last` the server's latest answer.
   */
  interface TodoQueue {
    pending: number
    tail: Promise<unknown>
    base: PageNode | undefined
    shown: PageNode | undefined
    last: PageChange | null
  }
  const todoQueues = new Map<string, TodoQueue>()

  /**
   * Changes a page's to-do fields (run 2.5): only those named, last write wins per field. The tree shows the change at
   * once. After the last change on its way, the tree is read again, as after any change; when that cannot be read (the
   * device is offline), the page shows the server's latest answer, or what it was before when the server took none, so
   * the screen never keeps a change the server does not have. Only the to-do fields are taken from an answer: the tree may
   * show a page in another place than its row has (a share's top). Returns the server's answer, or null after telling the
   * person why there is none.
   */
  function setTodo(id: string, fields: TodoFields): Promise<PageChange | null> {
    return changing(() => setTodoNow(id, fields))
  }

  async function setTodoNow(id: string, fields: TodoFields): Promise<PageChange | null> {
    const current = byId.value.get(id)
    let queue = todoQueues.get(id)
    if (!queue) {
      const base = current ? toRaw(current) : undefined
      queue = { pending: 0, tail: Promise.resolve(), base, shown: undefined, last: null }
      todoQueues.set(id, queue)
    }
    if (current) {
      queue.shown = withTodoFields(toRaw(current), fields, new Date().toISOString())
      replacePage(queue.shown)
    }
    queue.pending++
    const request = queue.tail.then(() => api<PageChange>('PATCH', `/api/pages/${id}/todo`, fields))
    queue.tail = request.catch(() => undefined)
    let result: PageChange | null = null
    try {
      result = await request
      queue.last = result
    } catch (error) {
      tellFailure(error)
    }
    if (--queue.pending > 0) return result

    todoQueues.delete(id)
    await load().catch(() => undefined)
    const { shown, last, base } = queue
    if (shown && toRaw(byId.value.get(id)) === shown) {
      const truth = last?.page ?? base
      if (truth) replacePage(withTodoFieldsOf(shown, truth))
    }
    return result
  }

  /**
   * The bell changes of one page that are on their way (run 2.6), sent one after another as the to-do changes are.
   * `truth` is whether the person has the reminder as far as the server has said, `shown` what the tree shows now.
   */
  interface ReminderQueue {
    pending: number
    tail: Promise<unknown>
    truth: boolean
    shown: PageNode | undefined
  }
  const reminderQueues = new Map<string, ReminderQueue>()

  /**
   * Turns the person's reminder of a to-do on or off (run 2.6). The tree shows it at once. After the last change on its
   * way, the tree is read again, as after a to-do change: that read is newer than any read started before the server
   * took the change, so none of those can bring the old bell back, and a refused change is taken back (with the tree's
   * notice). When the tree cannot be read, a page it still shows as this left it gets what the server last said. That
   * starts from the server's word, not the tree's: while a to-do change is on its way, the tree may show a bell that
   * change only guessed (a first due date turns it on). Returns whether the server took this change.
   */
  function setReminder(id: string, on: boolean): Promise<boolean> {
    return changing(() => setReminderNow(id, on))
  }

  async function setReminderNow(id: string, on: boolean): Promise<boolean> {
    const current = byId.value.get(id)
    let queue = reminderQueues.get(id)
    if (!queue) {
      const todo = todoQueues.get(id)
      const known = todo ? (todo.last?.page ?? todo.base) : current
      queue = {
        pending: 0,
        tail: Promise.resolve(),
        truth: known?.reminder === true,
        shown: undefined,
      }
      reminderQueues.set(id, queue)
    }
    if (current) {
      queue.shown = withReminder(toRaw(current), on)
      replacePage(queue.shown)
    }
    queue.pending++
    const request = queue.tail.then(() =>
      api<void>(on ? 'PUT' : 'DELETE', `/api/pages/${id}/reminder`),
    )
    queue.tail = request.catch(() => undefined)
    let taken = false
    try {
      await request
      queue.truth = on
      taken = true
    } catch (error) {
      tellFailure(error)
    }
    if (--queue.pending > 0) return taken

    reminderQueues.delete(id)
    const read = await load().catch(() => false)
    const { shown, truth } = queue
    if (!read && shown && toRaw(byId.value.get(id)) === shown)
      replacePage(withReminder(shown, truth))
    return taken
  }

  /** One page and whether it is in the trash. Null when it does not exist or is not the person's to see. */
  async function fetchPage(id: string): Promise<PageDetail | null> {
    try {
      return await api<PageDetail>('GET', `/api/pages/${id}`)
    } catch (error) {
      if (error instanceof ApiError && error.status === 404) return null
      throw error
    }
  }

  /** Forgets everything, when the person leaves, so the next one starts clean. */
  function reset() {
    stopWatching?.()
    stopWatching = null
    loadGeneration++
    forgetAnnounced()
    workspace.value = null
    workspaces.value = []
    pages.value = []
    trash.value = []
    shares.value = []
    openRoles.value = {}
    treeVersion.value = 0
    loaded.value = false
    expanded.value = new Set()
    listedIds.value = null
    givenUp.clear()
    folderId.value = null
    folderToShow.value = null
    lastMade = null
  }

  return {
    workspace,
    workspaces,
    listedIds,
    pages,
    trash,
    shares,
    openRoles,
    treeVersion,
    loaded,
    treeRead,
    expanded,
    canEdit,
    roleOf,
    canEditPage,
    canChangePlace,
    noteOpenRole,
    byId,
    init,
    load,
    refresh,
    readAgain,
    treeChanged,
    watchFocus,
    reset,
    select,
    listVersion,
    updateWorkspaces,
    refreshWorkspaces,
    giveUpWorkspace,
    createWorkspace,
    renameWorkspace,
    setExpanded,
    selectedFolder,
    selectFolder,
    pageOpened,
    folderToShow,
    showFolder,
    reveal,
    create,
    rename,
    setIcon,
    move,
    trashPage,
    restore,
    deleteForGood,
    emptyTrash,
    setTodo,
    setReminder,
    fetchPage,
  }
})
