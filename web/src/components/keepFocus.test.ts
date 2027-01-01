import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it } from 'vitest'
import { defineComponent } from 'vue'
import AppButton from './AppButton.vue'
import SubmitButton from './SubmitButton.vue'

let wrapper: VueWrapper | undefined
afterEach(() => wrapper?.unmount())

describe.each([
  ['AppButton', '<AppButton :disabled="busy">Go</AppButton>'],
  ['SubmitButton', '<SubmitButton :busy="busy">Go</SubmitButton>'],
])('%s that is off while it works', (_, button) => {
  const make = () => {
    const view = defineComponent({
      components: { AppButton, SubmitButton },
      props: { busy: Boolean },
      template: `<div>${button}<input id="other" /></div>`,
    })
    wrapper = mount(view, { props: { busy: false }, attachTo: document.body })
    return wrapper.get<HTMLButtonElement>('button').element
  }
  /** What a browser does with the focus of a button that is turned off; this environment leaves it there. */
  const browserTakesFocus = (control: HTMLElement) => control.blur()

  it('has the focus again when it is on', async () => {
    const control = make()
    control.focus()
    await wrapper!.setProps({ busy: true })
    expect(control.disabled).toBe(true)
    browserTakesFocus(control)

    await wrapper!.setProps({ busy: false })
    expect(document.activeElement).toBe(control)
  })

  it('leaves the focus where it went meanwhile, and takes none it did not have', async () => {
    const control = make()
    control.focus()
    await wrapper!.setProps({ busy: true })
    const other = document.getElementById('other')!
    other.focus()
    await wrapper!.setProps({ busy: false })
    expect(document.activeElement).toBe(other)

    other.blur()
    await wrapper!.setProps({ busy: true })
    await wrapper!.setProps({ busy: false })
    expect(document.activeElement).toBe(document.body)
  })
})
