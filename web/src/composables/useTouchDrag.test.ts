import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h } from 'vue'
import { scrollStep, useTouchDrag } from './useTouchDrag'

const onMove = vi.fn()
const onDrop = vi.fn()
const onCancel = vi.fn()
let wrapper: VueWrapper

beforeEach(() => {
  for (const spy of [onMove, onDrop, onCancel]) spy.mockReset()
  wrapper = mount(
    defineComponent({
      setup() {
        const { start } = useTouchDrag({ onMove, onDrop, onCancel })
        return () => h('span', { onPointerdown: start })
      },
    }),
    { attachTo: document.body },
  )
})
afterEach(() => wrapper.unmount())

function send(type: string, init: PointerEventInit = {}, target: EventTarget = window) {
  target.dispatchEvent(new PointerEvent(type, { bubbles: true, pointerId: 7, ...init }))
}
const press = () => send('pointerdown', {}, wrapper.element)

describe('useTouchDrag', () => {
  it('follows the finger and drops where it lifts', () => {
    press()
    send('pointermove', { clientX: 3, clientY: 40 })
    send('pointerup')

    expect(onMove).toHaveBeenCalledExactlyOnceWith(3, 40)
    expect(onDrop).toHaveBeenCalledTimes(1)
    expect(onCancel).not.toHaveBeenCalled()

    send('pointermove', { clientY: 50 })
    send('pointerup')
    expect(onMove).toHaveBeenCalledTimes(1)
    expect(onDrop).toHaveBeenCalledTimes(1)
  })

  it.each([
    ['the browser takes the touch over', () => send('pointercancel')],
    ['a second finger comes down', () => send('pointerdown', { pointerId: 8 })],
    [
      'Escape is pressed',
      () => window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' })),
    ],
  ])('drops nothing when %s', (_, stop) => {
    press()
    stop()
    send('pointerup')

    expect(onCancel).toHaveBeenCalledTimes(1)
    expect(onDrop).not.toHaveBeenCalled()
  })

  it('stops listening when its list goes away', () => {
    press()
    wrapper.unmount()
    send('pointermove')
    send('pointerup')

    expect(onMove).not.toHaveBeenCalled()
    expect(onDrop).not.toHaveBeenCalled()
  })
})

describe('scrollStep', () => {
  it('scrolls only near an edge, and faster the closer to it', () => {
    expect(scrollStep(300, 100, 500)).toBe(0)
    expect(scrollStep(490, 100, 500)).toBeGreaterThan(scrollStep(450, 100, 500))
    expect(scrollStep(450, 100, 500)).toBeGreaterThan(0)
    expect(scrollStep(110, 100, 500)).toBeLessThan(scrollStep(150, 100, 500))
    expect(scrollStep(150, 100, 500)).toBeLessThan(0)
  })

  it('goes no faster past the edge, and leaves a list without a height alone', () => {
    expect(scrollStep(900, 100, 500)).toBe(scrollStep(500, 100, 500))
    expect(scrollStep(5, 0, 0)).toBe(0)
  })
})
