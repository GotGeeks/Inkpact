import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory } from 'vue-router'
import { createAppI18n, type Locale } from '../i18n'
import { createAppRouter } from '../router'
import { useAuthStore } from '../stores/auth'
import { useNotificationsStore } from '../stores/notifications'
import { useTreeStore } from '../stores/tree'
import { jsonResponse } from '../testing/helpers'
import { fakeTree } from '../testing/treeFixtures'
import WorkspaceSection from './WorkspaceSection.vue'

/** Importing into the open workspace and exporting it, in the workspace's settings. */

let wrapper: VueWrapper | null = null
beforeEach(() => localStorage.clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

async function open(
  role: 'owner' | 'editor' | 'viewer' = 'owner',
  options: Parameters<typeof fakeTree>[0] & { locale?: Locale } = {},
) {
  const server = fakeTree({ ...options, role })
  const pinia = createPinia()
  setActivePinia(pinia)
  await useAuthStore().load()
  await useTreeStore().init()
  const router = createAppRouter(createMemoryHistory())
  wrapper = mount(WorkspaceSection, {
    global: { plugins: [pinia, router, createAppI18n(options.locale ?? 'en')] },
    attachTo: document.body,
  })
  await flushPromises()
  const part = wrapper.get('[data-testid="import-export"]')
  const names = () => part.findAll('button').map((button) => button.text())
  const press = async (name: string) => {
    await part
      .findAll('button')
      .find((button) => button.text() === name)!
      .trigger('click')
    await flushPromises()
  }
  return { server, router, part, names, press }
}

/** What a download's link was at the moment it was clicked. */
function watchDownloads() {
  const clicked: string[] = []
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
    this: HTMLAnchorElement,
  ) {
    clicked.push(
      `${this.getAttribute('href')}|${this.hasAttribute('download')}|${this.isConnected}`,
    )
  })
  return clicked
}

describe('ImportExport', () => {
  it('leads to the Joplin import', async () => {
    const { router, press } = await open()
    const push = vi.spyOn(router, 'push').mockResolvedValue(undefined)

    await press('Import from Joplin')

    expect(push).toHaveBeenCalledExactlyOnceWith({ name: 'import' })
  })

  it.each(['owner', 'editor'] as const)('offers both to an %s', async (role) => {
    const { part, names } = await open(role)

    expect(part.get('h3').text()).toBe('Import and export')
    expect(names()).toEqual(['Import from Joplin', 'Export everything'])
  })

  it('offers only the export to someone who can only read', async () => {
    const { part, names } = await open('viewer')

    expect(part.get('h3').text()).toBe('Export')
    expect(names()).toEqual(['Export everything'])
  })

  it('asks the server first, then downloads the export of the workspace in the language shown', async () => {
    const { server, press } = await open()
    const clicked = watchDownloads()
    server.fetch.mockClear()

    await press('Export everything')

    expect(server.fetch.mock.calls.map((call) => String(call[0]))).toEqual([
      '/api/workspaces/w1/export/check',
    ])
    expect(clicked).toEqual(['/api/workspaces/w1/export?lang=en|true|true'])
    // The link was only there for the click.
    expect(document.querySelector('a[download]')).toBeNull()
  })

  it('asks for the README of the export in Dutch for someone who chose Dutch', async () => {
    const { press } = await open('owner', { locale: 'nl' })
    const clicked = watchDownloads()

    await press('Alles exporteren')

    expect(clicked).toEqual(['/api/workspaces/w1/export?lang=nl|true|true'])
  })

  it('says in the language of the page why there is no export, instead of starting a download that fails', async () => {
    const { press } = await open('owner', {
      exportCheck: () => jsonResponse(503, { code: 'export_unavailable' }),
    })
    const clicked = watchDownloads()

    await press('Export everything')

    expect(clicked).toEqual([])
    expect(useNotificationsStore().notices).toEqual([
      expect.objectContaining({ type: 'error', code: 'export_unavailable' }),
    ])
  })

  it('describes each button with the line above it', async () => {
    const { part } = await open()

    const described = part
      .findAll('button')
      .map((button) => document.getElementById(button.attributes('aria-describedby')!)?.textContent)
    expect(described[0]).toContain('from a Joplin export')
    expect(described[1]).toContain('A zip of your notes as Markdown files')
  })
})
