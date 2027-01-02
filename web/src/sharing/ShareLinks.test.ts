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
import { dateValue, endOfDay, type PageLink } from './links'
import ShareLinks from './ShareLinks.vue'

let wrapper: VueWrapper | null = null

beforeEach(() => localStorage.clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.unstubAllGlobals()
  Reflect.deleteProperty(navigator, 'clipboard')
  document.body.innerHTML = ''
})

const link = (over: Partial<PageLink> = {}): PageLink => ({
  id: 'l1',
  pageId: 'Notes',
  inherited: false,
  role: 'viewer',
  hasPassword: false,
  expiresAt: null,
  createdBy: 'Jos',
  createdAt: '2026-12-01T10:00:00Z',
  counts: true,
  ...over,
})

/** A server for one page's links, in front of the tree's: what a write does shows in the next read. */
function linksServer(initial: PageLink[]) {
  let links = [...initial]
  const calls: string[] = []
  const failures: Response[] = []
  let made = 0
  const tree = fakeTree({ pages: outline(['Notebook', '  Notes']) })
  const treeFetch = tree.fetch.getMockImplementation()!
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input)
      const method = init?.method ?? 'GET'
      const match = /^\/api\/pages\/([^/]+)\/links(?:\/([^/]+))?$/.exec(path)
      if (!match) return treeFetch(input, init)
      calls.push(`${method} ${path}${init?.body ? ' ' + String(init.body) : ''}`)
      const failed = failures.shift()
      if (failed) return failed
      if (method === 'GET') return jsonResponse(200, links)
      if (method === 'DELETE') {
        const known = links.some((l) => l.id === match[2] && !l.inherited)
        links = links.filter((l) => l.id !== match[2])
        return known
          ? new Response(null, { status: 204 })
          : jsonResponse(404, { code: 'link_not_found' })
      }
      const body = JSON.parse(String(init?.body)) as {
        role: 'viewer' | 'editor'
        expiresAt: string | null
        password: string | null
      }
      made++
      const created = link({
        id: `new${made}`,
        role: body.role,
        hasPassword: body.password !== null,
        expiresAt: body.expiresAt,
        createdAt: new Date().toISOString(),
      })
      links = [created, ...links]
      // As the server saw the request behind a proxy that rewrites the host.
      return jsonResponse(201, {
        id: created.id,
        url: `http://inkpact:8080/s#token-${made}`,
        link: created,
      })
    }),
  )
  return {
    calls,
    failNextWith: (response: Response) => failures.push(response),
    links: () => links,
  }
}

async function open(locale: 'en' | 'nl' = 'en') {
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
  wrapper = mount(ShareLinks, {
    props: { pageId: 'Notes' },
    global: { plugins: [pinia, router, createAppI18n(locale)] },
    attachTo: document.body,
  })
  await flushPromises()
  return router
}

const body = () => document.body
const byTestId = (root: ParentNode, id: string) =>
  root.querySelector<HTMLElement>(`[data-testid="${id}"]`)!
const rows = () => [...body().querySelectorAll<HTMLElement>('[data-testid="link-row"]')]
const input = (id: string) => body().querySelector<HTMLInputElement>(`#${id}`)!

async function fill(id: string, value: string) {
  input(id).value = value
  input(id).dispatchEvent(new Event('input'))
  await flushPromises()
}
async function make() {
  byTestId(body(), 'link-make').click()
  await flushPromises()
}
const sent = (calls: string[]) =>
  calls
    .filter((call) => call.startsWith('POST'))
    .map((call) => JSON.parse(call.slice(call.indexOf(' {') + 1)) as Record<string, unknown>)

describe('ShareLinks', () => {
  it('says when the page has no links', async () => {
    const server = linksServer([])
    await open()
    expect(server.calls).toEqual(['GET /api/pages/Notes/links'])
    expect(body().textContent).toContain('There are no links yet.')
  })

  it('lists each link with its role, password, end and maker, and never an address', async () => {
    // A month from now, so that the link has not ended whenever the test runs.
    const ends = new Date(Date.now() + 30 * 24 * 60 * 60 * 1000)
    linksServer([
      link({ id: 'a', role: 'editor', hasPassword: true, expiresAt: ends.toISOString() }),
      link({ id: 'b', createdBy: 'Anna' }),
    ])
    await open()
    const [first, second] = rows()
    expect(first!.textContent).toContain('Can edit')
    expect(first!.textContent).toContain('With a password')
    expect(first!.textContent).toContain(
      `Ends ${new Intl.DateTimeFormat('en', { dateStyle: 'medium' }).format(ends)}`,
    )
    expect(first!.textContent).toContain('Made by Jos on Dec 1, 2026')
    expect(second!.textContent).toContain('Can view')
    expect(second!.textContent).toContain('No password')
    expect(second!.textContent).toContain('No end date')
    expect(second!.textContent).toContain('Made by Anna')
    expect(body().querySelector('[data-testid="link-created"]')).toBeNull()
    expect(body().textContent).not.toContain('/s#')
  })

  it('marks a link that does not work now, and says when one has ended', async () => {
    linksServer([
      link({ id: 'a', counts: false, expiresAt: '2026-01-10T12:00:00Z' }),
      link({ id: 'b', counts: true }),
    ])
    await open()
    const [ended, working] = rows()
    expect(byTestId(ended!, 'link-inactive').textContent).toBe('Not active')
    expect(ended!.textContent).toContain('Ended Jan 10, 2026')
    expect(ended!.textContent).toContain('a folder that this is in is in the trash')
    expect(working!.querySelector('[data-testid="link-inactive"]')).toBeNull()
  })

  it('sends a link on a page above to that page, where it is revoked', async () => {
    linksServer([link({ id: 'up', pageId: 'Notebook', inherited: true })])
    const router = await open()
    const row = rows()[0]!
    expect(row.textContent).toContain('From “Notebook”.')
    expect(row.textContent).toContain('so it is revoked there')
    expect(row.querySelector('[data-testid="link-revoke"]')).toBeNull()
    byTestId(row, 'link-parent-link').click()
    await flushPromises()
    expect(router.currentRoute.value.fullPath).toBe('/p/Notebook')
    expect(wrapper!.emitted('close')).toHaveLength(1)
  })

  it('makes a view-only link without an end or a password unless asked', async () => {
    const server = linksServer([])
    await open()
    await make()
    expect(sent(server.calls)).toEqual([{ role: 'viewer', expiresAt: null, password: null }])
    expect(rows()).toHaveLength(1)
  })

  it('makes an edit link that ends on a chosen day, with a password', async () => {
    const server = linksServer([])
    await open()
    body().querySelector<HTMLInputElement>('input[name="link-role"][value="editor"]')!.click()
    await fill('link-ends', '2027-01-31')
    await fill('link-password', 'a secret phrase')
    await make()
    expect(sent(server.calls)).toEqual([
      { role: 'editor', expiresAt: endOfDay('2027-01-31'), password: 'a secret phrase' },
    ])
    // The fields are empty again for the next link; the role stays.
    expect(input('link-ends').value).toBe('')
    expect(input('link-password').value).toBe('')
    const row = rows()[0]!
    expect(row.textContent).toContain('Can edit')
    expect(row.textContent).toContain('With a password')
  })

  it('offers days from today up to a year ahead', async () => {
    linksServer([])
    await open()
    const today = new Date()
    expect(input('link-ends').type).toBe('date')
    expect(input('link-ends').min).toBe(dateValue(today))
    expect(input('link-ends').max).toBe(
      dateValue(new Date(today.getFullYear(), today.getMonth(), today.getDate() + 364)),
    )
  })

  it('refuses a day the browser could not read rather than make a link without an end', async () => {
    const server = linksServer([])
    await open()
    // What a browser does with a day typed by hand that it cannot read: the value is empty, the input is bad.
    Object.defineProperty(input('link-ends'), 'validity', {
      value: { badInput: true },
      configurable: true,
    })
    await make()
    expect(sent(server.calls)).toEqual([])
    expect(body().querySelector('#link-ends-error')?.textContent).toBe(
      'Choose a day from today up to a year from now.',
    )
    expect(document.activeElement).toBe(input('link-ends'))
  })

  it('shows the new link once, on this browser’s address with its token, selected', async () => {
    linksServer([])
    await open()
    await make()
    const created = byTestId(body(), 'link-created')
    const field = input('link-address')
    expect(field.value).toBe(`${window.location.origin}/s#token-1`)
    expect(field.readOnly).toBe(true)
    expect(document.activeElement).toBe(field)
    expect(created.textContent).toContain('this is the only time it is shown')
    // The list has the link, never its address.
    expect(rows()[0]!.textContent).not.toContain('token-1')
  })

  it('keeps the link it showed when the next one is refused', async () => {
    const server = linksServer([])
    await open()
    await make()
    server.failNextWith(jsonResponse(409, { code: 'too_many_links' }))
    await make()
    expect(input('link-address').value).toContain('#token-1')
    expect(body().querySelector('[role="alert"]')?.textContent).toBe(
      'A page can have at most 20 links that work. Revoke one first.',
    )
  })

  it('copies the link', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined)
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true })
    linksServer([])
    await open()
    await make()
    byTestId(body(), 'link-copy').click()
    await flushPromises()
    expect(writeText).toHaveBeenCalledWith(`${window.location.origin}/s#token-1`)
    expect(byTestId(body(), 'link-copied').textContent?.trim()).toBe('Copied.')
  })

  it('says to copy the link by hand when the clipboard says no', async () => {
    const writeText = vi.fn().mockRejectedValue(new Error('denied'))
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true })
    linksServer([])
    await open()
    await make()
    input('link-address').blur()
    byTestId(body(), 'link-copy').click()
    await flushPromises()
    expect(byTestId(body(), 'link-copied').textContent).toContain('copy it by hand')
  })

  it.each([
    [
      'link_password_too_short',
      'password',
      'link-password',
      'The password needs at least 8 characters.',
    ],
    [
      'link_password_too_long',
      'password',
      'link-password',
      'The password can have at most 128 characters.',
    ],
    [
      'link_expiry_invalid',
      'expiresAt',
      'link-ends',
      'Choose a day from today up to a year from now.',
    ],
  ])('puts %s under its field', async (code, field, id, text) => {
    const server = linksServer([])
    await open()
    server.failNextWith(jsonResponse(400, { code, field }))
    await make()
    expect(body().querySelector(`#${id}-error`)?.textContent).toBe(text)
    expect(input(id).getAttribute('aria-invalid')).toBe('true')
    expect(body().querySelector('[role="alert"]')).toBeNull()
  })

  it('puts a wrong role under the choice', async () => {
    const server = linksServer([])
    await open()
    server.failNextWith(jsonResponse(400, { code: 'link_role_invalid', field: 'role' }))
    await make()
    expect(body().querySelector('#link-role-error')?.textContent?.trim()).toBe(
      'Choose view only or edit.',
    )
  })

  it('says why a link was refused for a page in the trash', async () => {
    const server = linksServer([])
    await open()
    server.failNextWith(jsonResponse(409, { code: 'page_in_trash' }))
    await make()
    expect(body().querySelector('[role="alert"]')).not.toBeNull()
    expect(body().querySelector('[data-testid="link-created"]')).toBeNull()
  })

  it('revokes a link after asking, says so and puts the focus on the list', async () => {
    const server = linksServer([link({ id: 'a' })])
    await open()
    byTestId(rows()[0]!, 'link-revoke').click()
    await flushPromises()
    expect(document.activeElement?.id).toBe('link-confirm-a')
    expect(document.activeElement?.textContent).toContain('loses this and everything in it')
    byTestId(rows()[0]!, 'link-confirm-revoke').click()
    await flushPromises()
    expect(server.calls.some((call) => call.startsWith('DELETE /api/pages/Notes/links/a'))).toBe(
      true,
    )
    expect(byTestId(body(), 'link-done').textContent).toBe('The link was revoked.')
    expect(rows()).toHaveLength(0)
    expect(document.activeElement?.textContent?.trim()).toBe('Links made so far')
  })

  it('puts the focus back on Revoke when the question is cancelled', async () => {
    const server = linksServer([link({ id: 'a' })])
    await open()
    byTestId(rows()[0]!, 'link-revoke').click()
    await flushPromises()
    const cancel = [...rows()[0]!.querySelectorAll('button')].find(
      (button) => button.textContent?.trim() === 'Cancel',
    )!
    cancel.click()
    await flushPromises()
    expect(document.activeElement?.id).toBe('link-revoke-a')
    expect(server.calls.some((call) => call.startsWith('DELETE'))).toBe(false)
  })

  it('names a link on its revoke button for a screen reader', async () => {
    linksServer([link({ id: 'a', role: 'editor' })])
    await open()
    expect(byTestId(rows()[0]!, 'link-revoke').getAttribute('aria-label')).toBe(
      'Revoke the link “Can edit” made on Dec 1, 2026',
    )
  })

  it('takes the shown address away when its link is revoked', async () => {
    linksServer([])
    await open()
    await make()
    byTestId(rows()[0]!, 'link-revoke').click()
    await flushPromises()
    byTestId(rows()[0]!, 'link-confirm-revoke').click()
    await flushPromises()
    expect(body().querySelector('[data-testid="link-created"]')).toBeNull()
  })

  it('says so when the link was revoked meanwhile', async () => {
    const server = linksServer([link({ id: 'a' })])
    await open()
    server.failNextWith(jsonResponse(404, { code: 'link_not_found' }))
    byTestId(rows()[0]!, 'link-revoke').click()
    await flushPromises()
    byTestId(rows()[0]!, 'link-confirm-revoke').click()
    await flushPromises()
    expect(byTestId(body(), 'link-done').textContent).toBe('That link was already revoked.')
  })

  it('says why a revoke failed', async () => {
    const server = linksServer([link({ id: 'a' })])
    await open()
    server.failNextWith(jsonResponse(403, { code: 'forbidden' }))
    byTestId(rows()[0]!, 'link-revoke').click()
    await flushPromises()
    byTestId(rows()[0]!, 'link-confirm-revoke').click()
    await flushPromises()
    expect(body().querySelector('[role="alert"]')).not.toBeNull()
    expect(rows()).toHaveLength(1)
  })

  it('offers to read the links again when they could not be read', async () => {
    const server = linksServer([link()])
    server.failNextWith(jsonResponse(500, { code: 'server_error' }))
    await open()
    const alert = body().querySelector<HTMLElement>('[role="alert"]')!
    expect(alert.textContent).toContain('The links could not be read.')
    alert.querySelector('button')!.click()
    await flushPromises()
    expect(rows()).toHaveLength(1)
  })

  it('speaks Dutch', async () => {
    const server = linksServer([link({ hasPassword: true })])
    await open('nl')
    expect(body().textContent).toContain('Links tot nu toe')
    expect(rows()[0]!.textContent).toContain('Met wachtwoord')
    expect(rows()[0]!.textContent).toContain('Geen einddatum')
    server.failNextWith(jsonResponse(400, { code: 'link_password_too_short', field: 'password' }))
    await make()
    expect(body().querySelector('#link-password-error')?.textContent).toBe(
      'Het wachtwoord moet minstens 8 tekens hebben.',
    )
  })
  it('follows a link that was revoked elsewhere, and keeps the list when it cannot be read', async () => {
    const server = linksServer([link(), link({ id: 'l2' })])
    await open()
    expect(rows()).toHaveLength(2)

    server.failNextWith(jsonResponse(503, { code: 'server_error' }))
    useSharedStore().changed()
    await flushPromises()
    expect(rows()).toHaveLength(2)
    expect(body().querySelector('[role="alert"]')).toBeNull()

    await fetch('/api/pages/Notes/links/l2', { method: 'DELETE' })
    await vi.waitFor(() => expect(rows()).toHaveLength(1), { timeout: 3000 })
  })
})
