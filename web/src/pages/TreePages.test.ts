import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { RouterView } from 'vue-router'
import { mountAt } from '../testing/helpers'
import { fakeTree, outline } from '../testing/treeFixtures'
import { toLocalInput } from '../todos/todo'

// Whether this device shows reminders (run 2.6): the bell's hint asks it; the rest of the module is the real one.
const devicePush = vi.hoisted(() => ({ showsReminders: vi.fn() }))
vi.mock('../push/devicePush', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../push/devicePush')>()),
  showsReminders: devicePush.showsReminders,
}))

let wrapper: VueWrapper | null = null

beforeEach(() => {
  localStorage.clear()
  devicePush.showsReminders.mockReset().mockResolvedValue(true)
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

async function open(
  path: string,
  options: Parameters<typeof fakeTree>[0],
  locale: 'en' | 'nl' = 'en',
) {
  const server = fakeTree(options)
  const mounted = await mountAt(RouterView, path, locale)
  wrapper = mounted.wrapper
  await flushPromises()
  await vi.waitFor(() => expect(wrapper!.find('main').text().length).toBeGreaterThan(0))
  return { server, ...mounted }
}

describe('PageView', () => {
  it('shows the title in its own field, above the editor', async () => {
    await open('/p/Notes', { pages: outline(['Notes']) })

    await vi.waitFor(() =>
      expect(
        (wrapper!.get('[data-testid="page-title"]').element as HTMLTextAreaElement).value,
      ).toBe('Notes'),
    )
    // The editor is loaded behind the title.
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="editor"]').exists()).toBe(true))
    // The trash banner is not there; the sync pill is the page's other status.
    expect(wrapper!.find('main [role="status"]:not([data-testid="sync-status"])').exists()).toBe(
      false,
    )
  })

  it('offers "Untitled" as the placeholder of a page with no title', async () => {
    await open('/p/x', { pages: [{ ...outline(['x'])[0]!, title: '' }] })

    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-title"]').exists()).toBe(true))
    expect((wrapper!.get('[data-testid="page-title"]').element as HTMLTextAreaElement).value).toBe(
      '',
    )
    expect(wrapper!.get('[data-testid="page-title"]').attributes('placeholder')).toBe('Untitled')
  })

  it('says when a page cannot be found, and leads back', async () => {
    await open('/p/ghost', { pages: outline(['Notes']) })

    await vi.waitFor(() =>
      expect(wrapper!.get('main h1').text()).toBe('This page could not be found'),
    )
    expect(wrapper!.get('main a').attributes('href')).toBe('/')
  })

  it('says a page is in the trash and offers to restore it', async () => {
    const { server } = await open('/p/Old', {
      pages: [],
      trash: outline(['Old']).map((p) => ({ ...p, deletedAt: '2026-10-25T10:00:00Z' })),
    })

    await vi.waitFor(() =>
      expect(wrapper!.get('main [role="status"]').text()).toContain('This page is in the trash.'),
    )
    await wrapper!.get('main [role="status"] button').trigger('click')
    await flushPromises()

    // Opening the page was recorded, then the restore was asked for.
    expect(server.writes()).toEqual([
      { method: 'POST', path: '/api/pages/Old/visit', body: {} },
      { method: 'POST', path: '/api/pages/Old/restore', body: {} },
    ])
  })

  it('records the visit once when a page opens, and has a star that stars it', async () => {
    const { server } = await open('/p/Notes', { pages: outline(['Notes']) })
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="favorite-toggle"]').exists()).toBe(true),
    )

    expect(server.writes()).toEqual([{ method: 'POST', path: '/api/pages/Notes/visit', body: {} }])

    await wrapper!.get('[data-testid="favorite-toggle"]').trigger('click')
    await flushPromises()

    expect(wrapper!.get('[data-testid="favorite-toggle"]').attributes('aria-pressed')).toBe('true')
    expect(server.writes().map((w) => `${w.method} ${w.path}`)).toEqual([
      'POST /api/pages/Notes/visit',
      'PUT /api/pages/Notes/favorite',
    ])
  })

  it('says when only a page above is in the trash, and does not offer to restore this one', async () => {
    await open('/p/Child', { pages: outline(['Parent/', '  Child']), hidden: ['Child'] })

    await vi.waitFor(() => expect(wrapper!.find('main [role="status"]').exists()).toBe(true))

    expect(wrapper!.get('main [role="status"]').text()).toContain(
      'A folder this page is in is in the trash.',
    )
    expect(wrapper!.find('main [role="status"] button').exists()).toBe(false)
  })

  it('offers no restore to a viewer', async () => {
    await open('/p/Old', {
      pages: [],
      role: 'viewer',
      trash: outline(['Old']).map((p) => ({ ...p, deletedAt: '2026-10-25T10:00:00Z' })),
    })

    await vi.waitFor(() => expect(wrapper!.find('main [role="status"]').exists()).toBe(true))
    expect(wrapper!.find('main [role="status"] button').exists()).toBe(false)
  })
})

describe('PageView: the role on the page, not in the workspace (run 2.3)', () => {
  const title = () => wrapper!.get('[data-testid="page-title"]')
  const shared = (pageId: string) => ({
    shareId: 's1',
    pageId,
    title: pageId,
    workspaceId: 'w2',
    workspaceName: 'Club',
    role: 'editor' as const,
    sharedBy: 'Mira',
    sharedAt: '2026-12-01T10:00:00Z',
  })

  it('can be edited with an editor share, though the workspace role is viewer', async () => {
    await open('/p/Notes', {
      pages: outline(['Notes']),
      role: 'viewer',
      pageRoles: { Notes: 'editor' },
    })

    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-title"]').exists()).toBe(true))
    expect(title().attributes('readonly')).toBeUndefined()
  })

  it('cannot be edited with a viewer share, and for someone with no role in the workspace', async () => {
    await open('/p/Notes', {
      pages: outline(['Notes']),
      role: null,
      pageRoles: { Notes: 'viewer' },
    })

    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-title"]').exists()).toBe(true))
    expect(title().attributes('readonly')).toBeDefined()
  })

  it('has no Leave for a page that is not shared with the person', async () => {
    await open('/p/Notes', { pages: outline(['Notes']) })

    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-title"]').exists()).toBe(true))
    expect(wrapper!.find('[data-testid="page-leave"]').exists()).toBe(false)
  })

  it('gives up a page that was shared with the person, after asking, and goes to the start page', async () => {
    const { server, router } = await open('/p/Notes', {
      pages: outline(['Notes']),
      role: null,
      pageRoles: { Notes: 'editor' },
      shared: [shared('Notes')],
    })

    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-leave"]').exists()).toBe(true))
    await wrapper!.get('[data-testid="page-leave"]').trigger('click')
    await flushPromises()
    const confirm = [
      ...document.body.querySelectorAll<HTMLButtonElement>(
        '[data-testid="leave-share-dialog"] button',
      ),
    ].find((button) => button.textContent?.trim() === 'Leave')!
    confirm.click()
    await flushPromises()

    expect(server.writes().map((w) => `${w.method} ${w.path}`)).toContain(
      'DELETE /api/pages/Notes/shares/s1',
    )
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
  })
})

describe('PageView: sharing (run 2.3)', () => {
  const shareButton = () => wrapper!.find('[data-testid="page-share"]')
  const ready = () =>
    vi.waitFor(() => expect(wrapper!.find('[data-testid="page-title"]').exists()).toBe(true))

  it.each(['owner', 'editor'] as const)('has Share for an %s of the workspace', async (role) => {
    await open('/p/Notes', { pages: outline(['Notes']), role })
    await ready()

    expect(shareButton().text()).toBe('Share')
    expect(shareButton().attributes('aria-label')).toBe('Share “Notes”')
  })

  it('opens the dialog of the page', async () => {
    await open('/p/Notes', { pages: outline(['Notes']) })
    await ready()

    await shareButton().trigger('click')
    await flushPromises()

    expect(document.body.querySelector('[data-testid="share-dialog"]')?.textContent).toContain(
      'Share “Notes”',
    )
  })

  it('closes the dialog when another page is shown', async () => {
    const { router } = await open('/p/Notes', { pages: outline(['Notes', 'Plans']) })
    await ready()
    await shareButton().trigger('click')
    await flushPromises()
    expect(document.body.querySelector('[data-testid="share-dialog"]')).not.toBeNull()

    await router.push('/p/Plans')
    await flushPromises()
    await vi.waitFor(() =>
      expect(document.body.querySelector('[data-testid="share-dialog"]')).toBeNull(),
    )
  })

  it('has no Share for a viewer of the workspace, even with an editor share on the page', async () => {
    await open('/p/Notes', {
      pages: outline(['Notes']),
      role: 'viewer',
      pageRoles: { Notes: 'editor' },
    })
    await ready()

    expect(shareButton().exists()).toBe(false)
  })

  it('has no Share for someone who is not in the workspace', async () => {
    await open('/p/Notes', {
      pages: outline(['Notes']),
      role: null,
      pageRoles: { Notes: 'editor' },
    })
    await ready()

    expect(shareButton().exists()).toBe(false)
  })
})

describe('the icon of a page (issue 54)', () => {
  const pages = outline(['Work', 'Home']).map((page) =>
    page.id === 'Home' ? page : { ...page, icon: '💼' },
  )
  const iconButton = () => wrapper!.find('[data-testid="page-icon-button"]')
  const addButton = () => wrapper!.find('[data-testid="add-icon-button"]')
  const dialog = () => document.body.querySelector<HTMLElement>('[data-testid="icon-dialog"]')
  const titled = () =>
    vi.waitFor(() => expect(wrapper!.find('[data-testid="page-title"]').exists()).toBe(true))

  it('is before the title, where it is changed', async () => {
    const { server } = await open('/p/Work', { pages })
    await titled()

    expect(iconButton().text()).toBe('💼')
    expect(iconButton().attributes('aria-label')).toBe('Change the icon 💼')
    expect(addButton().exists()).toBe(false)

    await iconButton().trigger('click')
    await flushPromises()
    dialog()!.querySelector<HTMLButtonElement>('[data-testid="icon-remove"]')!.click()
    await flushPromises()

    expect(server.writes().at(-1)).toMatchObject({
      path: '/api/pages/Work/icon',
      body: { icon: null },
    })
    expect(iconButton().exists()).toBe(false)
    expect(addButton().exists()).toBe(true)
  })

  it('is added with a button below the title when there is none', async () => {
    await open('/p/Home', { pages })
    await titled()
    expect(iconButton().exists()).toBe(false)
    expect(addButton().text()).toBe('Add icon')

    await addButton().trigger('click')
    await flushPromises()
    ;[...dialog()!.querySelectorAll('button')]
      .find((el) => el.textContent?.trim() === '🏠')!
      .click()
    await flushPromises()

    expect(iconButton().text()).toBe('🏠')
    expect(dialog()).toBeNull()
  })

  it('is shown to someone who may only read, who cannot change it', async () => {
    await open('/p/Work', { pages, role: 'viewer' })
    await titled()

    expect(wrapper!.get('[data-testid="page-icon"]').text()).toBe('💼')
    expect(iconButton().exists()).toBe(false)
    expect(addButton().exists()).toBe(false)
  })

  it('closes the dialog when another page is shown', async () => {
    const { router } = await open('/p/Work', { pages })
    await titled()
    await iconButton().trigger('click')
    await flushPromises()
    expect(dialog()).not.toBeNull()

    await router.push('/p/Home')
    await vi.waitFor(() => expect(dialog()).toBeNull())
  })

  it('says it in Dutch', async () => {
    await open('/p/Home', { pages }, 'nl')
    await titled()
    expect(addButton().text()).toBe('Pictogram toevoegen')
  })
})

/** The field of the due date on a to-do's page, opened from the date, or from "Add due date" when there is none. */
async function dueField(from: 'add' | 'change') {
  // In the document, or nothing in it can have the focus.
  if (!wrapper!.element.isConnected) document.body.append(wrapper!.element)
  await wrapper!.get(`[data-testid="page-todo-due-${from}"]`).trigger('click')
  await flushPromises()
  return wrapper!.get<HTMLInputElement>('#page-todo-due')
}

describe('To-dos (run 2.5)', () => {
  const PAST = '2020-01-06T09:30:00.000Z'
  const FUTURE = '2099-03-01T09:30:00.000Z'
  const groceries = outline(['Home/', '  Milk', '  Bread', '  Notes']).map((page) =>
    page.id === 'Milk'
      ? { ...page, isTodo: true, dueAt: PAST }
      : page.id === 'Bread'
        ? { ...page, isTodo: true, completedAt: '2026-12-01T10:00:00Z', dueAt: FUTURE }
        : page,
  )

  it('makes a page a to-do with the button beside the star, and a to-do a page again', async () => {
    const { server } = await open('/p/Notes', { pages: groceries })
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="page-todo-toggle"]').exists()).toBe(true),
    )

    const toggle = wrapper!.get('[data-testid="page-todo-toggle"]')
    expect(toggle.attributes('aria-pressed')).toBe('false')
    expect(toggle.attributes('aria-label')).toBe('To-do')
    expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(false)
    await toggle.trigger('click')
    await flushPromises()

    expect(server.writes().filter((write) => write.method === 'PATCH')).toEqual([
      { method: 'PATCH', path: '/api/pages/Notes/todo', body: { isTodo: true } },
    ])
  })

  it("shows a to-do's line under its title: done, and its due date as this browser's time", async () => {
    await open('/p/Bread', { pages: groceries })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    expect(wrapper!.get('[data-testid="page-todo-toggle"]').attributes('aria-pressed')).toBe('true')
    expect(wrapper!.get<HTMLInputElement>('[data-testid="page-todo-done"]').element.checked).toBe(
      true,
    )
    // The date is written as in the lists; the browser's own field is there once it is pressed.
    expect(wrapper!.find('#page-todo-due').exists()).toBe(false)
    expect(wrapper!.get('[data-testid="page-todo-due-change"]').text()).toMatch(/Mar.*2099/)
    const due = await dueField('change')
    expect(due.attributes('type')).toBe('datetime-local')
    expect(due.element.value).toBe(toLocalInput(FUTURE))
    expect(wrapper!.get('[data-testid="page-title"]').classes()).toContain('line-through')
  })

  it('sets the due date when the field is left with a whole date and time, and clears it', async () => {
    const { server } = await open('/p/Bread', { pages: groceries })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    const due = await dueField('change')
    await due.setValue('2099-04-02T08:15')
    await due.trigger('change')
    await due.trigger('keydown', { key: 'Enter' })
    await flushPromises()
    expect(wrapper!.find('#page-todo-due').exists()).toBe(false)
    expect(document.activeElement).toBe(
      wrapper!.get('[data-testid="page-todo-due-change"]').element,
    )
    await wrapper!.get('[data-testid="page-todo-clear"]').trigger('click')
    await flushPromises()
    expect(document.activeElement).toBe(wrapper!.get('[data-testid="page-todo-due-add"]').element)

    expect(server.writes().filter((write) => write.method === 'PATCH')).toEqual([
      {
        method: 'PATCH',
        path: '/api/pages/Bread/todo',
        body: { dueAt: new Date(2099, 3, 2, 8, 15).toISOString() },
      },
      { method: 'PATCH', path: '/api/pages/Bread/todo', body: { dueAt: null } },
    ])
  })

  it('closes the field of the due date when it is left or on Escape, and keeps it open for half a date', async () => {
    const { server } = await open('/p/Bread', { pages: groceries })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    let due = await dueField('change')
    expect(document.activeElement).toBe(due.element)
    // The window loses the focus, as for a phone's own calendar: the field keeps it, and stays.
    await due.trigger('blur')
    expect(wrapper!.find('#page-todo-due').exists()).toBe(true)
    due.element.blur()
    await flushPromises()
    expect(wrapper!.find('#page-todo-due').exists()).toBe(false)

    due = await dueField('change')
    const validity = vi.spyOn(due.element, 'validity', 'get')
    validity.mockReturnValue({ badInput: true } as ValidityState)
    due.element.blur()
    await flushPromises()
    expect(wrapper!.get('#page-todo-due-error').text()).toBe('Choose a whole date and time.')
    expect(due.attributes('aria-invalid')).toBe('true')

    await due.trigger('keydown', { key: 'Escape' })
    await flushPromises()
    expect(wrapper!.find('#page-todo-due').exists()).toBe(false)
    expect(document.activeElement).toBe(
      wrapper!.get('[data-testid="page-todo-due-change"]').element,
    )
    expect(server.writes().filter((write) => write.method === 'PATCH')).toEqual([])
  })

  it.each(['Enter', 'Escape'])(
    'saves the due date once on %s, also where the field has not said that it changed (Safari)',
    async (key) => {
      const { server } = await open('/p/Bread', { pages: groceries })
      await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

      const due = await dueField('change')
      await due.setValue('2099-04-02T08:15')
      await due.trigger('keydown', { key })
      await flushPromises()

      expect(wrapper!.find('#page-todo-due').exists()).toBe(false)
      expect(server.writes().filter((write) => write.method === 'PATCH')).toEqual([
        {
          method: 'PATCH',
          path: '/api/pages/Bread/todo',
          body: { dueAt: new Date(2099, 3, 2, 8, 15).toISOString() },
        },
      ])
    },
  )

  it('opens the calendar for a click, and only the field for the keyboard', async () => {
    const showPicker = vi.fn()
    HTMLInputElement.prototype.showPicker = showPicker
    const undated = groceries.map((page) => ({ ...page, dueAt: undefined }))
    await open('/p/Milk', { pages: undated })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    await wrapper!.get('[data-testid="page-todo-due-add"]').trigger('click', { detail: 0 })
    await flushPromises()
    expect(showPicker).not.toHaveBeenCalled()
    await wrapper!.get('#page-todo-due').trigger('keydown', { key: 'Escape' })
    await flushPromises()

    await wrapper!.get('[data-testid="page-todo-due-add"]').trigger('click', { detail: 1 })
    await flushPromises()
    expect(showPicker).toHaveBeenCalledOnce()
  })

  it('unticks a to-do on its page, and says when its time has passed', async () => {
    const { server } = await open('/p/Milk', { pages: groceries })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    expect(wrapper!.get('[data-testid="page-todo"]').text()).toContain('Overdue:')
    const done = wrapper!.get<HTMLInputElement>('[data-testid="page-todo-done"]')
    done.element.checked = true
    await done.trigger('change')
    await flushPromises()

    expect(server.writes().filter((write) => write.method === 'PATCH')).toEqual([
      { method: 'PATCH', path: '/api/pages/Milk/todo', body: { completed: true } },
    ])
  })

  it('lets someone who may only read see a to-do, not change it', async () => {
    await open('/p/Bread', { pages: groceries, role: 'viewer' })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    expect(wrapper!.find('[data-testid="page-todo-toggle"]').exists()).toBe(false)
    expect(wrapper!.get('[data-testid="page-todo-done"]').attributes('disabled')).toBeDefined()
    expect(wrapper!.get('[data-testid="page-todo-due-pill"]').text()).toMatch(/Mar.*2099/)
    expect(wrapper!.find('[data-testid="page-todo-due-change"]').exists()).toBe(false)
    expect(wrapper!.find('[data-testid="page-todo-clear"]').exists()).toBe(false)
  })
})

describe('the bell (run 2.6)', () => {
  const FUTURE = '2099-03-01T09:30:00.000Z'
  const home = outline(['Home', '  Milk', '  Eggs', '  Bread']).map((page) =>
    page.id === 'Milk'
      ? { ...page, isTodo: true, dueAt: FUTURE }
      : page.id === 'Eggs'
        ? { ...page, isTodo: true }
        : page.id === 'Bread'
          ? { ...page, isTodo: true, dueAt: FUTURE, reminder: true }
          : page,
  )
  const bell = () => wrapper!.get('[data-testid="page-todo-reminder"]')
  const hint = () => wrapper!.find('[data-testid="page-todo-device-off"]')
  const reminderWrites = (server: { writes: () => { method: string; path: string }[] }) =>
    server.writes().filter((write) => write.path.endsWith('/reminder'))

  it('is on a to-do with a due date, pressed when the person has a reminder, and on none without one', async () => {
    await open('/p/Bread', { pages: home })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))
    expect(bell().attributes('aria-pressed')).toBe('true')
    expect(bell().attributes('aria-label')).toBe('Remind me')
    wrapper!.unmount()

    await open('/p/Milk', { pages: home })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))
    expect(bell().attributes('aria-pressed')).toBe('false')
    wrapper!.unmount()

    await open('/p/Eggs', { pages: home })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))
    expect(wrapper!.find('[data-testid="page-todo-reminder"]').exists()).toBe(false)
  })

  it('turns the reminder on and off, and says nothing more when this device shows reminders', async () => {
    const { server } = await open('/p/Milk', { pages: home })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    await bell().trigger('click')
    await flushPromises()
    expect(bell().attributes('aria-pressed')).toBe('true')
    expect(devicePush.showsReminders).toHaveBeenCalledOnce()
    expect(hint().exists()).toBe(false)
    await bell().trigger('click')
    await flushPromises()

    expect(bell().attributes('aria-pressed')).toBe('false')
    expect(reminderWrites(server)).toEqual([
      { method: 'PUT', path: '/api/pages/Milk/reminder', body: {} },
      { method: 'DELETE', path: '/api/pages/Milk/reminder', body: {} },
    ])
  })

  it('leads to Settings when it is turned on and this device shows no reminders, until it is off', async () => {
    devicePush.showsReminders.mockResolvedValue(false)
    const { router } = await open('/p/Milk', { pages: home })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    await bell().trigger('click')
    await flushPromises()
    expect(hint().text()).toContain('This device does not show reminders.')
    const link = hint().get('a')
    expect(link.text()).toBe('Turn them on in Settings')
    expect(link.attributes('href')).toBe(router.resolve({ name: 'settingsReminders' }).href)

    await bell().trigger('click')
    await flushPromises()
    expect(hint().exists()).toBe(false)
  })

  it('does not ask the device when the page opens with the bell on', async () => {
    devicePush.showsReminders.mockResolvedValue(false)
    await open('/p/Bread', { pages: home })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))
    await flushPromises()

    expect(devicePush.showsReminders).not.toHaveBeenCalled()
    expect(hint().exists()).toBe(false)
  })

  it('says nothing when whether the device shows reminders cannot be told', async () => {
    devicePush.showsReminders.mockRejectedValue(new TypeError('Failed to fetch'))
    await open('/p/Milk', { pages: home })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    await bell().trigger('click')
    await flushPromises()

    expect(bell().attributes('aria-pressed')).toBe('true')
    expect(hint().exists()).toBe(false)
  })

  it('comes on with a first due date, which reminds the one who sets it, and asks the device then', async () => {
    devicePush.showsReminders.mockResolvedValue(false)
    const { server } = await open('/p/Eggs', { pages: home })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))
    const dueAt = new Date(2099, 3, 2, 8, 15).toISOString()
    // What the tree reads after the change: the server turned the reminder on for the one who set the date.
    server.setPages(
      home.map((page) => (page.id === 'Eggs' ? { ...page, dueAt, reminder: true } : page)),
    )

    const due = await dueField('add')
    await due.setValue('2099-04-02T08:15')
    await due.trigger('change')
    await flushPromises()

    expect(bell().attributes('aria-pressed')).toBe('true')
    expect(hint().exists()).toBe(true)
  })

  it('is there for someone who may only read the page, who may turn it on', async () => {
    const { server } = await open('/p/Milk', { pages: home, role: 'viewer' })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    await bell().trigger('click')
    await flushPromises()

    expect(reminderWrites(server)).toEqual([
      { method: 'PUT', path: '/api/pages/Milk/reminder', body: {} },
    ])
  })

  it('is not there for a to-do in the trash', async () => {
    await open('/p/Old', {
      pages: home,
      trash: [{ ...outline(['Old'])[0]!, isTodo: true, dueAt: FUTURE }],
    })
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    expect(wrapper!.find('[data-testid="page-todo-reminder"]').exists()).toBe(false)
  })

  it('says it in Dutch', async () => {
    devicePush.showsReminders.mockResolvedValue(false)
    await open('/p/Milk', { pages: home }, 'nl')
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-todo"]').exists()).toBe(true))

    expect(bell().attributes('aria-label')).toBe('Herinner me')
    await bell().trigger('click')
    await flushPromises()
    expect(hint().text()).toContain('Dit apparaat toont geen herinneringen.')
    expect(hint().get('a').text()).toBe('Zet ze aan in Instellingen')
  })
})

describe('TrashView', () => {
  const trashed = outline(['Old', 'Older']).map((p, i) => ({
    ...p,
    deletedAt: `2026-10-2${5 - i}T10:00:00Z`,
  }))

  it('lists what is in the trash, with when it was moved there, in the language of the page', async () => {
    await open('/trash', { pages: [], trash: trashed })

    await vi.waitFor(() =>
      expect(wrapper!.findAll('[data-testid="trash-list"] li')).toHaveLength(2),
    )
    const text = wrapper!.get('[data-testid="trash-list"]').text()
    expect(text).toContain('Old')
    expect(text).toMatch(/Moved to the trash .*2026/)
  })

  it('shows the icon of a page, and the sign of a page for one without', async () => {
    await open('/trash', { pages: [], trash: [{ ...trashed[0]!, icon: '📅' }, trashed[1]!] })

    await vi.waitFor(() =>
      expect(wrapper!.findAll('[data-testid="trash-list"] li')).toHaveLength(2),
    )
    const [first, second] = wrapper!.findAll('[data-testid="trash-list"] li')
    expect(first!.get('[data-testid="page-icon"]').text()).toBe('📅')
    expect(second!.find('[data-testid="page-icon"]').exists()).toBe(false)
    expect(second!.find('svg').exists()).toBe(true)
  })

  it('formats the date for a Dutch page', async () => {
    await open('/trash', { pages: [], trash: trashed }, 'nl')

    await vi.waitFor(() => expect(wrapper!.find('[data-testid="trash-list"]').exists()).toBe(true))
    expect(wrapper!.get('[data-testid="trash-list"]').text()).toMatch(
      /Naar de prullenbak verplaatst op .*okt.*2026/,
    )
  })

  it('says when the trash is empty', async () => {
    await open('/trash', { pages: [], trash: [] })

    await vi.waitFor(() => expect(wrapper!.get('main').text()).toContain('The trash is empty.'))
    expect(wrapper!.find('[data-testid="trash-list"]').exists()).toBe(false)
  })

  it('restores a page with its button, which names the page', async () => {
    const { server } = await open('/trash', { pages: [], trash: trashed })
    await vi.waitFor(() =>
      expect(wrapper!.find('button[aria-label="Restore Older"]').exists()).toBe(true),
    )

    await wrapper!.get('button[aria-label="Restore Older"]').trigger('click')
    await flushPromises()

    expect(server.writes()).toEqual([
      { method: 'POST', path: '/api/pages/Older/restore', body: {} },
    ])
  })

  it('offers no restore to a viewer', async () => {
    await open('/trash', { pages: [], trash: trashed, role: 'viewer' })

    await vi.waitFor(() => expect(wrapper!.find('[data-testid="trash-list"]').exists()).toBe(true))
    expect(wrapper!.findAll('[data-testid="trash-list"] button')).toHaveLength(0)
  })
})

describe('StartPage', () => {
  it('creates a page and goes to it', async () => {
    const { server, router } = await open('/', { pages: [] })
    await vi.waitFor(() =>
      expect(wrapper!.findAll('main button').some((button) => button.text() === 'New page')).toBe(
        true,
      ),
    )

    await wrapper!
      .findAll('main button')
      .find((button) => button.text() === 'New page')!
      .trigger('click')
    await flushPromises()

    expect(server.writes()[0]).toMatchObject({
      method: 'POST',
      path: '/api/workspaces/w1/pages',
      body: { title: '', parentId: null },
    })
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('page'))
  })
})
