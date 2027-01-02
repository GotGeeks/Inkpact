import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { createAppI18n } from '../i18n'
import { useRecentStore } from '../stores/recent'
import { useTreeStore } from '../stores/tree'
import { fakeTree, outline } from '../testing/treeFixtures'
import RecentPages from './RecentPages.vue'

let wrapper: VueWrapper | null = null

beforeEach(() => localStorage.clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

async function row(opened: string[], titles = ['A', 'B', 'C']) {
  fakeTree({
    pages: outline(titles),
    recent: opened.map((pageId) => ({ pageId, openedAt: '2027-01-02T10:00:00Z' })),
  })
  const pinia = createPinia()
  setActivePinia(pinia)
  const tree = useTreeStore()
  await tree.init()
  const recent = useRecentStore()
  await recent.load()
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/p/:pageId', name: 'page', component: { render: () => null } }],
  })
  wrapper = mount(RecentPages, {
    attachTo: document.body,
    global: { plugins: [pinia, router, createAppI18n('en')] },
  })
  await flushPromises()
  return { tree, recent }
}
const titles = () => wrapper!.findAll('a').map((link) => link.text())

describe('RecentPages', () => {
  it('is not there when nothing was opened yet, or only what is gone', async () => {
    await row([])
    expect(wrapper!.find('nav').exists()).toBe(false)
    wrapper!.unmount()

    await row(['Gone'])
    expect(wrapper!.find('nav').exists()).toBe(false)
  })

  it('has the last six pages under a heading, the last one first, with titles from the tree', async () => {
    const all = ['A', 'B', 'C', 'D', 'E', 'F', 'G']
    const { tree } = await row(['C', 'Gone', 'A', 'B', 'G', 'F', 'E', 'D'], all)

    expect(wrapper!.get('nav').attributes('aria-labelledby')).toBe(
      wrapper!.get('h2').attributes('id'),
    )
    expect(wrapper!.get('h2').text()).toBe('Recently opened')
    expect(titles()).toEqual(['C', 'A', 'B', 'G', 'F', 'E'])
    expect(wrapper!.get('a').attributes('href')).toBe('/p/C')

    tree.pages = tree.pages.map((page) => (page.id === 'C' ? { ...page, title: '' } : page))
    await flushPromises()
    expect(titles()[0]).toBe('Untitled')
  })

  it('goes back to its start when another page is the last one', async () => {
    const { recent } = await row(['A', 'B', 'C'])
    const list = wrapper!.get('ul').element
    list.scrollLeft = 200

    void recent.visit('A')
    await flushPromises()
    expect(list.scrollLeft).toBe(200)

    void recent.visit('C')
    await flushPromises()
    expect(titles()).toEqual(['C', 'A', 'B'])
    expect(list.scrollLeft).toBe(0)
  })

  it('is one stop for the Tab key, with Right and Left between the pages', async () => {
    await row(['A', 'B', 'C'])
    const links = wrapper!.findAll<HTMLElement>('a')
    expect(links.map((link) => link.element.tabIndex)).toEqual([0, -1, -1])

    links[0]!.element.focus()
    await links[0]!.trigger('keydown', { key: 'ArrowRight' })
    expect(document.activeElement).toBe(links[1]!.element)
    await links[1]!.trigger('keydown', { key: 'ArrowLeft' })
    expect(document.activeElement).toBe(links[0]!.element)
    await links[0]!.trigger('keydown', { key: 'ArrowLeft' })
    expect(document.activeElement).toBe(links[0]!.element)
  })
})
