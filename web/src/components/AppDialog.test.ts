import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { h } from 'vue'
import { createAppI18n } from '../i18n'
import AppDialog from './AppDialog.vue'

let wrapper: VueWrapper | null = null

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
})

type Options = { props?: Record<string, unknown>; slots?: Record<string, () => unknown> }

async function open({ props = {}, slots = {} }: Options = {}, locale: 'en' | 'nl' = 'en') {
  const mounted = mount(AppDialog, {
    props: { open: true, title: 'A title', description: 'What it is for.', ...props },
    slots,
    attachTo: document.body,
    global: { plugins: [createAppI18n(locale)] },
  })
  wrapper = mounted
  await flushPromises()
  return mounted
}

const dialog = () => document.body.querySelector<HTMLElement>('[role="dialog"]')
const texts = () => [...dialog()!.querySelectorAll('button')].map((el) => el.textContent!.trim())
const dismiss = () => dialog()!.querySelector<HTMLButtonElement>('[data-testid="dialog-dismiss"]')!

async function escape() {
  dialog()!.dispatchEvent(
    new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }),
  )
  await flushPromises()
}

describe('AppDialog', () => {
  it('is named by its title and described, and passes what it does not know to the dialog', async () => {
    await open({ props: { 'data-testid': 'some-dialog' } })

    const named = (attribute: string) =>
      document.getElementById(dialog()!.getAttribute(attribute)!)!.textContent
    expect(named('aria-labelledby')).toBe('A title')
    expect(named('aria-describedby')).toBe('What it is for.')
    expect(dialog()!.dataset.testid).toBe('some-dialog')
    expect(dialog()!.querySelector('form')).toBeNull()
  })

  it('keeps a description that only a screen reader says', async () => {
    await open({ props: { descriptionHidden: true } })

    const description = document.getElementById(dialog()!.getAttribute('aria-describedby')!)!
    expect(description.classList).toContain('sr-only')
  })

  it('has its button to close it between the other thing to do and what it is for', async () => {
    const button = (text: string) => () => h('button', { type: 'button' }, text)
    await open({ slots: { extra: button('Remove'), action: button('Save') } })
    expect(texts()).toEqual(['Remove', 'Cancel', 'Save'])
    wrapper!.unmount()

    await open({ props: { dismiss: 'close' } }, 'nl')
    expect(texts()).toEqual(['Sluiten'])
  })

  it('asks to be closed by its button and by Escape, and not while it works', async () => {
    const mounted = await open()
    dismiss().click()
    await escape()
    expect(mounted.emitted('close')).toHaveLength(2)

    await mounted.setProps({ busy: true })
    expect(dismiss().disabled).toBe(true)
    await escape()
    expect(mounted.emitted('close')).toHaveLength(2)
  })

  it('leaves Escape to an input method that is composing a word', async () => {
    const mounted = await open({ slots: { default: () => h('input') } })

    dialog()!
      .querySelector('input')!
      .dispatchEvent(
        new KeyboardEvent('keydown', {
          key: 'Escape',
          isComposing: true,
          bubbles: true,
          cancelable: true,
        }),
      )
    await flushPromises()

    expect(mounted.emitted('close')).toBeUndefined()
  })

  it('is a form when asked, which is sent without loading the page again', async () => {
    const mounted = await open({ props: { form: true } })
    const sent = new Event('submit', { bubbles: true, cancelable: true })

    dialog()!.querySelector('form')!.dispatchEvent(sent)

    expect(sent.defaultPrevented).toBe(true)
    expect(mounted.emitted('submit')).toHaveLength(1)
  })

  it('leaves the form of something inside it alone', async () => {
    const onSubmit = vi.fn((event: Event) => event.preventDefault())
    const mounted = await open({ slots: { default: () => h('form', { onSubmit }) } })

    dialog()!
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))

    expect(onSubmit).toHaveBeenCalledOnce()
    expect(mounted.emitted('submit')).toBeUndefined()
  })

  it('gives the focus back to where it was, unless that is taken over', async () => {
    const opener = document.body.appendChild(document.createElement('button'))
    opener.focus()
    const mounted = await open()
    expect(document.activeElement).toBe(dismiss())

    await mounted.setProps({ open: false })
    await vi.waitFor(() => expect(mounted.emitted('closed')).toHaveLength(1))
    expect(document.activeElement).toBe(opener)
  })
})
