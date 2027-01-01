import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createAppI18n } from '../i18n'
import { useNotificationsStore } from '../stores/notifications'
import { useTreeStore } from '../stores/tree'
import { fakeTree, outline } from '../testing/treeFixtures'
import PageIconDialog from './PageIconDialog.vue'

const plain = outline(['Plans'])[0]!
const withIcon = { ...plain, icon: '📅' }

let wrapper: VueWrapper | null = null

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

async function open(page = plain, locale: 'en' | 'nl' = 'en') {
  const server = fakeTree({ pages: [page] })
  const pinia = createPinia()
  setActivePinia(pinia)
  await useTreeStore().init()
  const mounted = mount(PageIconDialog, {
    props: { page },
    global: { plugins: [pinia, createAppI18n(locale)] },
    attachTo: document.body,
  })
  wrapper = mounted
  await flushPromises()
  const dialog = document.body.querySelector<HTMLElement>('[data-testid="icon-dialog"]')!
  const button = (text: string) =>
    [...dialog.querySelectorAll('button')].find((el) => el.textContent?.trim() === text)!
  const save = async (text: string) => {
    const field = dialog.querySelector<HTMLInputElement>('input')!
    field.value = text
    field.dispatchEvent(new Event('input'))
    dialog.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }))
    await flushPromises()
  }
  return { server, dialog, button, save, mounted }
}

const written = (icon: string | null) => [
  { method: 'PATCH', path: '/api/pages/Plans/icon', body: { icon, expectedVersion: 1 } },
]

describe('PageIconDialog', () => {
  it('is closed without a page', () => {
    fakeTree({ pages: [] })
    wrapper = mount(PageIconDialog, {
      props: { page: null },
      global: { plugins: [createPinia(), createAppI18n('en')] },
    })
    expect(document.body.querySelector('[role="dialog"]')).toBeNull()
  })

  it('names the page, and sets an emoji that is typed or pasted, without the spaces around it', async () => {
    const { dialog, save, server, mounted } = await open()
    expect(dialog.textContent).toContain('Icon of “Plans”')

    await save(' 🧭 ')

    expect(server.writes()).toEqual(written('🧭'))
    expect(mounted.emitted('close')).toHaveLength(1)
    expect(mounted.emitted('changed')).toHaveLength(1)
    expect(useTreeStore().byId.get('Plans')?.icon).toBe('🧭')
  })

  it('sets one that is picked', async () => {
    const { button, server } = await open()

    button('📚').click()
    await flushPromises()

    expect(server.writes()).toEqual(written('📚'))
  })

  it('says what is wrong with anything else, stays open and sends nothing', async () => {
    const { dialog, save, server, mounted } = await open()

    await save('ab')

    const field = dialog.querySelector('input')!
    const error = dialog.querySelector('#page-icon-error')!
    expect(error.textContent?.trim()).toBe('Fill in one emoji, and nothing else.')
    expect(field.getAttribute('aria-invalid')).toBe('true')
    expect(field.getAttribute('aria-describedby')).toBe(error.id)
    expect(document.activeElement).toBe(field)
    expect(server.writes()).toEqual([])
    expect(mounted.emitted('close')).toBeUndefined()
  })

  it('takes the icon away, and offers that only when there is one', async () => {
    const without = await open()
    expect(without.dialog.querySelector('[data-testid="icon-remove"]')).toBeNull()
    wrapper!.unmount()

    const { dialog, server } = await open(withIcon)
    dialog.querySelector<HTMLButtonElement>('[data-testid="icon-remove"]')!.click()
    await flushPromises()

    expect(server.writes()).toEqual(written(null))
    expect(useTreeStore().byId.get('Plans')?.icon).toBeUndefined()
  })

  it('closes with Cancel, and sends nothing', async () => {
    const { button, server, mounted } = await open()

    button('Cancel').click()
    await flushPromises()

    expect(mounted.emitted('close')).toHaveLength(1)
    expect(server.writes()).toEqual([])
  })

  it('says a refusal of the server in a notice', async () => {
    const { save, server, mounted } = await open()
    server.failNext(400, 'icon_invalid', 'icon')

    await save('🧭')

    expect(useNotificationsStore().notices).toMatchObject([{ type: 'error', code: 'icon_invalid' }])
    expect(mounted.emitted('changed')).toBeUndefined()
  })

  it('speaks Dutch', async () => {
    const { dialog, save } = await open(withIcon, 'nl')

    await save('x')

    expect(dialog.textContent).toContain('Pictogram van “Plans”')
    expect(dialog.textContent).toContain('Vul één emoji in, en verder niets.')
    expect(dialog.textContent).toContain('Pictogram verwijderen')
  })
})
