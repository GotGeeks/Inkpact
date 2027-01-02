import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, nextTick, ref, type Ref } from 'vue'
import { useKeyboardInset } from './useKeyboardInset'

class FakeViewport extends EventTarget {
  height = 800
  offsetTop = 0
  scale = 1
  change(height: number, offsetTop = 0) {
    this.height = height
    this.offsetTop = offsetTop
    this.dispatchEvent(new Event('resize'))
  }
}

const wrappers: VueWrapper[] = []

function setup(active: Ref<boolean>, purpose?: 'editor' | 'dialog', atLeast?: () => number) {
  let inset!: Ref<number>
  const wrapper = mount(
    defineComponent({
      setup() {
        inset = useKeyboardInset(active, purpose, atLeast)
        return () => null
      },
    }),
  )
  wrappers.push(wrapper)
  return { wrapper, inset: () => inset.value }
}

const property = (name = '--keyboard-inset') =>
  document.documentElement.style.getPropertyValue(name)

afterEach(() => {
  for (const wrapper of wrappers.splice(0)) wrapper.unmount()
  vi.unstubAllGlobals()
})

function stubViewport(layoutHeight = 800) {
  const viewport = new FakeViewport()
  vi.stubGlobal('visualViewport', viewport)
  Object.defineProperty(document.documentElement, 'clientHeight', {
    value: layoutHeight,
    configurable: true,
  })
  return viewport
}

describe('useKeyboardInset', () => {
  it('leaves room for the bar at the bottom of the app, which the keyboard lies over when it is open', () => {
    const viewport = stubViewport()
    const { inset } = setup(ref(true), 'editor', () => 57)
    expect(inset()).toBe(57)
    expect(property()).toBe('57px')

    viewport.change(500)
    expect(property()).toBe('300px')
    viewport.change(800)
    expect(property()).toBe('57px')
  })

  it('follows the bar as it slides away and comes back, and not under the keyboard', async () => {
    const viewport = stubViewport()
    const bar = ref(57)
    const active = ref(true)
    setup(active, 'editor', () => bar.value)

    bar.value = 0
    await nextTick()
    expect(property()).toBe('0px')
    bar.value = 57
    await nextTick()
    expect(property()).toBe('57px')

    viewport.change(500)
    bar.value = 0
    await nextTick()
    expect(property()).toBe('300px')

    active.value = false
    await nextTick()
    bar.value = 57
    await nextTick()
    expect(property()).toBe('')
  })

  it('is zero without a keyboard, and follows it up and down', async () => {
    const viewport = stubViewport()
    const active = ref(true)
    const { inset } = setup(active)
    expect(inset()).toBe(0)
    expect(property()).toBe('0px')

    viewport.change(500)
    expect(inset()).toBe(300)
    expect(property()).toBe('300px')

    viewport.change(800)
    expect(property()).toBe('0px')
  })

  it('counts how far the visual viewport has scrolled, and rounds', () => {
    const viewport = stubViewport()
    const { inset } = setup(ref(true))
    viewport.change(499.6, 100.2)
    // 800 - 499.6 - 100.2
    expect(inset()).toBe(200)
  })

  it('never goes below zero', () => {
    const viewport = stubViewport()
    const { inset } = setup(ref(true))
    viewport.change(900)
    expect(inset()).toBe(0)
  })

  it('writes nothing while inactive, and cleans up when it stops', async () => {
    const viewport = stubViewport()
    const active = ref(false)
    const { inset } = setup(active)
    viewport.change(500)
    expect(property()).toBe('')

    active.value = true
    await nextTick()
    expect(inset()).toBe(300)

    active.value = false
    await nextTick()
    expect(property()).toBe('')
    expect(inset()).toBe(0)
    viewport.change(400)
    expect(property()).toBe('')
  })

  it('removes the property when the component goes away', () => {
    stubViewport()
    const { wrapper } = setup(ref(true))
    expect(property()).toBe('0px')
    wrapper.unmount()
    expect(property()).toBe('')
  })

  it('keeps a property of its own for dialogs, until the last of them is closed', async () => {
    const viewport = stubViewport()
    viewport.change(500)
    const [below, above] = [ref(true), ref(true)]
    setup(below, 'dialog')
    setup(above, 'dialog')
    expect(property('--dialog-inset')).toBe('300px')
    expect(property()).toBe('')

    above.value = false
    await nextTick()
    expect(property('--dialog-inset')).toBe('300px')

    below.value = false
    await nextTick()
    expect(property('--dialog-inset')).toBe('')
  })

  it('leaves a dialog as high as it is when someone zooms in on it, with and without the keyboard', () => {
    const viewport = stubViewport()
    const { inset } = setup(ref(true), 'dialog')
    viewport.scale = 2
    viewport.change(400, 150)
    expect(inset()).toBe(0)

    viewport.change(250, 150)
    expect(inset()).toBe(300)
  })

  it('does nothing in a browser without a visual viewport', () => {
    vi.stubGlobal('visualViewport', undefined)
    const { inset } = setup(ref(true))
    expect(inset()).toBe(0)
    expect(property()).toBe('')
  })
})
