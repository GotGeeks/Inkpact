import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Locale } from '../i18n'
import { useTreeStore } from '../stores/tree'
import { useVersionStore } from '../stores/version'
import {
  jsonResponse,
  mountAt,
  signedIn,
  state,
  stubApi,
  withProvider,
  type Route,
} from '../testing/helpers'

/** The settings in their parts: which there are, and what each address shows. What a part does is in its own test. */

// The sidebar around the screen has links and requests of its own.
vi.mock('../layout/AppShell.vue', () => ({ default: { template: '<RouterView />' } }))

let wrapper: VueWrapper | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

const get = (path: string, body: unknown): Route => ({
  method: 'GET',
  path,
  respond: () => jsonResponse(200, body),
})
const update = { version: '0.2.0', url: 'https://github.com/GotGeeks/Inkpact/releases/tag/v0.2.0' }

async function open(
  path: string,
  options: { locale?: Locale; workspace?: boolean; who?: object; update?: object | null } = {},
) {
  stubApi([
    state(options.who ?? signedIn),
    get(
      '/api/workspaces',
      options.workspace === false ? [] : [{ id: 'w1', name: 'Private', role: 'owner' }],
    ),
    get('/api/workspaces/w1/pages', { treeVersion: 1, pages: [] }),
    get('/api/workspaces/w1/trash', []),
    get('/api/workspaces/w1/members', []),
    get('/api/workspaces/w1/invites', []),
    get('/api/workspaces/w1/history-policy', {
      enabled: true,
      granularHours: 24,
      dailyDays: 30,
      expiryDays: 365,
      capMiB: null,
    }),
    get('/api/workspaces/w1/history-usage', { usedBytes: 0, protectedBytes: 0 }),
    get('/api/account/sessions', { sessions: [], more: 0 }),
    get('/api/account/storage', { files: 0, limit: null }),
    get('/api/account/sign-in', { hasPassword: true, linked: true }),
    get('/api/account/mail', { available: true, reminders: false, language: null, timeZone: null }),
    get('/api/version', { version: '0.1.0', development: false, update: options.update ?? null }),
  ])
  const page = await mountAt({ template: '<RouterView />' }, path, options.locale, { attach: true })
  wrapper = page.wrapper
  // As the app does before it shows a screen: the tree, and what the account menu asks.
  await useTreeStore().init()
  await useVersionStore().load()
  await flushPromises()
  return page
}

const tabs = () => wrapper!.findAll('nav a')
/** The parts that are on the screen, by the mark of each. */
const shown = () =>
  [
    'account',
    'display-settings',
    'reminder-settings',
    'mail-reminders',
    'workspace-settings',
    'history-settings',
    'about',
  ].filter((id) => wrapper!.find(`[data-testid="${id}"]`).exists())

describe('SettingsPage', () => {
  it('has six parts, each with an address, and opens the account first', async () => {
    const { router } = await open('/settings')

    expect(wrapper!.get('h1').text()).toBe('Settings')
    expect(wrapper!.get('nav').attributes('aria-label')).toBe('Parts of the settings')
    expect(tabs().map((tab) => [tab.text(), tab.attributes('href')])).toEqual([
      ['Account', '/settings/account'],
      ['Display', '/settings/display'],
      ['Reminders', '/settings/reminders'],
      ['Workspace', '/settings/workspace'],
      ['History', '/settings/history'],
      ['About', '/settings/about'],
    ])
    expect(router.currentRoute.value.fullPath).toBe('/settings/account')
    expect(tabs().map((tab) => tab.attributes('aria-current'))).toEqual([
      'page',
      undefined,
      undefined,
      undefined,
      undefined,
      undefined,
    ])
  })

  it.each([
    ['account', ['account']],
    ['display', ['display-settings']],
    ['reminders', ['reminder-settings', 'mail-reminders']],
    ['workspace', ['workspace-settings']],
    ['history', ['history-settings']],
    ['about', ['about']],
  ])('shows only its own part at /settings/%s', async (path, parts) => {
    await open(`/settings/${path}`)

    await vi.waitFor(() => expect(shown()).toEqual(parts))
  })

  it('says how linking a login ended, for whoever comes back from the provider', async () => {
    // The address the server sends the browser to (OidcFlow.PageFor).
    const { router } = await open('/settings?oidc=linked', {
      who: { ...signedIn, ...withProvider },
    })

    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="link-done"]').text()).toContain('linked now'),
    )
    expect(router.currentRoute.value.fullPath).toBe('/settings/account')
  })

  it('marks About while a newer release is out, for the administrator', async () => {
    await open('/settings', { update })

    const about = tabs().at(-1)!
    expect(about.text()).toBe('About')
    const hint = document.getElementById(about.attributes('aria-describedby')!)
    expect(hint?.textContent).toBe('Inkpact 0.2.0 is out')
    expect(tabs().filter((tab) => tab.attributes('aria-describedby'))).toHaveLength(1)
  })

  it('marks nothing while there is no newer release', async () => {
    await open('/settings')

    expect(tabs().filter((tab) => tab.attributes('aria-describedby'))).toHaveLength(0)
  })

  it('leaves out the parts of a workspace for someone without one', async () => {
    await open('/settings', { workspace: false })

    expect(tabs().map((tab) => tab.text())).toEqual(['Account', 'Display', 'Reminders', 'About'])
    await vi.waitFor(() => expect(shown()).toEqual(['account']))
  })

  it('speaks Dutch', async () => {
    await open('/settings', { locale: 'nl' })

    expect(tabs().map((tab) => tab.text())).toEqual([
      'Account',
      'Weergave',
      'Herinneringen',
      'Werkruimte',
      'Geschiedenis',
      'Over',
    ])
  })
})
