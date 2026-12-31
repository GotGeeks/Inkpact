import { vi, type Mock } from 'vitest'
import type { Attention } from '../admin/types'
import { jsonResponse } from './helpers'
import type { SearchResponse } from '../search/types'
import type { OpenInvite } from '../settings/invites'
import type { Member } from '../settings/members'
import type { VersionInfo } from '../stores/version'
import type { TagPagesResponse, TagRef, WorkspaceTag } from '../tags/types'
import { withTodoFields } from '../todos/todo'
import type {
  PageChange,
  PageNode,
  Role,
  SharedPage,
  TreeShare,
  WorkspaceSummary,
} from '../tree/types'

export const workspace: WorkspaceSummary = {
  id: 'w1',
  name: 'Private',
  role: 'owner',
  createdAt: '2026-01-01T00:00:00Z',
}

/** Another workspace the person is in, with its own pages (run 2.1). */
export interface OtherWorkspace {
  summary: WorkspaceSummary
  pages?: PageNode[]
  /** The person's shares on its pages (run 2.3), as its tree answers them. */
  shares?: TreeShare[]
}

/** Builds pages from an outline, two spaces of indent per level, in tree order. Ids are the titles; `Name/` is a folder. */
export function outline(lines: string[]): PageNode[] {
  const stack: string[] = []
  return lines.map((line, i) => {
    const level = (line.length - line.trimStart().length) / 2
    const title = line.trim().replace(/\/$/, '')
    stack.length = level
    const parentId = level === 0 ? null : stack[level - 1]!
    stack[level] = title
    return {
      id: title,
      parentId,
      title,
      sortKey: `k${i}`,
      version: 1,
      updatedAt: '2026-10-26T10:00:00Z',
      ...(line.endsWith('/') ? { kind: 'folder' as const } : {}),
    }
  })
}

/** What the server answers for the pages that link to a page. */
export interface BacklinksAnswer {
  items: { id: string; title: string; parentTitle: string | null }[]
  more: boolean
}

export interface FakeTree {
  fetch: Mock
  /** The texts that were searched for, in order. */
  searches: () => string[]
  /** The writes the client made, in order: method, path and body. */
  writes: () => { method: string; path: string; body: Record<string, unknown> }[]
  setPages: (pages: PageNode[]) => void
  setTrash: (pages: PageNode[]) => void
  /** What the server says links to a page, from now on. */
  setBacklinks: (pageId: string, answer: BacklinksAnswer | Response) => void
  /** The pages whose backlinks were asked for, in order. */
  backlinkReads: () => string[]
  /** What the server says the person starred or opened, from now on. */
  setFavorites: (ids: string[]) => void
  setRecent: (items: { pageId: string; openedAt: string }[]) => void
  /** The favorite ids the server holds now. */
  favorites: () => string[]
  /** Makes the next write fail with this status and code (and field). */
  failNext: (status: number, code: string, field?: string) => void
  /** The open invites the server holds now (run 2.1). */
  invites: () => OpenInvite[]
  /** What reading the open invites answers from now on: a list, or a Response for an error. */
  setInvites: (answer: OpenInvite[] | Response) => void
  /** The open workspace's members the server holds now (run 2.1). */
  members: () => Member[]
  /** What reading the members answers from now on: a list, or a Response for an error. */
  setMembers: (answer: Member[] | Response) => void
  /** What `GET /api/shared` answers from now on (run 2.3). */
  setShared: (items: SharedPage[]) => void
  /** The open workspace's shares, as its tree answers them from now on. */
  setShares: (shares: TreeShare[]) => void
}

/** The person signed in (Jos, `u1`) as a member of the open workspace, with their role in it. */
export const memberJos = (role: Member['role'] = 'owner'): Member => ({
  userId: 'u1',
  displayName: 'Jos',
  email: 'jos@example.com',
  role,
  joinedAt: '2026-01-01T00:00:00Z',
  you: true,
})

/**
 * A stand-in for the server's tree API. Reading gives what was set; a write is recorded and answered with a change
 * for the page it was about, without changing what reading gives (a test sets the pages it wants to see next).
 */
export function fakeTree(
  initial: {
    pages?: PageNode[]
    trash?: PageNode[]
    role?: WorkspaceSummary['role']
    restoredTo?: 'original' | 'root'
    /** Pages the server says are in the trash only because a page above them is. */
    hidden?: string[]
    /** Answers a search (a Response for an error); a promise lets a test hold an answer back. Without it, a search is an unexpected read. */
    search?: (
      query: string,
      signal: AbortSignal | undefined,
    ) => SearchResponse | Response | Promise<SearchResponse | Response>
    /** Answers the check before an export; a 204 without it. */
    exportCheck?: () => Response
    /** The pages that link to a page, by its id; none without it. */
    backlinks?: Record<string, BacklinksAnswer>
    /** A page's tags, by its id; none without it. */
    tags?: Record<string, TagRef[]>
    /** The ids of the pages the person starred, in the order they were; none without it. */
    favorites?: string[]
    /** The pages the person opened, newest first; none without it. */
    recent?: { pageId: string; openedAt: string }[]
    /** Whether the person signed in is the administrator; they are without it. */
    isAdmin?: boolean
    /** What `/api/version` answers; version 0.1.0 without an update without it. */
    version?: VersionInfo
    /** What needs the administrator, as the menu reads it (`/api/admin/status`); nothing without it. */
    attention?: Attention[]
    /** The person's other workspaces, after `workspace` in the list; none without it. */
    otherWorkspaces?: OtherWorkspace[]
    /** The open workspace's open invites; none without it. */
    invites?: OpenInvite[]
    /** The open workspace's members; Jos alone, with the role, without it. Removing Jos (leaving) takes it off the list. */
    members?: Member[]
    /** The person's shares on pages of the open workspace, as its tree answers them; none without it. */
    shares?: TreeShare[]
    /** The pages shared with the person in workspaces they are not in (`GET /api/shared`); none without it. */
    shared?: SharedPage[]
    /** The role the server gives for a page by its id, when it is not the workspace's role (a share, run 2.3). */
    pageRoles?: Record<string, Role>
  } = {},
): FakeTree {
  let pages = initial.pages ?? []
  let trash = initial.trash ?? []
  let favorites = [...(initial.favorites ?? [])]
  let recent = [...(initial.recent ?? [])]
  let failure: { status: number; code: string; field?: string } | null = null
  let invites = [...(initial.invites ?? [])]
  let invitesAnswer: Response | null = null
  let nextInvite = 1
  let members = [...(initial.members ?? [memberJos(initial.role ?? 'owner')])]
  let membersAnswer: Response | null = null
  let left = false
  let handedOver = false
  const writes: { method: string; path: string; body: Record<string, unknown> }[] = []
  const searches: string[] = []
  const backlinks = new Map<string, BacklinksAnswer | Response>(
    Object.entries(initial.backlinks ?? {}),
  )
  const backlinkReads: string[] = []
  const others = new Map<
    string,
    { summary: WorkspaceSummary; pages: PageNode[]; shares: TreeShare[] }
  >(
    (initial.otherWorkspaces ?? []).map((other) => [
      other.summary.id,
      { summary: other.summary, pages: other.pages ?? [], shares: other.shares ?? [] },
    ]),
  )
  let shares = [...(initial.shares ?? [])]
  let shared = [...(initial.shared ?? [])]
  let nextWorkspace = 1

  // Tags: who has which (by id), and every tag's current name, so a rename or a reused name agrees everywhere.
  const tagsByPage = new Map<string, Set<string>>(
    Object.entries(initial.tags ?? {}).map(([pageId, tags]) => [
      pageId,
      new Set(tags.map((tag) => tag.id)),
    ]),
  )
  const tagNames = new Map<string, string>(
    Object.values(initial.tags ?? {})
      .flat()
      .map((tag) => [tag.id, tag.name]),
  )
  let nextTagId = 1

  function tagsOf(pageId: string): TagRef[] {
    return [...(tagsByPage.get(pageId) ?? [])]
      .map((id) => ({ id, name: tagNames.get(id) ?? '' }))
      .sort((a, b) => a.name.localeCompare(b.name))
  }

  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const method = init?.method ?? 'GET'
    const path = String(input)

    if (method === 'GET') {
      if (path === '/api/auth/state') {
        return jsonResponse(200, {
          setupRequired: false,
          user: {
            id: 'u1',
            email: 'jos@example.com',
            displayName: 'Jos',
            isAdmin: initial.isAdmin ?? true,
          },
          csrfToken: 'token',
        })
      }
      if (path === '/api/workspaces')
        return jsonResponse(200, [
          ...(left
            ? []
            : [
                {
                  ...workspace,
                  role: handedOver
                    ? ('editor' as const)
                    : initial.role === undefined
                      ? 'owner'
                      : initial.role,
                },
              ]),
          ...[...others.values()].map((other) => other.summary),
        ])
      if (path === `/api/workspaces/${workspace.id}/members`)
        return membersAnswer?.clone() ?? jsonResponse(200, members)
      const ofOther =
        /^\/api\/workspaces\/([^/]+)\/(pages|trash|favorites|recent|tags|members|invites)$/.exec(
          path,
        )
      const other = ofOther ? others.get(ofOther[1]!) : undefined
      if (ofOther && other) {
        return ofOther[2] === 'pages'
          ? jsonResponse(200, { treeVersion: 1, pages: other.pages, shares: other.shares })
          : jsonResponse(200, [])
      }
      if (path === `/api/workspaces/${workspace.id}/invites`)
        return invitesAnswer?.clone() ?? jsonResponse(200, invites)
      if (path === '/api/shared') return jsonResponse(200, shared)
      if (path === '/api/version')
        return jsonResponse(
          200,
          initial.version ?? { version: '0.1.0', development: false, update: null },
        )
      if (path === '/api/admin/status')
        return jsonResponse(200, {
          version: '0.1.0',
          development: false,
          update: null,
          attention: initial.attention ?? [],
        })
      if (path === `/api/workspaces/${workspace.id}/pages`)
        return jsonResponse(200, { treeVersion: 1, pages, shares })
      if (path === `/api/workspaces/${workspace.id}/trash`) return jsonResponse(200, trash)
      if (path === `/api/workspaces/${workspace.id}/favorites`) return jsonResponse(200, favorites)
      if (path === `/api/workspaces/${workspace.id}/recent`) return jsonResponse(200, recent)
      const searchPath = `/api/workspaces/${workspace.id}/search?q=`
      if (path.startsWith(searchPath) && initial.search) {
        const query = decodeURIComponent(path.slice(searchPath.length))
        searches.push(query)
        const answer = await initial.search(query, init?.signal ?? undefined)
        if (init?.signal?.aborted) throw new DOMException('Aborted', 'AbortError')
        return answer instanceof Response ? answer : jsonResponse(200, answer)
      }
      const linked = /^\/api\/pages\/([^/]+)\/backlinks$/.exec(path)
      if (linked) {
        backlinkReads.push(decodeURIComponent(linked[1]!))
        const answer = backlinks.get(decodeURIComponent(linked[1]!)) ?? { items: [], more: false }
        return answer instanceof Response ? answer.clone() : jsonResponse(200, answer)
      }
      const single = /^\/api\/pages\/(.+)$/.exec(path)
      if (single) {
        const elsewhere = [...others.values()].find((o) => o.pages.some((p) => p.id === single[1]))
        if (elsewhere) {
          return jsonResponse(200, {
            page: elsewhere.pages.find((p) => p.id === single[1]),
            inTrash: false,
            workspaceId: elsewhere.summary.id,
            tags: [],
            role:
              initial.pageRoles?.[single[1]!] ??
              elsewhere.summary.role ??
              elsewhere.shares.find((s) => s.pageId === single[1])?.role ??
              'viewer',
          })
        }
        const page = [...pages, ...trash].find((p) => p.id === single[1])
        return page
          ? jsonResponse(200, {
              page,
              inTrash:
                trash.some((p) => p.id === page.id) || (initial.hidden ?? []).includes(page.id),
              workspaceId: workspace.id,
              tags: tagsOf(page.id),
              role:
                initial.pageRoles?.[page.id] ??
                (initial.role === undefined ? 'owner' : (initial.role ?? 'viewer')),
            })
          : jsonResponse(404, { code: 'not_found' })
      }
      if (path === `/api/workspaces/${workspace.id}/export/check`) {
        return initial.exportCheck?.() ?? new Response(null, { status: 204 })
      }
      if (path === `/api/workspaces/${workspace.id}/tags`) {
        const counts = new Map<string, number>()
        for (const page of pages) {
          for (const id of tagsByPage.get(page.id) ?? []) counts.set(id, (counts.get(id) ?? 0) + 1)
        }
        const list: WorkspaceTag[] = [...counts]
          .map(([id, pageCount]) => ({ id, name: tagNames.get(id) ?? '', pageCount }))
          .sort((a, b) => a.name.localeCompare(b.name))
        return jsonResponse(200, list)
      }
      const tagPages = /^\/api\/workspaces\/[^/]+\/tags\/([^/]+)\/pages$/.exec(path)
      if (tagPages) {
        const tagId = decodeURIComponent(tagPages[1]!)
        if (!tagNames.has(tagId)) return jsonResponse(404, { code: 'not_found' })
        const items = pages
          .filter((page) => (tagsByPage.get(page.id) ?? new Set()).has(tagId))
          .map((page) => ({
            id: page.id,
            title: page.title,
            parentTitle: page.parentId
              ? (pages.find((p) => p.id === page.parentId)?.title ?? null)
              : null,
          }))
          .sort((a, b) => a.title.localeCompare(b.title))
        const answer: TagPagesResponse = { tagName: tagNames.get(tagId) ?? '', items, more: false }
        return jsonResponse(200, answer)
      }
      // The share dialog's links (run 2.4): none, unless a test answers them itself.
      if (/^\/api\/pages\/[^/]+\/links$/.test(path)) return jsonResponse(200, [])
      throw new Error(`Unexpected read: ${path}`)
    }

    const body = init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : {}
    writes.push({ method, path, body })
    if (failure) {
      const { status, code, field } = failure
      failure = null
      return jsonResponse(status, field ? { code, field } : { code })
    }

    if (path === `/api/workspaces/${workspace.id}/invites` && method === 'POST') {
      const id = `i${nextInvite++}`
      const email = String(body.email ?? '')
        .trim()
        .toLowerCase()
      const expiresAt = '2026-12-19T10:00:00Z'
      invites = [
        ...invites.filter((invite) => invite.email !== email),
        {
          id,
          email,
          role: body.role === 'viewer' ? 'viewer' : 'editor',
          createdAt: '2026-12-12T10:00:00Z',
          expiresAt,
          invitedBy: 'Jos',
          counts: true,
        },
      ]
      return jsonResponse(200, { id, link: `http://inkpact:8080/invite#token-${id}`, expiresAt })
    }
    const revoked = /^\/api\/workspaces\/[^/]+\/invites\/([^/]+)$/.exec(path)
    if (revoked && method === 'DELETE') {
      const id = decodeURIComponent(revoked[1]!)
      if (!invites.some((invite) => invite.id === id))
        return jsonResponse(404, { code: 'invite_not_found' })
      invites = invites.filter((invite) => invite.id !== id)
      return new Response(null, { status: 204 })
    }

    const member = /^\/api\/workspaces\/[^/]+\/members\/([^/]+)$/.exec(path)
    if (member) {
      const id = decodeURIComponent(member[1]!)
      const found = members.find((item) => item.userId === id)
      if (!found) return jsonResponse(404, { code: 'member_not_found' })
      if (method === 'PATCH') {
        members = members.map((item) =>
          item.userId === id ? { ...item, role: body.role as Member['role'] } : item,
        )
      } else if (method === 'DELETE') {
        members = members.filter((item) => item.userId !== id)
        if (id === 'u1') left = true
      }
      return new Response(null, { status: 204 })
    }

    if (path === '/api/workspaces' && method === 'POST') {
      const summary: WorkspaceSummary = {
        id: `new-w${nextWorkspace++}`,
        name: String(body.name ?? '').trim(),
        role: 'owner',
        createdAt: '2026-12-01T00:00:00Z',
      }
      others.set(summary.id, { summary, pages: [], shares: [] })
      return jsonResponse(201, summary)
    }
    // Handing over (run 2.9c): the member becomes the owner, and Jos an editor, in the list of workspaces too.
    if (path === `/api/workspaces/${workspace.id}/owner` && method === 'POST') {
      if (!members.some((item) => item.userId === body.userId))
        return jsonResponse(404, { code: 'member_not_found' })
      members = members.map((item) => ({
        ...item,
        role: item.userId === body.userId ? 'owner' : item.you ? 'editor' : item.role,
      }))
      handedOver = true
      return new Response(null, { status: 204 })
    }
    if (path === `/api/workspaces/${workspace.id}` && method === 'DELETE') {
      if (body.name !== workspace.name)
        return jsonResponse(400, { code: 'workspace_name_wrong', field: 'name' })
      left = true
      return new Response(null, { status: 204 })
    }
    const renamed = /^\/api\/workspaces\/([^/]+)$/.exec(path)
    if (renamed && method === 'PATCH') {
      const id = decodeURIComponent(renamed[1]!)
      const name = String(body.name ?? '').trim()
      if (id === workspace.id) return jsonResponse(200, { ...workspace, name })
      const known = others.get(id)
      if (!known) return jsonResponse(404, { code: 'not_found' })
      known.summary = { ...known.summary, name }
      return jsonResponse(200, known.summary)
    }

    const leaving = /^\/api\/pages\/([^/]+)\/shares\/([^/]+)$/.exec(path)
    if (leaving && method === 'DELETE') {
      const known = shared.some((item) => item.shareId === decodeURIComponent(leaving[2]!))
      shared = shared.filter((item) => item.shareId !== decodeURIComponent(leaving[2]!))
      return known
        ? new Response(null, { status: 204 })
        : jsonResponse(404, { code: 'share_not_found' })
    }

    const favoriteOf = /^\/api\/pages\/([^/]+)\/favorite$/.exec(path)
    if (favoriteOf) {
      const pageId = decodeURIComponent(favoriteOf[1]!)
      favorites = favorites.filter((id) => id !== pageId)
      if (method === 'PUT') favorites.push(pageId)
      return new Response(null, { status: 204 })
    }
    // The bell (run 2.6): taken, and the tree read next says so, as the server's tree is read for the one who asks.
    const bellOf = /^\/api\/pages\/([^/]+)\/reminder$/.exec(path)
    if (bellOf) {
      const pageId = decodeURIComponent(bellOf[1]!)
      pages = pages.map((p) => {
        if (p.id !== pageId) return p
        const next: PageNode = { ...p }
        delete next.reminder
        return method === 'PUT' ? { ...next, reminder: true } : next
      })
      return new Response(null, { status: 204 })
    }
    const visited = /^\/api\/pages\/([^/]+)\/visit$/.exec(path)
    if (visited) {
      const pageId = decodeURIComponent(visited[1]!)
      recent = [
        { pageId, openedAt: new Date().toISOString() },
        ...recent.filter((r) => r.pageId !== pageId),
      ]
      return new Response(null, { status: 204 })
    }

    // Deleting for good (run 2.9b): the trash is read again after it, so what went is not in it any more.
    if (method === 'DELETE') {
      const all = path === `/api/workspaces/${workspace.id}/trash`
      const one = /^\/api\/pages\/([^/]+)$/.exec(path)
      if (all || one) {
        const going = all ? trash : trash.filter((p) => p.id === decodeURIComponent(one![1]!))
        if (one && going.length === 0) return jsonResponse(409, { code: 'page_not_in_trash' })
        trash = trash.filter((p) => !going.includes(p))
        return jsonResponse(200, {
          deleted: going.reduce((sum, p) => sum + 1 + (p.pagesBelow ?? 0), 0),
        })
      }
    }

    const pageTags = /^\/api\/pages\/([^/]+)\/tags$/.exec(path)
    if (pageTags) {
      const pageId = decodeURIComponent(pageTags[1]!)
      const set = tagsByPage.get(pageId) ?? new Set<string>()
      for (const id of (body.remove as string[] | undefined) ?? []) set.delete(id)
      for (const name of (body.add as string[] | undefined) ?? []) {
        const existing = [...tagNames].find(([, n]) => n.toLowerCase() === name.toLowerCase())
        const id = existing?.[0] ?? `t${nextTagId++}`
        if (!existing) tagNames.set(id, name)
        set.add(id)
      }
      tagsByPage.set(pageId, set)
      return jsonResponse(200, tagsOf(pageId))
    }

    const renameTag = /^\/api\/workspaces\/[^/]+\/tags\/([^/]+)$/.exec(path)
    if (renameTag && method === 'PATCH') {
      const tagId = decodeURIComponent(renameTag[1]!)
      if (!tagNames.has(tagId)) return jsonResponse(404, { code: 'not_found' })
      tagNames.set(tagId, String(body.name ?? ''))
      return jsonResponse(200, { id: tagId, name: tagNames.get(tagId) })
    }

    const target = /^\/api\/pages\/([^/]+)/.exec(path)?.[1]
    const page = pages.find((p) => p.id === target) ??
      trash.find((p) => p.id === target) ?? {
        // A page the client gave an id to has that id.
        id: typeof body.id === 'string' ? body.id : 'new',
        parentId: null,
        title: String(body.title ?? ''),
        sortKey: 'a0',
        version: 1,
        updatedAt: '',
      }
    // An icon (issue 54) is in the tree from now on, as the server's own tree has it.
    if (path.endsWith('/icon')) {
      const icon = body.icon === null ? undefined : String(body.icon)
      const next = { ...page, icon, version: page.version + 1 }
      pages = pages.map((p) => (p.id === page.id ? next : p))
      return jsonResponse(200, { page: next, conflict: false })
    }
    // A change to the to-do fields (run 2.5) answers them as the server would, and leaves the version.
    const todo = path.endsWith('/todo')
    const change: PageChange = {
      page: todo
        ? withTodoFields(page, body, '2026-12-18T10:00:00.000Z')
        : { ...page, version: page.version + 1 },
      conflict: false,
      ...(path.endsWith('/restore') ? { restoredTo: initial.restoredTo ?? 'original' } : {}),
    }
    // The tree has a tick from then on, as the list goes by it.
    if (todo) pages = pages.map((each) => (each.id === change.page.id ? change.page : each))
    return jsonResponse(path.endsWith('/pages') ? 201 : 200, change)
  })

  vi.stubGlobal('fetch', fetchMock)
  return {
    fetch: fetchMock,
    searches: () => searches,
    writes: () => writes,
    setPages: (next) => {
      pages = next
    },
    setTrash: (next) => {
      trash = next
    },
    setBacklinks: (pageId, answer) => {
      backlinks.set(pageId, answer)
    },
    backlinkReads: () => backlinkReads,
    setFavorites: (ids) => {
      favorites = [...ids]
    },
    setRecent: (items) => {
      recent = [...items]
    },
    favorites: () => favorites,
    failNext: (status, code, field) => {
      failure = { status, code, field }
    },
    invites: () => invites,
    setInvites: (answer) => {
      if (answer instanceof Response) invitesAnswer = answer
      else {
        invites = [...answer]
        invitesAnswer = null
      }
    },
    setShared: (items) => {
      shared = [...items]
    },
    setShares: (next) => {
      shares = [...next]
    },
    members: () => members,
    setMembers: (answer) => {
      if (answer instanceof Response) membersAnswer = answer
      else {
        members = [...answer]
        membersAnswer = null
      }
    },
  }
}
