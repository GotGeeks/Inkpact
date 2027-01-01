import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createAppI18n } from '../i18n'
import ConfirmDialog from './ConfirmDialog.vue'

let wrapper: VueWrapper | null = null

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
})

async function ask(action: () => Promise<unknown>) {
  const mounted = mount(ConfirmDialog, {
    props: {
      open: true,
      title: 'Move it?',
      description: 'You can restore it.',
      confirm: 'Move',
      action,
    },
    attrs: { 'data-testid': 'question' },
    attachTo: document.body,
    global: { plugins: [createAppI18n('en')] },
  })
  wrapper = mounted
  await flushPromises()
  const dialog = document.body.querySelector<HTMLElement>('[data-testid="question"]')!
  const [no, yes] = dialog.querySelectorAll('button')
  const send = () =>
    dialog.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }))
  return { mounted, no: no!, yes: yes!, send }
}

describe('ConfirmDialog', () => {
  it('has the focus on the button that says no', async () => {
    const { no, yes } = await ask(vi.fn())

    expect([no.textContent!.trim(), yes.textContent!.trim()]).toEqual(['Cancel', 'Move'])
    expect(document.activeElement).toBe(no)
  })

  it('does it once, stays while that runs, and then asks to be closed', async () => {
    let finish!: () => void
    const action = vi.fn(() => new Promise<void>((done) => (finish = done)))
    const { mounted, no, yes, send } = await ask(action)

    send()
    await flushPromises()
    send()
    no.click()
    await flushPromises()
    expect(action).toHaveBeenCalledOnce()
    expect([no.disabled, yes.disabled, yes.getAttribute('aria-busy')]).toEqual([true, true, 'true'])
    expect(mounted.emitted('close')).toBeUndefined()

    finish()
    await flushPromises()
    expect(mounted.emitted('close')).toHaveLength(1)
  })

  it('closes without doing it when the answer is no', async () => {
    const action = vi.fn()
    const { mounted, no } = await ask(action)

    no.click()
    await flushPromises()

    expect(mounted.emitted('close')).toHaveLength(1)
    expect(action).not.toHaveBeenCalled()
  })
})
