import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h } from 'vue'
import { LIFT_CLICK_MS, LONG_PRESS_MS, useLongPress } from './useLongPress'

const onLongPress = vi.fn()
const onClick = vi.fn()
let wrapper: VueWrapper

beforeEach(() => {
  vi.useFakeTimers()
  onLongPress.mockReset()
  onClick.mockReset()
  wrapper = mount(
    defineComponent({
      setup() {
        const press = useLongPress(onLongPress, (element) => !element.matches('input'))
        return () => h('ul', press, [h('li', { onClick }, 'Page'), h('input')])
      },
    }),
    { attachTo: document.body },
  )
})
afterEach(() => {
  wrapper.unmount()
  vi.useRealTimers()
})

function send(type: string, init: PointerEventInit = {}, selector = 'li') {
  const event = new PointerEvent(type, {
    bubbles: true,
    cancelable: true,
    pointerType: 'touch',
    isPrimary: true,
    ...init,
  })
  wrapper.get(selector).element.dispatchEvent(event)
  return event
}

const rest = (ms = LONG_PRESS_MS) => vi.advanceTimersByTime(ms)
/** A fresh document's events have a timestamp close to the scroll that never was; the press itself is what matters here. */
const press = (init: PointerEventInit = {}, selector = 'li') => send('pointerdown', init, selector)

describe('useLongPress', () => {
  it('fires for a finger that rests, with what is under it and where, once', () => {
    press({ clientX: 40 })
    rest(LONG_PRESS_MS - 1)
    expect(onLongPress).not.toHaveBeenCalled()
    rest(1)
    expect(onLongPress).toHaveBeenCalledExactlyOnceWith(wrapper.get('li').element, 40)
    rest()
    expect(onLongPress).toHaveBeenCalledTimes(1)
  })

  it.each(['mouse', 'pen'])('never fires for a %s', (pointerType) => {
    press({ pointerType })
    rest()
    expect(onLongPress).not.toHaveBeenCalled()
  })

  it('does not fire on what it does not accept', () => {
    press({}, 'input')
    rest()
    expect(onLongPress).not.toHaveBeenCalled()
  })

  it('allows a finger to tremble, and takes more than that for a scroll', () => {
    press({ clientX: 50, clientY: 50 })
    send('pointermove', { clientX: 55, clientY: 55 })
    rest()
    expect(onLongPress).toHaveBeenCalledTimes(1)

    press({ clientX: 50, clientY: 50 })
    send('pointermove', { clientX: 50, clientY: 62 })
    rest()
    expect(onLongPress).toHaveBeenCalledTimes(1)
  })

  it.each(['pointerup', 'pointercancel'])('ends with %s', (type) => {
    press()
    rest(LONG_PRESS_MS - 100)
    send(type)
    rest()
    expect(onLongPress).not.toHaveBeenCalled()
  })

  it('ends when a list scrolls, and with a second finger', () => {
    press()
    wrapper.element.dispatchEvent(new Event('scroll'))
    rest()
    press()
    press({ isPrimary: false })
    rest()
    expect(onLongPress).not.toHaveBeenCalled()
  })

  it('swallows the click of the same press, and not the next one', () => {
    press()
    rest()
    send('pointerup')
    wrapper.get('li').element.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    expect(onClick).not.toHaveBeenCalled()

    rest(LIFT_CLICK_MS)
    wrapper.get('li').element.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    expect(onClick).toHaveBeenCalledTimes(1)
  })

  it('takes the context menu of Android for the long press, and leaves that of a mouse alone', () => {
    press()
    rest(LONG_PRESS_MS - 100)
    expect(send('contextmenu').defaultPrevented).toBe(true)
    expect(onLongPress).toHaveBeenCalledTimes(1)
    rest()
    expect(onLongPress).toHaveBeenCalledTimes(1)

    send('pointerup')
    rest(LIFT_CLICK_MS)
    expect(send('contextmenu', { pointerType: 'mouse' }).defaultPrevented).toBe(false)
  })
})
