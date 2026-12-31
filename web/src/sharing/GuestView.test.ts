import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import * as Y from 'yjs'
import { applyFirstParagraph, FIELD } from '../editor/firstParagraph'
import { FakeSyncHub } from '../testing/fakeSyncHub'
import { jsonResponse, mountAt, signedOut, state, stubApi, type Route } from '../testing/helpers'
import type { GuestPage, GuestTree } from './guest'
import GuestView from './GuestView.vue'

const LINK = '5b7e2c1a-0000-4000-8000-0000000000aa'
const ROOT = '0a1b2c3d-0000-4000-8000-000000000001'
const CHILD = '0a1b2c3d-0000-4000-8000-000000000002'
const GRANDCHILD = '0a1b2c3d-0000-4000-8000-000000000003'
const NEW = '0a1b2c3d-0000-4000-8000-000000000004'

let hub: FakeSyncHub
let wrapper: VueWrapper | null = null
let fetched: ReturnType<typeof stubApi> | null = null
/** The paths the view asked for, in order. */
const stubbedReads = () => (fetched?.mock.calls ?? []).map(([path]) => String(path))

beforeEach(() => {
  localStorage.clear()
  hub = new FakeSyncHub()
  vi.stubGlobal('WebSocket', function () {
    return hub.createSocket()
  })
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

const page = (id: string, parentId: string | null, title: string): GuestPage => ({
  id,
  parentId,
  title,
  sortKey: 'a',
  updatedAt: '2026-12-01T10:00:00Z',
})
const notebook: GuestTree = {
  role: 'editor',
  pages: [
    page(ROOT, null, 'Groceries'),
    page(CHILD, ROOT, 'Dairy'),
    page(GRANDCHILD, CHILD, 'Milk'),
  ],
}

/** The link's tree, answered by each of `answers` in turn (the last one again after that). */
function treeRoute(...answers: (() => Response)[]): Route {
  return {
    method: 'GET',
    path: `/api/links/${LINK}/tree`,
    respond: () => (answers.length > 1 ? answers.shift()! : answers[0]!)(),
  }
}
const answer = (status: number, body?: unknown) => () => jsonResponse(status, body)

function text(value: string): Uint8Array {
  const doc = new Y.Doc()
  applyFirstParagraph(doc)
  const paragraph = doc.getXmlFragment(FIELD).get(0) as Y.XmlElement
  ;(paragraph.get(0) as Y.XmlText).insert(0, value)
  return Y.encodeStateAsUpdate(doc)
}

/** The first paragraph, then a paragraph with a link to a page. */
function linkTo(pageId: string, label: string): Uint8Array {
  const doc = new Y.Doc()
  applyFirstParagraph(doc)
  const paragraph = new Y.XmlElement('paragraph')
  const linked = new Y.XmlText()
  paragraph.insert(0, [linked])
  doc.getXmlFragment(FIELD).push([paragraph])
  linked.insert(0, label, { link: { href: `/p/${pageId}` } })
  return Y.encodeStateAsUpdate(doc)
}

async function show(path: string, routes: Route[], locale: 'en' | 'nl' = 'en') {
  const fetchMock = stubApi([state(signedOut), ...routes])
  fetched = fetchMock
  const mounted = await mountAt(GuestView, path, locale, { attach: true })
  wrapper = mounted.wrapper
  await flushPromises()
  return { ...mounted, fetchMock }
}

const root = () => document.querySelector<HTMLElement>('.ProseMirror')

describe('The guest view', () => {
  it('shows the link’s page with its title, the pages in the link and the text', async () => {
    hub.store(ROOT, text('Buy milk'))
    await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(200, notebook))])

    expect(wrapper!.find('[data-testid="guest-title"]').text()).toBe('Groceries')
    expect(wrapper!.find('[data-testid="guest-role"]').text()).toBe(
      'You can edit this page with the link.',
    )
    const tree = wrapper!.find('nav')
    expect(tree.attributes('aria-label')).toBe('Pages in this link')
    expect(tree.findAll('[data-testid="guest-tree-page"]').map((link) => link.text())).toEqual([
      'Groceries',
      'Dairy',
      'Milk',
    ])
    expect(tree.find('[aria-current="page"]').text()).toBe('Groceries')
    expect(root()?.textContent).toBe('Buy milk')
    expect(root()?.getAttribute('contenteditable')).toBe('true')
  })

  it('shows a folder by its name and the list of what is in it, without a text or an editor (run 2.10c)', async () => {
    const asFolder = (tree: GuestTree): GuestTree => ({
      ...tree,
      pages: tree.pages.map((each) => (each.id === ROOT ? { ...each, kind: 'folder' } : each)),
    })
    await show(`/s/${LINK}`, [treeRoute(answer(200, asFolder(notebook)))])

    expect(wrapper!.find('[data-testid="guest-title"]').text()).toBe('Groceries')
    expect(wrapper!.find('[data-testid="guest-folder"]').text()).toBe(
      'This is a folder. Choose a page from the list.',
    )
    expect(wrapper!.findAll('[data-testid="guest-tree-page"]')).toHaveLength(3)
    expect(root()).toBeFalsy()
    // It is not asked for on the socket, which would refuse it.
    expect(wrapper!.find('[data-testid="guest-role"]').exists()).toBe(false)
  })

  it('says that a folder is empty (run 2.10c)', async () => {
    const alone: GuestTree = {
      role: 'viewer',
      pages: [{ ...page(ROOT, null, 'Empty'), kind: 'folder' }],
    }
    await show(`/s/${LINK}`, [treeRoute(answer(200, alone))])
    expect(wrapper!.find('[data-testid="guest-folder"]').text()).toBe('This folder is empty.')
  })

  it('shows none of the app around it', async () => {
    await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(200, notebook))])

    for (const testId of ['sidebar', 'page-share', 'search', 'history', 'backlinks', 'page-tags'])
      expect(wrapper!.find(`[data-testid="${testId}"]`).exists(), testId).toBe(false)
  })

  it('opens the link’s own page when the address names none', async () => {
    await show(`/s/${LINK}`, [treeRoute(answer(200, notebook))])
    expect(wrapper!.find('[data-testid="guest-title"]').text()).toBe('Groceries')
  })

  it('goes to another page of the link from the tree, and puts the focus on its title', async () => {
    const { router } = await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(200, notebook))])

    await router.push(`/s/${LINK}/${GRANDCHILD}`)
    await flushPromises()

    expect(wrapper!.find('[data-testid="guest-title"]').text()).toBe('Milk')
    expect(document.activeElement?.getAttribute('data-testid')).toBe('guest-title')
  })

  it('lets a view link read and never type, and has no tree for a page with nothing below it', async () => {
    await show(`/s/${LINK}/${ROOT}`, [
      treeRoute(answer(200, { role: 'viewer', pages: [page(ROOT, null, 'Recipe')] })),
    ])

    expect(wrapper!.find('[data-testid="guest-role"]').text()).toBe(
      'You can read this page with the link.',
    )
    expect(root()?.getAttribute('contenteditable')).toBe('false')
    expect(wrapper!.find('nav').exists()).toBe(false)
  })

  it('says when an edit link cannot type because it is not connected', async () => {
    hub.accepting = false
    await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(200, notebook))])

    expect(wrapper!.find('[data-testid="guest-offline"]').text()).toContain('Not connected')
    expect(root()?.getAttribute('contenteditable')).toBe('false')
  })

  it('says a page is not part of the link when it is not in the tree', async () => {
    await show(`/s/${LINK}/0a1b2c3d-0000-4000-8000-0000000000ff`, [
      treeRoute(answer(200, notebook)),
    ])

    expect(wrapper!.find('[data-testid="guest-not-in-link"] h1').text()).toBe(
      'This page is not part of the link',
    )
    expect(wrapper!.find('nav').exists()).toBe(true)
    expect(root()).toBeNull()
  })

  it('says the link no longer works when its session is refused', async () => {
    await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(401, { code: 'link_session_invalid' }))])

    expect(wrapper!.find('[data-testid="guest-ended"] h1').text()).toBe('This link no longer works')
  })

  it('closes the page and says so when the server ends the link while it is open', async () => {
    hub.store(ROOT, text('Buy milk'))
    await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(200, notebook))])
    expect(root()).not.toBeNull()

    hub.current.serverClose(4401, 'session_ended')
    await flushPromises()

    expect(wrapper!.find('[data-testid="guest-ended"]').exists()).toBe(true)
    expect(root()).toBeNull()
  })

  it('reads the link again when the server ends a page, and closes it when the link is gone', async () => {
    hub.store(ROOT, text('Buy milk'))
    const { fetchMock } = await show(`/s/${LINK}/${ROOT}`, [
      treeRoute(answer(200, notebook), answer(404, { code: 'not_found' })),
    ])

    // The page went to the trash: the server ends it on the socket.
    hub.missing.add(ROOT)
    hub.current.serverClose(1006)
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="guest-ended"]').exists()).toBe(true))
    const reads = fetchMock.mock.calls.filter(([path]) => String(path).endsWith('/tree'))
    expect(reads).toHaveLength(2)
  })

  it('asks nothing for an address that is not a link', async () => {
    const { fetchMock } = await show('/s/not-a-link', [])

    expect(wrapper!.find('[data-testid="guest-ended"]').exists()).toBe(true)
    expect(fetchMock.mock.calls.map(([path]) => String(path))).not.toContainEqual(
      expect.stringContaining('/api/links/'),
    )
  })

  it('offers to read the link again when the server could not answer', async () => {
    await show(`/s/${LINK}/${ROOT}`, [
      treeRoute(answer(500, { code: 'server_error' }), answer(200, notebook)),
    ])
    expect(wrapper!.find('[data-testid="guest-failure"]').exists()).toBe(true)

    await wrapper!.find('[data-testid="guest-failure"] button').trigger('click')
    await flushPromises()
    expect(wrapper!.find('[data-testid="guest-title"]').text()).toBe('Groceries')
  })

  it('speaks Dutch', async () => {
    await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(200, notebook))], 'nl')

    expect(wrapper!.find('[data-testid="guest-role"]').text()).toBe(
      'Met deze link mag je deze pagina bewerken.',
    )
    expect(wrapper!.find('nav').attributes('aria-label')).toBe('Pagina’s in deze link')
  })

  it('keeps the page when a read in the background fails, as when the signal drops for a moment', async () => {
    hub.store(ROOT, text('Buy milk'))
    await show(`/s/${LINK}/${ROOT}`, [
      treeRoute(answer(200, notebook), answer(503, { code: 'server_error' })),
    ])

    // The socket keeps failing: the link is read again, and that read fails too.
    hub.refusing = true
    hub.current.serverClose(1006)
    await vi.waitFor(
      () =>
        expect(
          stubbedReads().filter((path) => path.endsWith('/tree')).length,
        ).toBeGreaterThanOrEqual(2),
      { timeout: 5000 },
    )
    await flushPromises()

    expect(wrapper!.find('[data-testid="guest-failure"]').exists()).toBe(false)
    expect(wrapper!.find('[data-testid="guest-title"]').text()).toBe('Groceries')
    expect(root()?.textContent).toBe('Buy milk')
  })

  it('says the page cannot connect when the link works but its socket keeps being refused', async () => {
    await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(200, notebook))])

    hub.refusing = true
    hub.current.serverClose(1006)
    await vi.waitFor(
      () =>
        expect(wrapper!.find('[data-testid="guest-offline"]').text()).toContain(
          'If this link is open in several tabs',
        ),
      { timeout: 5000 },
    )

    hub.refusing = false
    await vi.waitFor(
      () => expect(wrapper!.find('[data-testid="guest-offline"]').exists()).toBe(false),
      { timeout: 5000 },
    )
  })

  it('reads the link again when the socket comes back, for what changed meanwhile', async () => {
    const later: GuestTree = { ...notebook, pages: [...notebook.pages, page(NEW, ROOT, 'Bread')] }
    await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(200, notebook), answer(200, later))])

    hub.current.serverClose(1006)
    await vi.waitFor(
      () =>
        expect(wrapper!.findAll('[data-testid="guest-tree-page"]').map((p) => p.text())).toContain(
          'Bread',
        ),
      { timeout: 5000 },
    )
  })

  it('shows the icons of the pages in the link: at the title, in the list and before a link in the text', async () => {
    hub.store(ROOT, linkTo(CHILD, 'the dairy'))
    const pages = notebook.pages.map((item) => ({
      ...item,
      ...(item.id === ROOT ? { icon: '🛒' } : item.id === CHILD ? { icon: '🥛' } : {}),
    }))
    await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(200, { ...notebook, pages }))])

    expect(wrapper!.get('[data-testid="guest-title"] [data-testid="page-icon"]').text()).toBe('🛒')
    expect(
      wrapper!
        .findAll('[data-testid="guest-tree-page"]')
        .map((item) => item.find('[data-testid="page-icon"]').exists()),
    ).toEqual([true, true, false])
    await vi.waitFor(() =>
      expect(root()?.querySelector('[data-link-icon]')?.textContent).toBe('🥛'),
    )
  })

  it('looks for a page a link points to that was made after the link was read, once', async () => {
    hub.store(ROOT, linkTo(NEW, 'Bread'))
    const later: GuestTree = { ...notebook, pages: [...notebook.pages, page(NEW, ROOT, 'Bread')] }
    await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(200, notebook), answer(200, later))])

    await vi.waitFor(() => expect(root()?.querySelector('[data-broken-link]')).toBeNull())
    expect(stubbedReads().filter((path) => path.endsWith('/tree'))).toHaveLength(2)
    expect(wrapper!.findAll('[data-testid="guest-tree-page"]').map((p) => p.text())).toContain(
      'Bread',
    )
  })

  it('asks only once about a page a link points to that is not in the link', async () => {
    hub.store(ROOT, linkTo(NEW, 'Private'))
    await show(`/s/${LINK}/${ROOT}`, [treeRoute(answer(200, notebook))])

    await flushPromises()
    expect(root()?.querySelector('[data-broken-link="unavailable"]')).not.toBeNull()
    expect(stubbedReads().filter((path) => path.endsWith('/tree'))).toHaveLength(2)
  })
})
