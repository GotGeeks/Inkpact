import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { RouterView } from 'vue-router'
import { mountAt } from '../testing/helpers'
import { fakeTree, outline } from '../testing/treeFixtures'
import type { PageNode } from '../tree/types'

const at = (day: number, hour: number) => new Date(2026, 11, day, hour, 0).toISOString()

function library(extra: Record<string, Partial<PageNode>> = {}): PageNode[] {
  const fields: Record<string, Partial<PageNode>> = {
    Late: { isTodo: true, dueAt: at(17, 9) },
    Soon: { isTodo: true, dueAt: at(18, 17) },
    Next: { isTodo: true, dueAt: at(22, 9) },
    Someday: { isTodo: true },
    Done: { isTodo: true, completedAt: at(17, 8) },
    Milk: { isTodo: true },
    ...extra,
  }
  return outline([
    'Work',
    '  Late',
    '  Soon',
    '  Next',
    '  Someday',
    '  Done',
    'Home',
    '  Milk',
    'Notes',
  ]).map((page) => ({ ...page, ...fields[page.id] }))
}

let wrapper: VueWrapper | null = null

beforeEach(() => {
  localStorage.clear()
  // Only the clock is fixed: the timers stay real, so the app's reads and the router run as they do.
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(2026, 11, 18, 10, 0))
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

async function open(
  path: string,
  options: Parameters<typeof fakeTree>[0],
  locale: 'en' | 'nl' = 'en',
) {
  const server = fakeTree(options)
  const mounted = await mountAt(RouterView, path, locale, { attach: true })
  wrapper = mounted.wrapper
  await vi.waitFor(() => expect(wrapper!.find('main h1').exists()).toBe(true))
  return { server, ...mounted }
}

const titlesIn = (section: string) =>
  wrapper!
    .get(`[data-testid="todos-${section}"]`)
    .findAll('li a')
    .map((a) => a.find('span').text())

describe('TodosView', () => {
  it('lists the to-dos in their sections, with the notebook each is in and its due date', async () => {
    await open('/todos', { pages: library() })
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="todos-overdue"]').exists()).toBe(true),
    )

    expect(wrapper!.get('main h1').text()).toBe('To-dos')
    expect(titlesIn('overdue')).toEqual(['Late'])
    expect(titlesIn('today')).toEqual(['Soon'])
    expect(titlesIn('upcoming')).toEqual(['Next'])
    expect(titlesIn('noDate')).toEqual(['Someday', 'Milk'])
    expect(wrapper!.get('[data-testid="todos-overdue"] h2').text()).toBe('Overdue 1')
    const soon = wrapper!.get('[data-testid="todos-today"] li')
    expect(soon.text()).toContain('in Work')
    expect(soon.get('[data-testid="todo-due"]').text()).toBe('Today, 5:00 PM')
    expect(
      wrapper!.get('[data-testid="todos-overdue"] [data-testid="todo-due"]').classes(),
    ).toContain('text-error')
  })

  it('shows the icon of a to-do that has one (issue 54)', async () => {
    await open('/todos', { pages: library({ Someday: { isTodo: true, icon: '📅' } }) })
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="todos-noDate"]').exists()).toBe(true),
    )

    const icons = wrapper!.findAll('[data-testid="todos-noDate"] [data-testid="page-icon"]')
    expect(icons.map((icon) => icon.text())).toEqual(['📅'])
  })

  it('keeps the done ones closed until asked, then shows them crossed out, fifty at a time', async () => {
    const many: Record<string, Partial<PageNode>> = {}
    const done = Array.from({ length: 52 }, (_, i) => `D${i}`)
    for (const [i, id] of done.entries())
      many[id] = { isTodo: true, completedAt: new Date(2026, 11, 1, 0, i).toISOString() }
    const pages = [
      ...library(),
      ...done.map((id, i) => ({
        id,
        parentId: 'Home',
        title: id,
        sortKey: `z${i}`,
        version: 1,
        updatedAt: '',
        ...many[id],
      })),
    ]
    await open('/todos', { pages })
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="todos-completed"]').exists()).toBe(true),
    )

    const toggle = wrapper!.get('[data-testid="todos-completed-toggle"]')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(wrapper!.find('#todos-completed-list').exists()).toBe(false)
    await toggle.trigger('click')

    const rows = () => wrapper!.findAll('#todos-completed-list li')
    expect(rows()).toHaveLength(50)
    // The most recently done first: Done (the 17th), then the last of the many.
    expect(rows()[0]!.text()).toContain('Done')
    expect(rows()[1]!.text()).toContain('D51')
    expect(rows()[0]!.find('.line-through').exists()).toBe(true)
    await wrapper!.get('[data-testid="todos-more"]').trigger('click')
    expect(rows()).toHaveLength(53)
    expect(wrapper!.find('[data-testid="todos-more"]').exists()).toBe(false)
  })

  it('narrows to the notebook in the address, and to all of them when it has no to-dos', async () => {
    await open('/todos?notebook=Home', { pages: library() })
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="todos-noDate"]').exists()).toBe(true),
    )

    expect(titlesIn('noDate')).toEqual(['Milk'])
    expect(wrapper!.find('[data-testid="todos-overdue"]').exists()).toBe(false)
    expect(wrapper!.get('[data-testid="todos-notebook"]').text()).toContain('Home')
    // Milk is in the notebook the list is narrowed to: it does not say so again.
    expect(wrapper!.get('[data-testid="todos-noDate"] li').text()).not.toContain('in Home')

    wrapper!.unmount()
    wrapper = null
    await open('/todos?notebook=Notes', { pages: library() })
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="todos-overdue"]').exists()).toBe(true),
    )
    expect(wrapper!.get('[data-testid="todos-notebook"]').text()).toContain('All folders')
  })

  it('chooses a notebook from the menu, and keeps it in the address', async () => {
    const { router } = await open('/todos', { pages: library() })
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="todos-notebook"]').exists()).toBe(true),
    )

    const trigger = wrapper!.get('[data-testid="todos-notebook"]').element as HTMLElement
    trigger.focus()
    trigger.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }))
    await flushPromises()
    const items = [...document.body.querySelectorAll<HTMLElement>('[role="menuitemradio"]')]
    expect(items.map((item) => item.textContent?.trim())).toEqual(['All folders', 'Work', 'Home'])
    items[1]!.click()

    await vi.waitFor(() => expect(router.currentRoute.value.fullPath).toBe('/todos?notebook=Work'))
    await vi.waitFor(() => expect(titlesIn('noDate')).toEqual(['Someday']))
  })

  it('ticks a to-do, which moves it to the done ones', async () => {
    const { server } = await open('/todos', { pages: library() })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="todos-today"]').exists()).toBe(true))
    server.setPages(library({ Soon: { isTodo: true, dueAt: at(18, 17), completedAt: at(18, 10) } }))

    const box = wrapper!.get<HTMLInputElement>(
      '[data-testid="todos-today"] [data-testid="todo-checkbox"]',
    )
    expect(box.attributes('aria-label')).toBe('Done: Soon')
    box.element.checked = true
    await box.trigger('change')
    await flushPromises()

    expect(server.writes().filter((write) => write.method === 'PATCH')).toEqual([
      { method: 'PATCH', path: '/api/pages/Soon/todo', body: { completed: true } },
    ])
    expect(wrapper!.find('[data-testid="todos-today"]').exists()).toBe(false)
    expect(wrapper!.get('[data-testid="todos-completed"] h2').text()).toContain('2')
  })

  it('keeps the focus in the list when a ticked to-do leaves it', async () => {
    const { server } = await open('/todos', { pages: library() })
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="todos-noDate"]').exists()).toBe(true),
    )
    const boxIn = (section: string) => [
      ...document.querySelectorAll<HTMLInputElement>(
        `[data-testid="todos-${section}"] [data-testid="todo-checkbox"]`,
      ),
    ]
    const tick = async (box: HTMLInputElement) => {
      box.focus()
      box.checked = true
      box.dispatchEvent(new Event('change'))
      await flushPromises()
    }

    // Someday goes; Milk took its place.
    const someday = { Someday: { isTodo: true, completedAt: at(18, 10) } }
    server.setPages(library(someday))
    await tick(boxIn('noDate')[0]!)
    expect(document.activeElement).toBe(boxIn('noDate')[0])
    expect(document.activeElement?.getAttribute('aria-label')).toBe('Done: Milk')

    // The last one of Overdue goes, and the section with it: the first of the next section took its place.
    server.setPages(library({ ...someday, Late: { isTodo: true, completedAt: at(18, 10) } }))
    await tick(boxIn('overdue')[0]!)
    expect(wrapper!.find('[data-testid="todos-overdue"]').exists()).toBe(false)
    expect(document.activeElement).toBe(boxIn('today')[0])
  })

  it('gives the focus to the title when the last open to-do is ticked', async () => {
    const pages = (completedAt?: string) =>
      outline(['Errand']).map((page) => ({ ...page, isTodo: true, completedAt }))
    const { server } = await open('/todos', { pages: pages() })
    await vi.waitFor(() =>
      expect(wrapper!.find('main [data-testid="todo-checkbox"]').exists()).toBe(true),
    )

    const box = wrapper!.get<HTMLInputElement>('main [data-testid="todo-checkbox"]').element
    box.focus()
    server.setPages(pages(at(18, 10)))
    box.checked = true
    box.dispatchEvent(new Event('change'))
    await flushPromises()

    expect(document.activeElement?.tagName).toBe('H1')
  })

  it('goes with the arrow keys from box to box, over the edge of a section, and opens with Enter', async () => {
    const { router } = await open('/todos', { pages: library() })
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="todos-noDate"]').exists()).toBe(true),
    )
    const boxes = [...document.querySelectorAll<HTMLElement>('main [data-testid="todo-checkbox"]')]
    const press = (key: string) =>
      document.activeElement!.dispatchEvent(
        new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }),
      )

    boxes[0]!.focus()
    for (const box of boxes.slice(1)) {
      press('ArrowDown')
      expect(document.activeElement).toBe(box)
    }
    expect(boxes.filter((box) => box.tabIndex === 0)).toHaveLength(1)

    press('Enter')
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('page'))
  })

  it('makes a new to-do in the chosen notebook and opens it with its title to type', async () => {
    const { server, router } = await open('/todos?notebook=Home', { pages: library() })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="todos-new"]').exists()).toBe(true))

    await wrapper!.get('[data-testid="todos-new"]').trigger('click')
    await flushPromises()

    expect(
      server.writes().find((write) => write.method === 'POST' && write.path.endsWith('/pages')),
    ).toEqual({
      method: 'POST',
      path: '/api/workspaces/w1/pages',
      body: { title: '', parentId: 'Home', afterId: null, beforeId: null, isTodo: true },
    })
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('page'))
  })

  it('makes a new to-do at the top level with all notebooks', async () => {
    const { server } = await open('/todos', { pages: library() })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="todos-new"]').exists()).toBe(true))

    await wrapper!.get('[data-testid="todos-new"]').trigger('click')
    await flushPromises()

    expect(server.writes().find((write) => write.path.endsWith('/pages'))?.body).toMatchObject({
      parentId: null,
      isTodo: true,
    })
  })

  it('lets someone who may only read see the to-dos, not tick or make them', async () => {
    await open('/todos', { pages: library(), role: 'viewer' })
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="todos-overdue"]').exists()).toBe(true),
    )

    expect(wrapper!.find('[data-testid="todos-new"]').exists()).toBe(false)
    expect(
      wrapper!
        .get('[data-testid="todos-overdue"] [data-testid="todo-checkbox"]')
        .attributes('disabled'),
    ).toBeDefined()
  })

  it('says when there are no to-dos', async () => {
    await open('/todos', { pages: outline(['Notes']) })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="todos-empty"]').exists()).toBe(true))

    expect(wrapper!.find('[data-testid="todos-notebook"]').exists()).toBe(false)
    expect(wrapper!.find('[data-testid="todos-new"]').exists()).toBe(true)
  })

  it('counts the overdue ones beside the overview’s entry in the sidebar', async () => {
    await open('/todos', { pages: library({ Next: { isTodo: true, dueAt: at(18, 9) } }) })

    const count = await vi.waitFor(() => wrapper!.get('[data-testid="todos-overdue-count"]'))
    expect(count.text()).toBe('22 overdue')
    expect(count.get('[aria-hidden="true"]').text()).toBe('2')
  })

  it('shows a small bell, in words for a screen reader, on the to-dos with a reminder (run 2.6)', async () => {
    await open('/todos', {
      pages: library({ Soon: { isTodo: true, dueAt: at(18, 17), reminder: true } }),
    })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="todos-today"]').exists()).toBe(true))

    const marks = wrapper!.findAll('[data-testid="todo-reminder"]')
    expect(marks).toHaveLength(1)
    expect(marks[0]!.element.closest('li')!.textContent).toContain('Soon')
    expect(marks[0]!.text()).toBe('Reminder on')
    // Part of the row's link, so the link says it too.
    expect(marks[0]!.element.closest('a')).not.toBeNull()
  })

  it('says it in Dutch', async () => {
    await open(
      '/todos',
      { pages: library({ Soon: { isTodo: true, dueAt: at(18, 17), reminder: true } }) },
      'nl',
    )
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="todos-overdue"]').exists()).toBe(true),
    )

    expect(wrapper!.get('main h1').text()).toBe('Taken')
    expect(wrapper!.get('[data-testid="todos-overdue"] h2').text()).toBe('Te laat 1')
    expect(wrapper!.get('[data-testid="todos-today"] [data-testid="todo-due"]').text()).toBe(
      'Vandaag, 17:00',
    )
    expect(wrapper!.get('[data-testid="todo-reminder"]').text()).toBe('Herinnering aan')
  })
})
