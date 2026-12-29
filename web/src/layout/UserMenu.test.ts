import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { createAppI18n } from '../i18n'
import { forgetDevice } from '../push/devicePush'
import { useAuthStore } from '../stores/auth'
import { useOfflineStore } from '../stores/offline'
import { useTreeStore } from '../stores/tree'
import { fakeTree } from '../testing/treeFixtures'
import UserMenu from './UserMenu.vue'

// This device's reminders: the browser's subscription, which jsdom has none of.
vi.mock('../push/devicePush', async (original) => ({
  ...(await original<typeof import('../push/devicePush')>()),
  forgetDevice: vi.fn(),
}))

let wrapper: VueWrapper | null = null

beforeEach(() => {
  vi.mocked(forgetDevice).mockReset().mockResolvedValue(undefined)
  localStorage.clear()
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

async function menu(
  role: 'owner' | 'editor' | 'viewer' = 'owner',
  options: Parameters<typeof fakeTree>[0] = {},
) {
  const server = fakeTree({ ...options, role })
  const pinia = createPinia()
  setActivePinia(pinia)
  await useAuthStore().load()
  await useTreeStore().init()
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/login', name: 'login', component: { template: '<div />' } },
      { path: '/settings', name: 'settings', component: { template: '<div />' } },
      { path: '/admin', name: 'admin', component: { template: '<div />' } },
    ],
  })
  await router.push('/')
  const i18n = createAppI18n('en')
  const onNavigate = vi.fn()
  wrapper = mount(UserMenu, {
    props: { onNavigate },
    global: { plugins: [pinia, router, i18n] },
    attachTo: document.body,
  })

  const trigger = wrapper.get('button[aria-label$="account menu"]')
  const button = trigger.element as HTMLElement
  // The menu opens from the keyboard, as it does for anyone who cannot use a pointer.
  button.focus()
  await trigger.trigger('keydown', { key: 'ArrowDown' })
  await flushPromises()
  const items = () => [
    ...document.body.querySelectorAll<HTMLElement>('[role="menuitem"], [role="menuitemradio"]'),
  ]
  const item = (text: string) => items().find((el) => el.textContent?.trim().startsWith(text))!
  return { server, router, i18n, trigger, items, item, onNavigate }
}

describe('UserMenu', () => {
  it('shows who is signed in, on the button and inside the menu', async () => {
    const { trigger } = await menu()

    expect(trigger.text()).toContain('Jos')
    expect(document.body.textContent).toContain('Signed in as jos@example.com')
  })

  it('holds the settings, the administration and signing out, and nothing that is in the settings', async () => {
    const { items } = await menu()

    expect(items().map((el) => el.textContent?.trim())).toEqual([
      'Settings',
      'Administration',
      'Sign out',
      'Sign out everywhere',
    ])
  })

  it.each(['owner', 'viewer'] as const)(
    'opens the settings for anyone in the workspace (%s)',
    async (role) => {
      const { item, router, onNavigate } = await menu(role)

      item('Settings').click()
      await flushPromises()

      await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('settings'))
      expect(onNavigate).toHaveBeenCalledOnce()
    },
  )

  it('tells the administrator under Settings that a newer release is out', async () => {
    await menu('owner', {
      version: {
        version: '0.1.0',
        development: false,
        update: {
          version: '0.2.0',
          url: 'https://github.com/GotGeeks/Inkpact/releases/tag/v0.2.0',
        },
      },
    })

    const entry = document.body.querySelector<HTMLElement>('[data-testid="settings-item"]')!
    const hint = document.getElementById(entry.getAttribute('aria-describedby')!)
    expect(entry.textContent?.trim()).toBe('Settings')
    expect(hint?.textContent?.trim()).toBe('Inkpact 0.2.0 is out')
  })

  it('says nothing under Settings while there is no newer release', async () => {
    const { server } = await menu()

    const entry = document.body.querySelector<HTMLElement>('[data-testid="settings-item"]')!
    expect(entry.getAttribute('aria-describedby')).toBeNull()
    expect(document.body.textContent).not.toContain('is out')
    expect(
      server.fetch.mock.calls.filter(([path]) => String(path) === '/api/version'),
    ).toHaveLength(1)
  })

  it('does not ask for the version for someone who is not the administrator', async () => {
    const { server } = await menu('editor', { isAdmin: false })

    expect(server.fetch.mock.calls.some(([path]) => String(path) === '/api/version')).toBe(false)
  })

  it('leads the administrator to their page, and tells the drawer to make way', async () => {
    const { item, router, onNavigate } = await menu()

    const entry = item('Administration')
    expect(entry.getAttribute('aria-describedby')).toBeNull()
    entry.click()
    await flushPromises()

    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('admin'))
    expect(onNavigate).toHaveBeenCalledOnce()
  })

  it('has a dot and says so while something on the server needs the administrator', async () => {
    const { item } = await menu('owner', { attention: [{ code: 'backup_overdue' }] })

    const entry = item('Administration')
    const hint = document.getElementById(entry.getAttribute('aria-describedby')!)
    expect(hint?.textContent?.trim()).toBe('Something needs your attention')
  })

  it('has no such link for anyone else, and does not ask', async () => {
    const { items, server } = await menu('owner', { isAdmin: false })

    expect(items().some((el) => el.textContent?.trim() === 'Administration')).toBe(false)
    expect(server.fetch.mock.calls.some(([path]) => String(path).includes('/admin/'))).toBe(false)
  })

  it('signs out and goes to the login page', async () => {
    const { item, router, server } = await menu()
    server.fetch.mockClear()

    item('Sign out').click()
    await flushPromises()

    expect(server.writes().map((w) => w.path)).toEqual(['/api/auth/logout'])
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('login'))
  })

  it('removes the pages the server has from this device once signed out', async () => {
    const { item, router } = await menu()
    const forget = vi.spyOn(useOfflineStore(), 'forgetAccount').mockResolvedValue(3)

    item('Sign out').click()
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('login'))

    expect(forget).toHaveBeenCalledExactlyOnceWith('u1')
  })

  it('turns reminders off on this device once signed out, and still goes on when that fails', async () => {
    const { item, router } = await menu()
    const logged = vi.spyOn(console, 'error').mockImplementation(() => {})
    vi.mocked(forgetDevice).mockRejectedValue(new Error('no worker'))

    item('Sign out').click()
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('login'))

    expect(forgetDevice).toHaveBeenCalledOnce()
    expect(logged).toHaveBeenCalledWith(
      'Reminders could not be turned off on this device',
      expect.any(Error),
    )
  })

  it('still goes to the login page when the device could not be cleared', async () => {
    const { item, router } = await menu()
    const logged = vi.spyOn(console, 'error').mockImplementation(() => {})
    vi.spyOn(useOfflineStore(), 'forgetAccount').mockRejectedValue(new Error('blocked'))

    item('Sign out').click()
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('login'))
    expect(logged).toHaveBeenCalledWith('Cached pages could not be removed', expect.any(Error))
  })

  it('signs out everywhere', async () => {
    const { items, router, server } = await menu()

    items()
      .find((el) => el.textContent?.trim() === 'Sign out everywhere')!
      .click()
    await flushPromises()

    expect(server.writes().map((w) => w.path)).toEqual(['/api/auth/logout-everywhere'])
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('login'))
  })
})
