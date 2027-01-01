import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createAppI18n } from '../i18n'
import { useTagsStore } from '../stores/tags'
import PageTagsDialog from './PageTagsDialog.vue'
import type { TagRef } from './types'

const tag = (name: string): TagRef => ({ id: `id-${name}`, name })

let wrapper: VueWrapper | null = null

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
})

/** The dialog with these tags on the page, in a workspace with those. */
async function open(tags: string[], workspace: string[] | 'unread' | 'failed') {
  setActivePinia(createPinia())
  const store = useTagsStore()
  store.ensureLoaded = vi.fn(async () => {
    if (workspace === 'failed') {
      store.loadError = 'unknown'
      throw new Error('unknown')
    }
  })
  if (Array.isArray(workspace)) {
    store.items = workspace.map((name) => ({ ...tag(name), pageCount: 1 }))
    store.loaded = true
  }
  const mounted = mount(PageTagsDialog, {
    props: { open: true, tags: tags.map(tag) },
    attachTo: document.body,
    global: { plugins: [createAppI18n('en')] },
  })
  wrapper = mounted
  await flushPromises()
  return mounted
}

const dialog = () => document.body.querySelector<HTMLElement>('[data-testid="tags-dialog"]')!
const options = () => [...dialog().querySelectorAll<HTMLElement>('[role="option"]')]
const names = () => options().map((option) => option.textContent!.trim())
const said = () => dialog().querySelector('[role="status"]')!.textContent!.trim()

async function type(text: string) {
  const field = dialog().querySelector('input')!
  field.value = text
  field.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()
}

async function press(key: string) {
  dialog()
    .querySelector('input')!
    .dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }))
  await flushPromises()
}

describe('PageTagsDialog', () => {
  it('has the page’s own tags first, and nothing moves when they are taken off or others put on', async () => {
    const mounted = await open(['Work'], ['Books', 'Home', 'Work'])
    expect(names()).toEqual(['Work', 'Books', 'Home'])

    options()[2]!.click()
    await mounted.setProps({ tags: [tag('Work'), tag('Home')] })
    options()[0]!.click()
    await mounted.setProps({ tags: [tag('Home')] })

    expect(names()).toEqual(['Work', 'Books', 'Home'])
    expect(mounted.emitted('toggle')).toEqual([[tag('Home')], [tag('Work')]])
  })

  it('brings a tag that was typed to the top, where it is seen, also one that is new', async () => {
    const mounted = await open(['Work'], ['Books', 'Home', 'Work'])

    await type('hom')
    // "Create" is first, as "hom" is not a tag yet.
    await press('ArrowDown')
    await press('Enter')
    await mounted.setProps({ tags: [tag('Work'), tag('Home')] })
    expect(names()).toEqual(['Home', 'Work', 'Books'])

    await type(' Travel ')
    await press('Enter')
    expect(mounted.emitted('toggle')!.at(-1)).toEqual([{ id: null, name: 'Travel' }])
    await mounted.setProps({ tags: [tag('Work'), tag('Home'), tag('Travel')] })
    expect(names()).toEqual(['Travel', 'Home', 'Work', 'Books'])
  })

  it('closes with Enter when nothing is typed, and takes no tag off', async () => {
    const mounted = await open(['Work'], ['Work'])

    await press('Enter')

    expect(mounted.emitted('close')).toHaveLength(1)
    expect(mounted.emitted('toggle')).toBeUndefined()
  })

  it('says what was done, and how many tags match what is typed', async () => {
    const mounted = await open(['Work'], ['Home', 'Work', 'Workout'])

    options()[0]!.click()
    await mounted.setProps({ tags: [] })
    expect(said()).toBe('Tag Work removed')
    options()[1]!.click()
    await mounted.setProps({ tags: [tag('Home')] })
    expect(said()).toBe('Tag Home added')

    await type('work')
    expect(said()).toBe('2 tags')
  })

  it('says when there are no tags, while they are read, and when that failed', async () => {
    await open([], [])
    expect(dialog().textContent).toContain('There are no tags yet. Type a name')
    wrapper!.unmount()

    await open([], 'unread')
    expect(dialog().textContent).toContain('Loading tags…')
    wrapper!.unmount()

    await open([], 'failed')
    expect(dialog().textContent).toContain('You can still type a name.')
    await type('Home')
    expect(names()).toEqual(['Create tag “Home”'])
  })

  it('starts again each time it opens', async () => {
    const mounted = await open([], ['Home', 'Work'])
    await type('work')

    await mounted.setProps({ open: false })
    await mounted.setProps({ open: true, tags: [tag('Work')] })
    await flushPromises()

    expect(dialog().querySelector('input')!.value).toBe('')
    expect(names()).toEqual(['Work', 'Home'])
  })
})
