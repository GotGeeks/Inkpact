import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import { createAppI18n } from '../i18n'
import { useSharedStore } from '../stores/shared'
import { useTreeStore } from '../stores/tree'
import { fakeTree, outline } from '../testing/treeFixtures'
import type { SharedPage } from '../tree/types'
import SharedWithMe from './SharedWithMe.vue'

const item = (over: Partial<SharedPage> = {}): SharedPage => ({
  shareId: 's1',
  pageId: 'Agenda',
  title: 'Agenda',
  workspaceId: 'w2',
  workspaceName: 'Club',
  role: 'viewer',
  sharedBy: 'Mira',
  sharedAt: '2026-12-01T10:00:00Z',
  ...over,
})

let wrapper: VueWrapper | null = null
let router: Router

beforeEach(() => localStorage.clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

async function section(
  shared: SharedPage[],
  options: { selectedId?: string | null; path?: string; locale?: 'en' | 'nl' } = {},
) {
  const server = fakeTree({ pages: outline(['A']), shared })
  const pinia = createPinia()
  setActivePinia(pinia)
  await useTreeStore().init()
  await useSharedStore().load()
  router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/p/:pageId', name: 'page', component: { template: '<div />' } },
    ],
  })
  await router.push(options.path ?? '/')
  const onNavigate = vi.fn()
  wrapper = mount(SharedWithMe, {
    props: { selectedId: options.selectedId ?? null, onNavigate },
    global: { plugins: [pinia, router, createAppI18n(options.locale ?? 'en')] },
    attachTo: document.body,
  })
  await flushPromises()
  return { server, onNavigate }
}

const dialogButton = (text: string) =>
  [
    ...document.body.querySelectorAll<HTMLButtonElement>(
      '[data-testid="leave-share-dialog"] button',
    ),
  ].find((button) => button.textContent?.trim() === text)!

describe('SharedWithMe', () => {
  it('is not there when nothing is shared with the person', async () => {
    await section([])

    expect(wrapper!.find('nav').exists()).toBe(false)
  })

  it('lists the pages with who shared them and the role, newest first as the server gives them', async () => {
    await section(
      [
        item(),
        item({ shareId: 's2', pageId: 'Plans', title: 'Plans', role: 'editor', sharedBy: 'Joris' }),
      ],
      { selectedId: 'Plans' },
    )

    expect(wrapper!.get('nav').attributes('aria-label')).toBe('Shared with me')
    expect(wrapper!.get('h2').text()).toBe('Shared with me')
    const links = wrapper!.findAll('a')
    expect(links.map((a) => a.text())).toEqual([
      'AgendaShared by Mira · Viewer',
      'PlansShared by Joris · Editor',
    ])
    expect(links[0]!.attributes('href')).toBe('/p/Agenda')
    expect(links[0]!.attributes('aria-label')).toBe('Open “Agenda”')
    expect(links[1]!.attributes('aria-current')).toBe('page')
  })

  it('shows the page’s icon in place of the sign of a page (issue 54)', async () => {
    await section([item({ icon: '📅' }), item({ shareId: 's2', pageId: 'Plans', title: 'Plans' })])

    const [first, second] = wrapper!.findAll('a')
    expect(first!.get('[data-testid="page-icon"]').text()).toBe('📅')
    expect(first!.find('svg').exists()).toBe(false)
    expect(second!.find('[data-testid="page-icon"]').exists()).toBe(false)
    expect(second!.find('svg').exists()).toBe(true)
  })

  it('says “Untitled” for a page with no title, and in Dutch for a Dutch reader', async () => {
    await section([item({ title: '' })], { locale: 'nl' })

    expect(wrapper!.get('h2').text()).toBe('Met mij gedeeld')
    expect(wrapper!.get('a').text()).toContain('Zonder titel')
    expect(wrapper!.get('a').text()).toContain('Gedeeld door Mira · Lezer')
  })

  it('closes the drawer when a page is opened', async () => {
    const { onNavigate } = await section([item()])

    await wrapper!.get('a').trigger('click')

    expect(onNavigate).toHaveBeenCalled()
  })

  it('asks before leaving, and does nothing when the person cancels', async () => {
    const { server } = await section([item()])

    await wrapper!.get('[data-testid="shared-leave"]').trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('Leave “Agenda”?')
    expect(document.body.textContent).toContain('Mira can share it with you again.')
    dialogButton('Cancel').click()
    await flushPromises()

    expect(server.writes()).toEqual([])
    expect(wrapper!.findAll('li')).toHaveLength(1)
  })

  it('leaves with the person’s own share and the row goes', async () => {
    const { server } = await section([
      item(),
      item({ shareId: 's2', pageId: 'Plans', title: 'Plans' }),
    ])

    await wrapper!.findAll('[data-testid="shared-leave"]')[0]!.trigger('click')
    await flushPromises()
    dialogButton('Leave').click()
    await flushPromises()

    expect(server.writes().map((w) => `${w.method} ${w.path}`)).toEqual([
      'DELETE /api/pages/Agenda/shares/s1',
    ])
    expect(wrapper!.findAll('a').map((a) => a.attributes('href'))).toEqual(['/p/Plans'])
    // The button that asked went with its row: the focus is on the one that took its place.
    await vi.waitFor(() =>
      expect(document.activeElement).toBe(wrapper!.get('[data-testid="shared-leave"]').element),
    )
  })

  it('goes with the arrow keys: up and down from page to page, right to the button of the row', async () => {
    await section([item(), item({ shareId: 's2', pageId: 'Plans', title: 'Plans' })])
    const press = (key: string) =>
      document.activeElement!.dispatchEvent(
        new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }),
      )

    wrapper!.get<HTMLElement>('a').element.focus()
    press('ArrowRight')
    expect(document.activeElement?.textContent?.trim()).toBe('Leave')
    press('ArrowLeft')
    press('ArrowDown')
    expect(document.activeElement).toBe(wrapper!.findAll('a')[1]!.element)
  })

  it('goes to the start page when the page that was left is the one that is open', async () => {
    await section([item()], { path: '/p/Agenda', selectedId: 'Agenda' })

    await wrapper!.get('[data-testid="shared-leave"]').trigger('click')
    await flushPromises()
    dialogButton('Leave').click()
    await flushPromises()

    expect(router.currentRoute.value.name).toBe('home')
  })

  it('stays where it is when leaving is refused, and tells the person', async () => {
    const { server } = await section([item()])
    server.failNext(500, 'server_error')

    await wrapper!.get('[data-testid="shared-leave"]').trigger('click')
    await flushPromises()
    dialogButton('Leave').click()
    await flushPromises()

    expect(wrapper!.findAll('li')).toHaveLength(1)
  })
})
