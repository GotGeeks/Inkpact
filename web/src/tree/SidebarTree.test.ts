import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createAppI18n } from '../i18n'
import { useNotificationsStore } from '../stores/notifications'
import { useTreeStore } from '../stores/tree'
import { fakeTree, outline } from '../testing/treeFixtures'
import SidebarTree from './SidebarTree.vue'

const pages = outline(['A', '  A1', '    A1a', '  A2', 'B', 'C'])

let wrapper: VueWrapper | null = null

beforeEach(() => {
  localStorage.clear()
  // A mouse is the pointer, so rows can be dragged.
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query === '(pointer: fine)',
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }))
})

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

async function mountTree(
  options: {
    pages?: typeof pages
    role?: 'owner' | 'editor' | 'viewer' | null
    shares?: { pageId: string; role: 'editor' | 'viewer' }[]
    selectedId?: string | null
    open?: string[]
  } = {},
) {
  const server = fakeTree({
    pages: options.pages ?? pages,
    role: options.role,
    shares: options.shares,
  })
  const pinia = createPinia()
  setActivePinia(pinia)
  const tree = useTreeStore()
  await tree.init()
  for (const id of options.open ?? []) tree.setExpanded(id, true)
  wrapper = mount(SidebarTree, {
    props: { selectedId: options.selectedId ?? null },
    global: { plugins: [pinia, createAppI18n('en')] },
    attachTo: document.body,
  })
  await flushPromises()
  const row = (id: string) => wrapper!.get(`[data-page-id="${id}"]`)
  const titles = () =>
    wrapper!.findAll('[role="treeitem"]').map((el) => el.attributes('data-page-id'))
  const key = async (id: string, k: string, extra: KeyboardEventInit = {}) => {
    ;(row(id).element as HTMLElement).focus()
    await row(id).trigger('keydown', { key: k, ...extra })
    await flushPromises()
  }
  return { server, tree, notices: useNotificationsStore(), row, titles, key }
}

describe('SidebarTree: what it shows', () => {
  it('is a labelled tree of the pages whose parents are open', async () => {
    const { titles } = await mountTree({ open: ['A'] })

    const tree = wrapper!.get('[role="tree"]')
    expect(tree.attributes('aria-labelledby')).toBe('pages-label')
    expect(wrapper!.get('#pages-label').text()).toBe('Pages')
    expect(titles()).toEqual(['A', 'A1', 'A2', 'B', 'C'])
  })

  it('tells assistive technology the level, the place among siblings and whether a branch is open', async () => {
    const { row } = await mountTree({ open: ['A'] })

    expect(row('A').attributes()).toMatchObject({
      'aria-level': '1',
      'aria-posinset': '1',
      'aria-setsize': '3',
      'aria-expanded': 'true',
    })
    expect(row('A1').attributes()).toMatchObject({
      'aria-level': '2',
      'aria-posinset': '1',
      'aria-setsize': '2',
      'aria-expanded': 'false',
    })
    expect(row('A2').attributes('aria-expanded')).toBeUndefined() // no children: not expandable
  })

  it('marks the selected page', async () => {
    const { row } = await mountTree({ selectedId: 'B' })

    expect(row('B').attributes('aria-selected')).toBe('true')
    expect(row('A').attributes('aria-selected')).toBe('false')
  })

  it('can be reached with Tab at one row only: the selected one, else the first', async () => {
    const withSelection = await mountTree({ selectedId: 'C' })
    expect(
      wrapper!
        .findAll('[role="treeitem"][tabindex="0"]')
        .map((el) => el.attributes('data-page-id')),
    ).toEqual(['C'])
    wrapper!.unmount()

    await mountTree()
    expect(
      wrapper!
        .findAll('[role="treeitem"][tabindex="0"]')
        .map((el) => el.attributes('data-page-id')),
    ).toEqual(['A'])
    expect(withSelection).toBeTruthy()
  })

  it('shows an empty state with nothing to navigate', async () => {
    await mountTree({ pages: [] })

    expect(wrapper!.find('[role="tree"]').exists()).toBe(false)
    expect(wrapper!.text()).toContain('There are no pages yet.')
  })

  it('does not say that there are no pages while the tree is still being read', async () => {
    fakeTree({ pages: [] })
    const pinia = createPinia()
    setActivePinia(pinia)
    const reading = useTreeStore().init()
    wrapper = mount(SidebarTree, {
      props: { selectedId: null },
      global: { plugins: [pinia, createAppI18n('en')] },
    })

    expect(wrapper.text()).not.toContain('There are no pages yet.')

    await reading
    await flushPromises()
    expect(wrapper.text()).toContain('There are no pages yet.')
  })

  it('shows "Untitled" for a page with no title', async () => {
    const { row } = await mountTree({ pages: [{ ...pages[0]!, title: '' }] })

    expect(row('A').text()).toContain('Untitled')
  })

  it('has labelled expand and collapse buttons that are not tab stops', async () => {
    const { row } = await mountTree()

    const button = row('A').get('button[aria-label="Expand A"]')
    expect(button.attributes('tabindex')).toBe('-1')
  })
})

describe('SidebarTree: with the keyboard', () => {
  it('moves between the visible rows with the arrow keys, Home and End', async () => {
    const { key } = await mountTree({ open: ['A'] })

    await key('A', 'ArrowDown')
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('A1')
    await key('A1', 'ArrowDown')
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('A2')
    await key('A2', 'ArrowUp')
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('A1')
    await key('A1', 'End')
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('C')
    await key('C', 'Home')
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('A')
  })

  it('stays put at the top and the bottom', async () => {
    const { key } = await mountTree()

    await key('A', 'ArrowUp')
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('A')
    await key('C', 'ArrowDown')
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('C')
  })

  it('opens a closed branch with the right arrow, goes into it with a second press, and closes it with the left arrow', async () => {
    const { key, titles, tree } = await mountTree()

    await key('A', 'ArrowRight')
    expect(titles()).toEqual(['A', 'A1', 'A2', 'B', 'C'])
    expect(tree.expanded.has('A')).toBe(true)

    await key('A', 'ArrowRight')
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('A1')

    await key('A1', 'ArrowLeft') // closed already, no children shown: goes to the parent
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('A')

    await key('A', 'ArrowLeft')
    expect(titles()).toEqual(['A', 'B', 'C'])
  })

  it('does nothing with the right arrow on a page without children, and nothing with the left arrow at the top', async () => {
    const { key, titles } = await mountTree()

    await key('B', 'ArrowRight')
    await key('B', 'ArrowLeft')

    expect(titles()).toEqual(['A', 'B', 'C'])
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('B')
  })

  it.each(['Enter', ' '])('opens the page with %j', async (k) => {
    await mountTree()
    const { key } = {
      key: async (id: string) => {
        ;(wrapper!.get(`[data-page-id="${id}"]`).element as HTMLElement).focus()
        await wrapper!.get(`[data-page-id="${id}"]`).trigger('keydown', { key: k })
      },
    }

    await key('B')

    expect(wrapper!.emitted('open')).toEqual([['B']])
  })

  it('opens the page when its row is clicked, and only toggles when the arrow is clicked', async () => {
    const { row, titles } = await mountTree()

    await row('A').get('button').trigger('click')
    expect(titles()).toEqual(['A', 'A1', 'A2', 'B', 'C'])
    expect(wrapper!.emitted('open')).toBeUndefined()

    await row('B').trigger('click')
    expect(wrapper!.emitted('open')).toEqual([['B']])
  })

  it('leaves keys typed in the title field to the field', async () => {
    const { key, row } = await mountTree()
    await key('B', 'F2')

    await row('B').get('input').trigger('keydown', { key: 'ArrowDown' })

    expect(wrapper!.emitted('open')).toBeUndefined()
    expect(row('B').find('input').exists()).toBe(true)
  })
})

describe('SidebarTree: renaming', () => {
  it('turns the title into a field with F2, and Enter saves it', async () => {
    const { key, row, server } = await mountTree()
    await key('B', 'F2')

    const input = row('B').get('input')
    expect(input.attributes('aria-label')).toBe('Page title')
    expect((input.element as HTMLInputElement).value).toBe('B')
    await input.setValue('Renamed')
    await input.trigger('keydown', { key: 'Enter' })
    await flushPromises()

    expect(server.writes()).toEqual([
      { method: 'PATCH', path: '/api/pages/B', body: { title: 'Renamed', expectedVersion: 1 } },
    ])
    expect(wrapper!.find('input').exists()).toBe(false)
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('B')
  })

  it('does not save with Escape', async () => {
    const { key, row, server } = await mountTree()
    await key('B', 'F2')
    await row('B').get('input').setValue('Changed my mind')

    await row('B').get('input').trigger('keydown', { key: 'Escape' })
    await flushPromises()

    expect(server.writes()).toEqual([])
    expect(wrapper!.find('input').exists()).toBe(false)
  })

  it('saves when the field loses focus', async () => {
    const { key, row, server } = await mountTree()
    await key('B', 'F2')
    await row('B').get('input').setValue('By blur')

    await row('B').get('input').trigger('blur')
    await flushPromises()

    expect(server.writes()).toHaveLength(1)
    expect(server.writes()[0]!.body.title).toBe('By blur')
  })

  it('does not send a rename that changes nothing', async () => {
    const { key, row, server } = await mountTree()
    await key('B', 'F2')

    await row('B').get('input').trigger('keydown', { key: 'Enter' })
    await flushPromises()

    expect(server.writes()).toEqual([])
  })

  it('does not save twice when Enter is followed by the field going away', async () => {
    const { key, row, server } = await mountTree()
    await key('B', 'F2')
    const input = row('B').get('input')
    await input.setValue('Once')

    await input.trigger('keydown', { key: 'Enter' })
    await input.trigger('blur')
    await flushPromises()

    expect(server.writes()).toHaveLength(1)
  })

  it('may leave the title empty: the page then shows as untitled', async () => {
    const { key, row, server } = await mountTree()
    await key('B', 'F2')
    await row('B').get('input').setValue('   ')
    await row('B').get('input').trigger('keydown', { key: 'Enter' })
    await flushPromises()

    expect(server.writes()[0]!.body.title).toBe('   ') // the server trims it
  })

  it('renames on a double click', async () => {
    const { row } = await mountTree()

    await row('B').trigger('dblclick')
    await flushPromises()

    expect(row('B').find('input').exists()).toBe(true)
  })
})

describe('SidebarTree: creating', () => {
  it('creates a page at the end, opens it and starts renaming it', async () => {
    const { server, row } = await mountTree()
    server.setPages([
      ...pages,
      { id: 'new', parentId: null, title: '', sortKey: 'z', version: 1, updatedAt: '' },
    ])

    await wrapper!.get('button').trigger('click') // "New page", the first button
    await flushPromises()

    expect(server.writes()).toEqual([
      {
        method: 'POST',
        path: '/api/workspaces/w1/pages',
        body: { title: '', parentId: null, afterId: null, beforeId: null },
      },
    ])
    expect(wrapper!.emitted('created')).toEqual([['new']])
    expect(wrapper!.emitted('open')).toBeUndefined()
    expect(row('new').find('input').exists()).toBe(true)
  })

  it('has a button with a name', async () => {
    await mountTree()

    expect(wrapper!.get('button').text()).toBe('New page')
  })
})

/** The question before a page goes to the trash, and its answer. */
const question = () => document.body.querySelector('[data-testid="trash-page-dialog"]')
async function answer(text: 'Move to trash' | 'Cancel') {
  const button = [...question()!.querySelectorAll('button')].find(
    (el) => el.textContent?.trim() === text,
  )!
  button.click()
  await flushPromises()
}

describe('SidebarTree: trashing', () => {
  it('asks first, and leaves the page where it is when the answer is no', async () => {
    const { key, server } = await mountTree()

    await key('B', 'Delete')

    expect(question()!.textContent).toContain('Move “B” to the trash?')
    expect(question()!.textContent).toContain('You can restore it from the trash.')
    expect(server.writes()).toEqual([])

    await answer('Cancel')

    expect(question()).toBeNull()
    expect(server.writes()).toEqual([])
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('B')
  })

  it.each([
    ['A1', 'The page inside it goes along.'],
    ['A', 'The 3 pages inside it go along.'],
  ])('says how many pages go along with %s', async (id, text) => {
    const { key } = await mountTree({ open: ['A'] })

    await key(id, 'Delete')

    expect(question()!.textContent).toContain(text)
  })

  it('passes over what goes along when it puts the focus on the next row', async () => {
    const { key, server } = await mountTree({ open: ['A'] })
    await key('A', 'Delete')
    server.setPages(outline(['B', 'C']))

    await answer('Move to trash')

    expect(document.activeElement?.getAttribute('data-page-id')).toBe('B')
  })

  it('takes the question away when someone else trashed the page', async () => {
    const { key, server, tree } = await mountTree()
    await key('B', 'Delete')

    server.setPages(outline(['A', 'C']))
    await tree.load()
    await flushPromises()

    expect(question()).toBeNull()
    expect(server.writes()).toEqual([])
  })

  it('moves the page to the trash with Delete and puts the focus on the next row', async () => {
    const { key, server, notices } = await mountTree()
    server.setPages(outline(['A', 'C']))

    await key('B', 'Delete')
    await answer('Move to trash')

    expect(server.writes()).toEqual([
      { method: 'POST', path: '/api/pages/B/trash', body: { expectedVersion: 1 } },
    ])
    expect(notices.notices).toMatchObject([{ type: 'trashed', pageId: 'B' }])
    expect(document.activeElement?.getAttribute('data-page-id')).toBe('C')
  })

  it('puts the focus above when the last page goes', async () => {
    const { key, server } = await mountTree()
    server.setPages(outline(['A', 'B']))

    await key('C', 'Delete')
    await answer('Move to trash')

    expect(document.activeElement?.getAttribute('data-page-id')).toBe('B')
  })

  it('does not trash a page when the server refuses, and says why', async () => {
    const { key, server, notices } = await mountTree()
    server.failNext(409, 'page_in_trash')

    await key('B', 'Delete')
    await answer('Move to trash')

    expect(question()).toBeNull()
    expect(notices.notices).toMatchObject([{ type: 'error', code: 'page_in_trash' }])
  })
})

describe('SidebarTree: moving with the keyboard', () => {
  it.each([
    ['ArrowUp', 'C', { parentId: null, afterId: null, beforeId: 'B' }],
    ['ArrowDown', 'A', { parentId: null, afterId: 'B', beforeId: null }],
    ['ArrowRight', 'B', { parentId: 'A', afterId: null, beforeId: null }],
    ['ArrowLeft', 'A1', { parentId: null, afterId: 'A', beforeId: null }],
  ])('Alt+%s on %s asks the server for %j', async (k, id, position) => {
    const { key, server } = await mountTree({ open: ['A'] })

    await key(id, k, { altKey: true })

    expect(server.writes()).toHaveLength(1)
    expect(server.writes()[0]).toMatchObject({
      method: 'POST',
      path: `/api/pages/${id}/move`,
      body: { ...position, expectedVersion: 1 },
    })
  })

  it.each([
    ['ArrowUp', 'A'],
    ['ArrowDown', 'C'],
    ['ArrowRight', 'A'],
    ['ArrowLeft', 'B'],
  ])('Alt+%s on %s has nowhere to go and asks nothing', async (k, id) => {
    const { key, server } = await mountTree({ open: ['A'] })

    await key(id, k, { altKey: true })

    expect(server.writes()).toEqual([])
  })

  it('keeps the focus on the page that moved', async () => {
    const { key, server } = await mountTree()
    server.setPages(outline(['A', 'C', 'B']))

    await key('C', 'ArrowUp', { altKey: true })

    expect(document.activeElement?.getAttribute('data-page-id')).toBe('C')
  })

  it('does not treat Alt+Arrow as moving focus', async () => {
    const { key } = await mountTree()

    await key('A', 'ArrowDown', { altKey: true })

    expect(document.activeElement?.getAttribute('data-page-id')).toBe('A')
  })
})

describe('SidebarTree: dragging with a mouse', () => {
  it('can be dragged only by those who may edit and use a mouse', async () => {
    const { row } = await mountTree()
    expect(row('B').attributes('draggable')).toBe('true')
    wrapper!.unmount()

    const viewer = await mountTree({ role: 'viewer' })
    expect(viewer.row('B').attributes('draggable')).toBe('false')
    wrapper!.unmount()

    vi.stubGlobal('matchMedia', () => ({
      matches: false,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
    }))
    const touch = await mountTree()
    expect(touch.row('B').attributes('draggable')).toBe('false')
  })

  it('moves a page into the one it is dropped on', async () => {
    const { row, server } = await mountTree()

    await row('C').trigger('dragstart')
    await row('B').trigger('dragover') // jsdom has no layout, so the pointer is in the middle of the row
    await row('B').trigger('drop')
    await flushPromises()

    expect(server.writes()).toEqual([
      {
        method: 'POST',
        path: '/api/pages/C/move',
        body: { parentId: 'B', afterId: null, beforeId: null, expectedVersion: 1 },
      },
    ])
  })

  it('shows where the page would go while it is over a row', async () => {
    const { row } = await mountTree()

    await row('C').trigger('dragstart')
    await row('B').trigger('dragover')

    expect(row('B').classes()).toContain('outline-primary')
    expect(row('C').classes()).toContain('opacity-40')
  })

  it('does not allow a drop on itself or on something below it', async () => {
    const { row, server } = await mountTree({ open: ['A', 'A1'] })

    await row('A').trigger('dragstart')
    await row('A').trigger('dragover')
    await row('A').trigger('drop')
    await row('A1a').trigger('dragover')
    await row('A1a').trigger('drop')
    await flushPromises()

    expect(server.writes()).toEqual([])
    expect(row('A1a').classes()).not.toContain('outline-primary')
  })

  it('forgets the drag when it ends without a drop', async () => {
    const { row, server } = await mountTree()

    await row('C').trigger('dragstart')
    await row('B').trigger('dragover')
    await wrapper!.get('[role="tree"]').trigger('dragend')

    expect(row('C').classes()).not.toContain('opacity-40')
    expect(server.writes()).toEqual([])
  })

  it('ignores a drop of something that is not a page of the tree', async () => {
    const { row, server } = await mountTree()

    await row('B').trigger('dragover')
    await row('B').trigger('drop')

    expect(server.writes()).toEqual([])
  })
})

describe('SidebarTree: with a finger', () => {
  /** A touch screen, where the finger is over the row that `under` names: jsdom has no layout. */
  let under: string | null = null
  beforeEach(() => {
    under = null
    vi.stubGlobal('matchMedia', (query: string) => ({
      matches: query === '(pointer: coarse)',
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
    }))
    document.elementFromPoint = () =>
      under ? document.querySelector(`[data-page-id="${under}"]`) : null
  })
  afterEach(() => {
    vi.useRealTimers()
    Reflect.deleteProperty(document, 'elementFromPoint')
  })

  const handle = (id: string) => `[data-page-id="${id}"] [data-testid="drag-handle"]`
  function send(target: EventTarget, type: string, init: PointerEventInit = {}) {
    target.dispatchEvent(
      new PointerEvent(type, {
        bubbles: true,
        cancelable: true,
        pointerType: 'touch',
        isPrimary: true,
        pointerId: 1,
        ...init,
      }),
    )
  }
  const lock = () => wrapper!.find('[data-testid="reorder-toggle"]')
  const unlock = () => lock().trigger('click')
  async function drag(id: string, over: string | null) {
    send(wrapper!.get(handle(id)).element, 'pointerdown')
    under = over
    send(window, 'pointermove', { clientY: 10 })
    await flushPromises()
  }
  async function lift() {
    send(window, 'pointerup')
    await flushPromises()
  }

  it('opens the menu of the row that a finger rests on, and does not open the page', async () => {
    const { row } = await mountTree()
    vi.useFakeTimers()

    send(row('B').get('span.truncate').element, 'pointerdown')
    vi.advanceTimersByTime(500)
    vi.useRealTimers()
    await flushPromises()
    send(row('B').element, 'pointerup')
    await row('B').trigger('click')

    const menu = document.body.querySelector('[role="menu"]')
    expect(menu?.textContent).toContain('Move to trash')
    expect(wrapper!.emitted('open')).toBeUndefined()
  })

  it('has no menu to open for a viewer, and no lock or handles', async () => {
    const { row } = await mountTree({ role: 'viewer' })
    vi.useFakeTimers()

    send(row('B').element, 'pointerdown')
    vi.advanceTimersByTime(500)
    vi.useRealTimers()
    await flushPromises()

    expect(document.body.querySelector('[role="menu"]')).toBeNull()
    expect(lock().exists()).toBe(false)
    expect(wrapper!.find('[data-testid="drag-handle"]').exists()).toBe(false)
  })

  it('has handles only while the list is unlocked', async () => {
    await mountTree()

    expect(lock().attributes()).toMatchObject({
      'aria-label': 'Reorder pages',
      'aria-pressed': 'false',
    })
    expect(wrapper!.find('[data-testid="drag-handle"]').exists()).toBe(false)

    await unlock()
    expect(lock().attributes('aria-pressed')).toBe('true')
    expect(wrapper!.findAll('[data-testid="drag-handle"]')).toHaveLength(3)

    await unlock()
    expect(lock().attributes('aria-pressed')).toBe('false')
    expect(wrapper!.find('[data-testid="drag-handle"]').exists()).toBe(false)
  })

  it('has no lock when there are no pages', async () => {
    await mountTree({ pages: [] })

    expect(lock().exists()).toBe(false)
  })

  it('has a handle only on the pages that the person may move', async () => {
    await mountTree({
      role: 'viewer',
      shares: [{ pageId: 'A', role: 'editor' }],
      open: ['A'],
    })
    await unlock()

    expect(wrapper!.find(handle('A')).exists()).toBe(false)
    expect(wrapper!.find(handle('A2')).exists()).toBe(true)
    expect(wrapper!.find(handle('B')).exists()).toBe(false)
  })

  it('has no lock and no handles for a mouse, which drags the row', async () => {
    vi.stubGlobal('matchMedia', (query: string) => ({
      matches: query === '(pointer: fine)',
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
    }))
    await mountTree()

    expect(lock().exists()).toBe(false)
    expect(wrapper!.find('[data-testid="drag-handle"]').exists()).toBe(false)
  })

  it('moves a page into the one it is let go on', async () => {
    const { row, server } = await mountTree()
    await unlock()

    await drag('C', 'B')
    expect(row('B').classes()).toContain('outline-primary')
    expect(row('C').classes()).toContain('opacity-40')
    await lift()

    expect(server.writes()).toEqual([
      {
        method: 'POST',
        path: '/api/pages/C/move',
        body: { parentId: 'B', afterId: null, beforeId: null, expectedVersion: 1 },
      },
    ])
    expect(row('C').classes()).not.toContain('opacity-40')
  })

  it('moves nothing when it is let go outside the list, on itself or below itself', async () => {
    const { server } = await mountTree({ open: ['A'] })
    await unlock()

    for (const over of [null, 'A', 'A1']) {
      await drag('A', 'B')
      under = over
      send(window, 'pointermove', { clientY: 10 })
      await lift()
    }

    expect(server.writes()).toEqual([])
  })

  it('moves nothing when the browser takes the touch over', async () => {
    const { row, server } = await mountTree()
    await unlock()

    await drag('C', 'B')
    send(window, 'pointercancel')
    await lift()

    expect(server.writes()).toEqual([])
    expect(row('B').classes()).not.toContain('outline-primary')
  })
})

describe('SidebarTree: without the right to edit', () => {
  it('has no New page button, no row menus and no editing keys', async () => {
    const { key, row, server } = await mountTree({ role: 'viewer' })

    expect(wrapper!.findAll('button').map((b) => b.text())).not.toContain('New page')
    expect(row('B').find('button[aria-label^="Actions for"]').exists()).toBe(false)
    await key('B', 'F2')
    await key('B', 'Delete')
    await key('B', 'ArrowUp', { altKey: true })
    await row('B').trigger('dblclick')
    await flushPromises()

    expect(row('B').find('input').exists()).toBe(false)
    expect(server.writes()).toEqual([])
  })

  it('can still be read and walked with the keyboard', async () => {
    const { key } = await mountTree({ role: 'viewer' })

    await key('A', 'ArrowDown')

    expect(document.activeElement?.getAttribute('data-page-id')).toBe('B')
  })
})

describe('SidebarTree: the menu of a row', () => {
  async function menuOf(id: string, options: Parameters<typeof mountTree>[0] = {}) {
    const context = await mountTree(options)
    await context.key(id, 'ContextMenu')
    await flushPromises()
    const items = () => [...document.body.querySelectorAll<HTMLElement>('[role="menuitem"]')]
    const item = (text: string) => items().find((el) => el.textContent?.trim() === text)!
    return { ...context, items, item }
  }

  it('opens with the context menu key and lists the eight actions', async () => {
    const { items } = await menuOf('B')

    expect(items().map((el) => el.textContent?.trim())).toEqual([
      'Rename',
      'Icon…',
      'Add subpage',
      'Move to…',
      'Add to favorites',
      'Make a to-do',
      'Share…',
      'Move to trash',
    ])
  })

  it('offers Share to an editor of the workspace, and not to a viewer of it', async () => {
    const editor = await menuOf('B', { role: 'editor' })
    expect(editor.items().map((el) => el.textContent?.trim())).toContain('Share…')
    wrapper!.unmount()
    document.body.innerHTML = ''

    const viewer = await menuOf('B', { role: 'viewer', shares: [{ pageId: 'B', role: 'editor' }] })
    expect(viewer.items().map((el) => el.textContent?.trim())).not.toContain('Share…')
  })

  it('closes the share dialog when its page leaves the tree', async () => {
    const { item, server, tree } = await menuOf('B')
    item('Share…').click()
    await flushPromises()
    expect(document.body.querySelector('[data-testid="share-dialog"]')).not.toBeNull()

    server.setPages(pages.filter((page) => page.id !== 'B'))
    await tree.load()
    await flushPromises()

    expect(document.body.querySelector('[data-testid="share-dialog"]')).toBeNull()
  })

  it('opens the share dialog for the page of the row', async () => {
    const { item } = await menuOf('B')

    item('Share…').click()
    await flushPromises()

    expect(document.body.querySelector('[data-testid="share-dialog"]')?.textContent).toContain(
      'Share “B”',
    )
  })

  it('opens with Shift+F10 too', async () => {
    const { key } = await mountTree()

    await key('B', 'F10', { shiftKey: true })
    await flushPromises()

    expect(document.body.querySelectorAll('[role="menuitem"]')).toHaveLength(8)
  })

  it('shows the icon of a page before its title, and sets one from the menu', async () => {
    const { item, row, server } = await menuOf('B', {
      pages: pages.map((page) => (page.id === 'A' ? { ...page, icon: '📅' } : page)),
    })
    expect(row('A').get('[data-testid="page-icon"]').text()).toBe('📅')
    expect(row('A').get('[data-testid="page-icon"]').attributes('aria-hidden')).toBe('true')
    expect(row('B').find('[data-testid="page-icon"]').exists()).toBe(false)

    item('Icon…').click()
    await flushPromises()
    const dialog = document.body.querySelector('[data-testid="icon-dialog"]')!
    expect(dialog.textContent).toContain('Icon of “B”')
    ;[...dialog.querySelectorAll('button')].find((el) => el.textContent?.trim() === '📚')!.click()
    await flushPromises()

    expect(server.writes()).toEqual([
      { method: 'PATCH', path: '/api/pages/B/icon', body: { icon: '📚', expectedVersion: 1 } },
    ])
    expect(row('B').get('[data-testid="page-icon"]').text()).toBe('📚')
    expect(document.body.querySelector('[data-testid="icon-dialog"]')).toBeNull()
  })

  it('renames from the menu', async () => {
    const { item, row } = await menuOf('B')

    item('Rename').click()
    await flushPromises()

    expect(row('B').find('input').exists()).toBe(true)
  })

  it('adds a subpage under the page, and opens the page', async () => {
    const { item, server } = await menuOf('B')

    item('Add subpage').click()
    await flushPromises()

    expect(server.writes()[0]).toMatchObject({
      method: 'POST',
      path: '/api/workspaces/w1/pages',
      body: { title: '', parentId: 'B' },
    })
  })

  it('opens the Move to dialog', async () => {
    const { item } = await menuOf('B')

    item('Move to…').click()
    await flushPromises()

    expect(document.body.querySelector('[role="dialog"]')?.textContent).toContain('Move “B” to')
  })

  it('stars the page from the menu, and offers to remove the star afterwards', async () => {
    const { item, server, key } = await menuOf('B')

    item('Add to favorites').click()
    await flushPromises()

    expect(server.writes()).toEqual([{ method: 'PUT', path: '/api/pages/B/favorite', body: {} }])
    await key('B', 'ContextMenu')
    await flushPromises()
    const again = [...document.body.querySelectorAll<HTMLElement>('[role="menuitem"]')].map((el) =>
      el.textContent?.trim(),
    )
    expect(again).toContain('Remove from favorites')
  })

  it('moves the page to the trash', async () => {
    const { item, server } = await menuOf('B')

    item('Move to trash').click()
    await flushPromises()
    expect(server.writes()).toEqual([])
    await answer('Move to trash')

    expect(server.writes()).toEqual([
      { method: 'POST', path: '/api/pages/B/trash', body: { expectedVersion: 1 } },
    ])
  })

  it('has a button on the row with the name of the page, for touch and screen readers', async () => {
    const { row } = await mountTree()

    expect(row('B').get('button[aria-label="Actions for B"]').attributes('tabindex')).toBe('-1')
  })
})

describe('SidebarTree: with a share (run 2.3)', () => {
  // A viewer of the workspace with an editor share on A: A and everything in it is theirs to change, nothing else is.
  const shared = { role: 'viewer' as const, shares: [{ pageId: 'A', role: 'editor' as const }] }
  const actions = (row: (id: string) => ReturnType<VueWrapper['get']>, id: string) =>
    row(id).find('button[aria-label^="Actions for"]').exists()

  it('offers the row menu on the shared page and below it, and nowhere else', async () => {
    const { row } = await mountTree({ ...shared, open: ['A'] })

    expect(actions(row, 'A')).toBe(true)
    expect(actions(row, 'A1')).toBe(true)
    expect(actions(row, 'A2')).toBe(true)
    expect(actions(row, 'B')).toBe(false)
    expect(wrapper!.findAll('button').map((b) => b.text())).not.toContain('New page')
  })

  it('lets them rename and add pages in the notebook, but not move or trash the notebook itself', async () => {
    const { key } = await mountTree({ ...shared, open: ['A'] })

    await key('A', 'ContextMenu')
    await flushPromises()
    const own = [...document.body.querySelectorAll<HTMLElement>('[role="menuitem"]')].map((el) =>
      el.textContent?.trim(),
    )
    expect(own).toEqual(['Rename', 'Icon…', 'Add subpage', 'Add to favorites', 'Make a to-do'])
  })

  it('lets them move and trash what is inside the notebook', async () => {
    const { key } = await mountTree({ ...shared, open: ['A'] })

    await key('A1', 'ContextMenu')
    await flushPromises()
    const inside = [...document.body.querySelectorAll<HTMLElement>('[role="menuitem"]')].map((el) =>
      el.textContent?.trim(),
    )
    expect(inside).toEqual([
      'Rename',
      'Icon…',
      'Add subpage',
      'Move to…',
      'Add to favorites',
      'Make a to-do',
      'Move to trash',
    ])
  })

  it('does not trash the notebook with the Delete key, and trashes a page inside it', async () => {
    const { key, server } = await mountTree({ ...shared, open: ['A'] })

    await key('A', 'Delete')
    expect(question()).toBeNull()
    await key('A2', 'Delete')
    await answer('Move to trash')

    expect(server.writes().map((w) => w.path)).toEqual(['/api/pages/A2/trash'])
  })

  it('does not take a page out of the notebook with the keyboard, nor into it from outside', async () => {
    const { key, server } = await mountTree({ ...shared, open: ['A'] })

    // Out: A1 outdents to the top level, which asks for the workspace role.
    await key('A1', 'ArrowLeft', { altKey: true })
    // Within the notebook it is fine: A2 goes up above A1.
    await key('A2', 'ArrowUp', { altKey: true })

    expect(server.writes().map((w) => [w.path, w.body.parentId])).toEqual([
      ['/api/pages/A2/move', 'A'],
    ])
  })

  it('drags what is inside the notebook, not the notebook', async () => {
    const { row } = await mountTree({ ...shared, open: ['A'] })

    expect(row('A1').attributes('draggable')).toBe('true')
    expect(row('A').attributes('draggable')).toBe('false')
    expect(row('B').attributes('draggable')).toBe('false')
  })

  it('shows a workspace that is only shared as its shared pages, with nothing to add at the top', async () => {
    const { row, tree } = await mountTree({
      role: null,
      pages: outline(['A', '  A1']),
      shares: [{ pageId: 'A', role: 'viewer' }],
      open: ['A'],
    })

    expect(tree.canEdit).toBe(false)
    expect(tree.roleOf('A1')).toBe('viewer')
    expect(actions(row, 'A')).toBe(false)
    expect(wrapper!.findAll('button').map((b) => b.text())).not.toContain('New page')
  })
})

describe('SidebarTree: to-dos (run 2.5)', () => {
  const withTodos = pages.map((page) =>
    page.id === 'B'
      ? { ...page, isTodo: true }
      : page.id === 'C'
        ? { ...page, isTodo: true, completedAt: '2026-12-01T10:00:00Z' }
        : page,
  )

  it("shows a to-do's state as an icon, not a control, and says it to a screen reader", async () => {
    const { row } = await mountTree({ pages: withTodos })

    expect(row('A').find('[data-testid="todo-state"]').exists()).toBe(false)
    expect(row('B').find('[data-testid="todo-state"]').exists()).toBe(true)
    expect(row('B').find('input').exists()).toBe(false)
    expect(row('B').text()).toBe('B, to-do')
    expect(row('C').text()).toBe('C, to-do, done')
    expect(row('C').find('.line-through').exists()).toBe(true)
    expect(row('B').find('.line-through').exists()).toBe(false)
  })

  it('makes a page a to-do from its menu', async () => {
    const context = await mountTree({ pages: withTodos })
    await context.key('A', 'ContextMenu')
    await flushPromises()
    const item = (text: string) =>
      [...document.body.querySelectorAll<HTMLElement>('[role="menuitem"]')].find(
        (el) => el.textContent?.trim() === text,
      )

    item('Make a to-do')!.click()
    await flushPromises()

    expect(context.server.writes()).toEqual([
      { method: 'PATCH', path: '/api/pages/A/todo', body: { isTodo: true } },
    ])
  })

  it('makes a to-do a normal page from its menu', async () => {
    const { key, server } = await mountTree({ pages: withTodos })
    await key('C', 'ContextMenu')
    await flushPromises()
    const item = [...document.body.querySelectorAll<HTMLElement>('[role="menuitem"]')].find(
      (el) => el.textContent?.trim() === 'Make a normal page',
    )

    item!.click()
    await flushPromises()

    expect(server.writes()).toEqual([
      { method: 'PATCH', path: '/api/pages/C/todo', body: { isTodo: false } },
    ])
  })
})
