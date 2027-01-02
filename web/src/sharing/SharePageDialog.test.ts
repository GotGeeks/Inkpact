import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { createAppI18n } from '../i18n'
import { useAuthStore } from '../stores/auth'
import { useSharedStore } from '../stores/shared'
import { useTreeStore } from '../stores/tree'
import { jsonResponse } from '../testing/helpers'
import { fakeTree, outline } from '../testing/treeFixtures'
import type { PageShare } from './shares'
import SharePageDialog from './SharePageDialog.vue'

let wrapper: VueWrapper | null = null

beforeEach(() => localStorage.clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.unstubAllGlobals()
  document.body.innerHTML = ''
})

const share = (over: Partial<PageShare> = {}): PageShare => ({
  id: 's1',
  pageId: 'Notes',
  inherited: false,
  userId: 'u2',
  displayName: 'Anna',
  email: 'anna@example.com',
  role: 'viewer',
  sharedBy: 'Jos',
  createdAt: '2026-12-01T10:00:00Z',
  counts: true,
  ...over,
})

/** A server for one page's shares, in front of the tree's: what a write does shows in the next read. */
function sharesServer(initial: PageShare[], accounts: Record<string, string> = {}) {
  let shares = [...initial]
  const calls: string[] = []
  const tree = fakeTree({ pages: outline(['Notebook', '  Notes']) })
  const treeFetch = tree.fetch.getMockImplementation()!
  const failures: Response[] = []
  const holds: Promise<void>[] = []
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input)
    const method = init?.method ?? 'GET'
    const match = /^\/api\/pages\/([^/]+)\/shares(?:\/([^/]+))?$/.exec(path)
    if (!match) return treeFetch(input, init)
    calls.push(`${method} ${path}${init?.body ? ' ' + String(init.body) : ''}`)
    const failed = method === 'GET' ? undefined : failures.shift()
    if (failed) return failed
    if (method === 'GET') {
      // What the server held when it was asked; a held answer arrives later, as a slow one does.
      const snapshot = shares.map((s) => ({ ...s }))
      const hold = holds.shift()
      if (hold) await hold
      return jsonResponse(200, snapshot)
    }
    if (method === 'DELETE') {
      const known = shares.some((s) => s.id === match[2])
      shares = shares.filter((s) => s.id !== match[2])
      return known
        ? new Response(null, { status: 204 })
        : jsonResponse(404, { code: 'share_not_found' })
    }
    const body = JSON.parse(String(init?.body)) as { email: string; role: 'editor' | 'viewer' }
    const existing = shares.find((s) => s.email === body.email)
    if (existing) {
      Object.assign(existing, { role: body.role, counts: true })
      return jsonResponse(200, existing)
    }
    const name = accounts[body.email]
    if (!name) return jsonResponse(404, { code: 'share_no_account', field: 'email' })
    const made = share({
      id: `s${shares.length + 1}`,
      displayName: name,
      email: body.email,
      role: body.role,
    })
    shares.push(made)
    return jsonResponse(201, made)
  })
  vi.stubGlobal('fetch', fetchMock)
  return {
    /** The next read is answered only when the returned function is called. */
    holdNextRead: () => {
      let release!: () => void
      holds.push(new Promise<void>((resolve) => (release = resolve)))
      return () => release()
    },
    calls,
    failNextWith: (response: Response) => failures.push(response),
    shares: () => shares,
  }
}

async function open(pageId: string | null = 'Notes', locale: 'en' | 'nl' = 'en') {
  const pinia = createPinia()
  setActivePinia(pinia)
  await useAuthStore().load()
  await useTreeStore().init()
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/p/:pageId', name: 'page', component: { template: '<div />' } },
    ],
  })
  await router.push('/')
  wrapper = mount(SharePageDialog, {
    props: { pageId },
    global: { plugins: [pinia, router, createAppI18n(locale)] },
    attachTo: document.body,
  })
  await flushPromises()
  return router
}

const body = () => document.body
const rows = () => [...body().querySelectorAll<HTMLElement>('[data-testid="share-row"]')]
const rowOf = (name: string) => rows().find((row) => row.textContent?.includes(name))!
const byTestId = (root: ParentNode, id: string) =>
  root.querySelector<HTMLElement>(`[data-testid="${id}"]`)!
const status = () => byTestId(body(), 'share-done').textContent?.trim()

async function type(email: string) {
  const input = body().querySelector<HTMLInputElement>('#share-address')!
  input.value = email
  input.dispatchEvent(new Event('input'))
  await flushPromises()
}
async function submit() {
  byTestId(body(), 'share-add').click()
  await flushPromises()
}
async function chooseRole(name: string, role: string) {
  const trigger = byTestId(rowOf(name), 'share-role')
  trigger.focus()
  trigger.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }))
  await flushPromises()
  const items = [...body().querySelectorAll<HTMLElement>('[role="menuitemradio"]')]
  items.find((item) => item.textContent?.trim() === role)!.click()
  await flushPromises()
}

describe('SharePageDialog', () => {
  it('asks for nothing while it is closed, and reads the shares when a page opens it', async () => {
    const server = sharesServer([share()])
    await open(null)
    expect(server.calls).toEqual([])

    await wrapper!.setProps({ pageId: 'Notes' })
    await flushPromises()

    expect(server.calls).toEqual(['GET /api/pages/Notes/shares'])
    expect(body().textContent).toContain('Share “Notes”')
    expect(rowOf('Anna').textContent).toContain('anna@example.com')
    expect(rowOf('Anna').textContent).toContain('Can view')
  })

  it('says when nobody has the page yet', async () => {
    sharesServer([])
    await open()
    expect(body().textContent).toContain('Not shared with anyone yet.')
  })

  it('shows a share from a page above with where it comes from, and no way to change it here', async () => {
    sharesServer([
      share({
        id: 's9',
        pageId: 'Notebook',
        inherited: true,
        displayName: 'Bram',
        email: 'bram@example.com',
      }),
    ])
    const router = await open()

    const row = rowOf('Bram')
    expect(row.textContent).toContain('From “Notebook”')
    expect(row.querySelector('[data-testid="share-role"]')).toBeNull()
    expect(row.querySelector('[data-testid="share-remove"]')).toBeNull()

    byTestId(row, 'share-parent-link').click()
    await flushPromises()
    expect(router.currentRoute.value.fullPath).toBe('/p/Notebook')
    expect(wrapper!.emitted('close')).toHaveLength(1)
  })

  it('marks a share that stopped counting, and makes it active by sharing again with the same role', async () => {
    const server = sharesServer([share({ counts: false, role: 'editor' })])
    await open()
    expect(byTestId(rowOf('Anna'), 'share-inactive').textContent).toContain('Not active')

    byTestId(rowOf('Anna'), 'share-activate').click()
    await flushPromises()

    expect(server.calls).toContain(
      'POST /api/pages/Notes/shares {"email":"anna@example.com","role":"editor"}',
    )
    expect(status()).toBe('Anna has access again.')
    expect(rowOf('Anna').querySelector('[data-testid="share-inactive"]')).toBeNull()
  })

  it('adds a person by address, viewer unless chosen, and reads the list again', async () => {
    const server = sharesServer([], { 'bram@example.com': 'Bram' })
    await open()

    await type('  bram@example.com ')
    await submit()

    expect(server.calls).toEqual([
      'GET /api/pages/Notes/shares',
      'POST /api/pages/Notes/shares {"email":"bram@example.com","role":"viewer"}',
      'GET /api/pages/Notes/shares',
    ])
    expect(status()).toBe('Shared with Bram.')
    expect(rowOf('Bram').textContent).toContain('Can view')
    expect(body().querySelector<HTMLInputElement>('#share-address')!.value).toBe('')
  })

  it('adds an editor when that is chosen', async () => {
    const server = sharesServer([], { 'bram@example.com': 'Bram' })
    await open()

    await type('bram@example.com')
    body().querySelector<HTMLInputElement>('input[value="editor"]')!.click()
    await flushPromises()
    await submit()

    expect(server.calls[1]).toContain('"role":"editor"')
    expect(rowOf('Bram').textContent).toContain('Can edit')
  })

  it('changes a role by sharing again with the same address', async () => {
    const server = sharesServer([share()])
    await open()

    await chooseRole('Anna', 'Can edit')

    expect(server.calls).toContain(
      'POST /api/pages/Notes/shares {"email":"anna@example.com","role":"editor"}',
    )
    expect(status()).toBe('Anna can edit now.')
    expect(rowOf('Anna').textContent).toContain('Can edit')
  })

  it('does nothing when the role chosen is the one it has', async () => {
    const server = sharesServer([share()])
    await open()

    await chooseRole('Anna', 'Can view')

    expect(server.calls).toEqual(['GET /api/pages/Notes/shares'])
  })

  it('removes a share only after the question, and says it is done', async () => {
    const server = sharesServer([
      share(),
      share({ id: 's2', displayName: 'Bram', email: 'bram@example.com' }),
    ])
    await open()

    byTestId(rowOf('Anna'), 'share-remove').click()
    await flushPromises()
    expect(rowOf('Anna').textContent).toContain('Remove Anna?')
    expect(server.calls.some((call) => call.startsWith('DELETE'))).toBe(false)

    byTestId(rowOf('Anna'), 'share-confirm-remove').click()
    await flushPromises()

    expect(server.calls.filter((call) => call.startsWith('DELETE'))).toEqual([
      expect.stringMatching(/^DELETE \/api\/pages\/Notes\/shares\/s1/),
    ])
    expect(status()).toBe('Anna no longer has access.')
    expect(rows().map((row) => row.querySelector('p')!.textContent)).toEqual(['Bram'])
    // The row that had the focus is gone: the list's heading has it.
    expect(document.activeElement?.id).toBe('share-people')
  })

  it('leaves the share alone when the question is cancelled', async () => {
    const server = sharesServer([share()])
    await open()

    byTestId(rowOf('Anna'), 'share-remove').click()
    await flushPromises()
    const cancel = [...rowOf('Anna').querySelectorAll('button')].find(
      (b) => b.textContent?.trim() === 'Cancel',
    )!
    cancel.click()
    await flushPromises()

    expect(rowOf('Anna').textContent).not.toContain('Remove Anna?')
    expect(server.calls).toEqual(['GET /api/pages/Notes/shares'])
    expect(document.activeElement?.id).toBe('share-remove-s1')
  })

  it('says a share was already gone when the server does not know it', async () => {
    const server = sharesServer([share()])
    await open()
    byTestId(rowOf('Anna'), 'share-remove').click()
    await flushPromises()
    server.shares().length = 0

    byTestId(rowOf('Anna'), 'share-confirm-remove').click()
    await flushPromises()

    expect(status()).toBe('That share was already gone.')
    expect(rows()).toEqual([])
  })

  describe('errors', () => {
    it.each([
      [
        'share_no_account',
        404,
        'No account has this address. Ask the administrator to invite them.',
      ],
      ['share_self', 400, 'You already have this page. Share it with someone else.'],
      ['email_invalid', 400, 'Enter a valid email address.'],
    ])('puts %s under the address', async (code, status, text) => {
      const server = sharesServer([])
      await open()
      server.failNextWith(jsonResponse(status, { code, field: 'email' }))

      await type('someone@example.com')
      await submit()

      expect(body().querySelector('#share-address-error')?.textContent).toBe(text)
      expect(body().querySelector('#share-address')!.getAttribute('aria-invalid')).toBe('true')
    })

    it('puts a role the server does not accept under the choice', async () => {
      const server = sharesServer([])
      await open()
      server.failNextWith(jsonResponse(400, { code: 'share_role_invalid', field: 'role' }))

      await type('someone@example.com')
      await submit()

      expect(body().querySelector('#share-role-error')?.textContent).toBe(
        'Choose whether they can edit or only view.',
      )
    })

    it('says how many people a page can be shared with', async () => {
      const server = sharesServer([])
      await open()
      server.failNextWith(jsonResponse(409, { code: 'too_many_shares' }))

      await type('someone@example.com')
      await submit()

      expect(body().querySelector('[role="alert"]')?.textContent).toBe(
        'A page can be shared with at most 100 people. Remove a share first.',
      )
    })

    it('says so when a role change is refused, and shows the role the person has', async () => {
      const server = sharesServer([share()])
      await open()
      server.failNextWith(jsonResponse(403, { code: 'forbidden' }))

      await chooseRole('Anna', 'Can edit')

      expect(body().querySelector('[role="alert"]')?.textContent).toContain('not allowed')
      expect(rowOf('Anna').textContent).toContain('Can view')
    })

    it('says so when a share cannot be removed', async () => {
      const server = sharesServer([share()])
      await open()
      byTestId(rowOf('Anna'), 'share-remove').click()
      await flushPromises()
      server.failNextWith(jsonResponse(500, { code: 'unknown' }))

      byTestId(rowOf('Anna'), 'share-confirm-remove').click()
      await flushPromises()

      expect(body().querySelector('[role="alert"]')).not.toBeNull()
      expect(rows()).toHaveLength(1)
    })

    it('offers to read the list again when it cannot be read', async () => {
      const tree = fakeTree({ pages: outline(['Notebook', '  Notes']) })
      const treeFetch = tree.fetch.getMockImplementation()!
      let broken = true
      vi.stubGlobal(
        'fetch',
        vi.fn(async (input: RequestInfo | URL, init?: RequestInit) =>
          String(input).endsWith('/shares')
            ? broken
              ? jsonResponse(500, { code: 'unknown' })
              : jsonResponse(200, [share()])
            : treeFetch(input, init),
        ),
      )
      await open()
      expect(body().textContent).toContain('The people with access could not be read.')

      broken = false
      const retry = [...body().querySelectorAll('button')].find(
        (b) => b.textContent?.trim() === 'Try again',
      )!
      retry.click()
      await flushPromises()

      expect(rowOf('Anna')).toBeDefined()
    })
  })

  it('speaks Dutch', async () => {
    sharesServer([share({ counts: false })])
    await open('Notes', 'nl')

    expect(body().textContent).toContain('“Notes” delen')
    expect(body().textContent).toContain('Niet actief')
    expect(rowOf('Anna').textContent).toContain('Mag lezen')
  })

  it('forgets what it showed when it opens another page', async () => {
    const server = sharesServer([share()])
    await open()
    await type('draft@example.com')

    await wrapper!.setProps({ pageId: 'Notebook' })
    await flushPromises()

    expect(server.calls.at(-1)).toBe('GET /api/pages/Notebook/shares')
    expect(body().querySelector<HTMLInputElement>('#share-address')!.value).toBe('')
  })

  it('shows the newest read, though an older one arrives after it', async () => {
    const server = sharesServer(
      [share(), share({ id: 's2', displayName: 'Bram', email: 'bram@example.com' })],
      { 'cleo@example.com': 'Cleo' },
    )
    await open()

    // Adding Cleo reads the list again, and that read is slow. Meanwhile Anna is removed, and that read is quick.
    const release = server.holdNextRead()
    await type('cleo@example.com')
    await submit()
    byTestId(rowOf('Anna'), 'share-remove').click()
    await flushPromises()
    byTestId(rowOf('Anna'), 'share-confirm-remove').click()
    await flushPromises()
    expect(rows().map((row) => row.querySelector('p')!.textContent)).toEqual(['Bram', 'Cleo'])

    release()
    await flushPromises()

    expect(rows().map((row) => row.querySelector('p')!.textContent)).toEqual(['Bram', 'Cleo'])
  })

  it('does not show what a write on the page before did, when it ends on the next one', async () => {
    const server = sharesServer([share()], { 'bram@example.com': 'Bram' })
    await open()
    await type('bram@example.com')
    let answer!: (response: Response) => void
    const original = globalThis.fetch
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) =>
        init?.method === 'POST'
          ? new Promise<Response>((resolve) => (answer = resolve))
          : original(input, init),
      ),
    )
    await submit()

    await wrapper!.setProps({ pageId: 'Notebook' })
    await flushPromises()
    answer(jsonResponse(201, share({ displayName: 'Bram' })))
    await flushPromises()

    expect(body().querySelector('[data-testid="share-done"]')).toBeNull()
    expect(body().querySelector<HTMLButtonElement>('[data-testid="share-add"]')!.disabled).toBe(
      false,
    )
    expect(server.calls.at(-1)).toBe('GET /api/pages/Notebook/shares')
  })
  it('follows a share that was made or taken away elsewhere, while it is open', async () => {
    const server = sharesServer([share()])
    await open()
    const post = (url: string, init: RequestInit) => fetch(url, init)
    await post('/api/pages/Notes/shares', {
      method: 'POST',
      body: '{"email":"anna@example.com","role":"editor"}',
    })

    useSharedStore().changed()
    await vi.waitFor(() => expect(rowOf('Anna').textContent).toContain('Can edit'))

    await post('/api/pages/Notes/shares/s1', { method: 'DELETE' })
    useSharedStore().changed()
    await vi.waitFor(() => expect(rows()).toHaveLength(0))
    expect(server.shares()).toHaveLength(0)
  })
})
